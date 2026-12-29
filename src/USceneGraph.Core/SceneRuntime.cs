using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph
{
    /// <summary>One independent execution environment. All state changes are serialized.</summary>
    public sealed partial class SceneRuntime : IAsyncDisposable
    {
        private sealed class Node
        {
            internal readonly SceneDefinition Definition;
            internal readonly Node[] Dependencies;
            internal readonly HashSet<Node> Parents = new();
            internal readonly HashSet<Request> Pending = new();
            internal readonly HashSet<SceneLease> Leases = new();
            internal readonly HashSet<SceneObserver> Observers = new();
            internal SceneActivation? Activation;
            internal SceneInstanceId Id;
            internal long ActivationId;
            internal ScenePhase Phase;
            internal SceneMode Forwarded;
            internal DependencyOrder? HoldOrder, RunOrder;
            internal int Runs, Holds;
            internal bool Dirty;
            internal LinkedListNode<Node>? Queued;
            internal long EnqueuedAt;
            internal ISceneInstance? Instance;
            internal Operation? Work;
            internal CancellationTokenSource? Lifetime;
            internal CleanupPath? StopOwner, UnloadOwner;
            internal bool Isolated, Missing;
            internal ScenePhase RetryPhase;
            internal SceneOperationException? LastFailure;

            internal Node(SceneDefinition definition, Guid runtime, Node[] dependencies)
            {
                Definition = definition;
                Id = new SceneInstanceId(runtime, definition.Key, 0);
                Dependencies = dependencies;
            }

            internal SceneMode Target => Runs > 0 ? SceneMode.Run : Holds > 0 ? SceneMode.Hold : SceneMode.None;
            internal bool CanRetryCleanup => Phase == ScenePhase.Quarantined && Work == null &&
                Target == SceneMode.None && Instance != null;
            internal bool Ready(SceneMode mode) =>
                Phase == ScenePhase.Active || (mode == SceneMode.Hold && Phase == ScenePhase.Held);
        }

        private readonly object _gate = new();
        private readonly Queue<Action> _events = new();
        private readonly Queue<Action> _effects = new();
        private readonly Queue<Node> _dirty = new();
        private readonly LinkedList<Node> _ready = new();
        private readonly Queue<SceneScope> _closing = new();
        private readonly List<TaskCompletionSource<bool>> _idle = new();
        private readonly Dictionary<SceneKey, Node> _nodes = new();
        private readonly SynchronizationContext? _context;
        private readonly ISceneLoader _loader;
        private readonly int _maxLoads;
        private int _loads, _operations;
        private long _lastScope, _lastLease, _lastRequest, _lastOperation, _dispatchCount;
        private bool _pumping;

        public Guid RuntimeId { get; } = Guid.NewGuid();
        public SceneScope Root { get; }
        public OperationWaitGraph Waits { get; } = new();

        public SceneRuntime(SceneCatalog catalog, ISceneLoader loader, SceneRuntimeOptions? options = null)
        {
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            _loader = loader ?? throw new ArgumentNullException(nameof(loader));
            options ??= new SceneRuntimeOptions();
            if (options.MaxConcurrentLoads < 1) throw new ArgumentOutOfRangeException(nameof(options.MaxConcurrentLoads));
            if (options.HistoryCapacity < 0) throw new ArgumentOutOfRangeException(nameof(options.HistoryCapacity));
            _capacity = options.HistoryCapacity;
            _maxLoads = options.MaxConcurrentLoads;
            _timeout = CheckDuration(options.OperationTimeout, nameof(options.OperationTimeout), false);
            _grace = CheckDuration(options.CancellationGracePeriod, nameof(options.CancellationGracePeriod), true);
            _catalog = catalog;
            _trackDependencyReads = options.TrackDependencyReads;
            _context = options.SynchronizationContext;
            foreach (var key in catalog.LoadOrder)
            {
                var definition = catalog[key];
                var children = definition.Requires.Select(k => _nodes[k]).ToArray();
                _nodes.Add(key, new Node(definition, RuntimeId, children));
            }
            Root = new SceneScope(this, null, "App", ++_lastScope);
            _preloadLimits = catalog.PreloadLimits;
            if (catalog.HasPreloadTargets) _preloads = new PreloadSession(Root.CreateChild("AutoPreload"));
        }

        public ValueTask DisposeAsync() => Root.DisposeAsync();

        /// <summary>Wait for the current queue and in-flight operations, not the end of live leases.</summary>
        public Task WhenIdleAsync()
        {
            EnsureOutsideHook();
            lock (_gate)
            {
                if (!_pumping && _operations == 0) return Task.CompletedTask;
                var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _idle.Add(completion);
                return completion.Task;
            }
        }

        // The queue is also a trampoline for synchronously completing loaders. No user code
        // or continuations execute under _gate. A host can supply its main thread context.
        private void Post(Action change)
        {
            lock (_gate)
            {
                _events.Enqueue(change);
                if (_pumping) return;
                _pumping = true;
            }
            if (_context != null && SynchronizationContext.Current != _context)
                _context.Post(_ => Pump(), null);
            else Pump();
        }

        private void Pump()
        {
            while (true)
            {
                lock (_gate)
                {
                    if (_events.Count == 0)
                    {
                        _pumping = false;
                        if (_operations == 0)
                        {
                            foreach (var idle in _idle) idle.TrySetResult(true);
                            _idle.Clear();
                        }
                        return;
                    }
                    _events.Dequeue()();
                    Settle();
                    _revision++;
                }
                while (_effects.Count > 0) _effects.Dequeue()();
            }
        }

        private void Mark(Node node)
        {
            if (node.Dirty) return;
            node.Dirty = true;
            _dirty.Enqueue(node);
        }

        private void Settle()
        {
            do
            {
                while (_dirty.Count > 0 || _closing.Count > 0 || _preloads?.Dirty == true)
                {
                    while (_closing.Count > 0) ContinueClose(_closing.Dequeue());
                    if (_preloads?.Dirty == true) Replan(_preloads);
                    if (_dirty.Count == 0) break;
                    var node = _dirty.Dequeue();
                    node.Dirty = false;
                    Advance(node);
                }
                if (_stalledLoads == _maxLoads) RejectStalledLoads();
            }
            while (_dirty.Count > 0 || _closing.Count > 0);

            // Waiting for dependencies, activating, stopping and unloading use no native load slot.
            while (_loads < _maxLoads && _ready.First != null)
            {
                var slot = _ready.First;
                // UI and streaming also issue Holds when catalog preloading is disabled.
                // Bound priority bypass so a steady stream of foreground requests cannot starve a Hold.
                if (slot.Value.Target == SceneMode.Hold && _dispatchCount - slot.Value.EnqueuedAt < 8)
                {
                    var run = slot;
                    while (run != null && run.Value.Target != SceneMode.Run) run = run.Next;
                    slot = run ?? slot;
                }
                var next = slot.Value;
                _ready.Remove(slot);
                next.Queued = null;
                _dispatchCount++;
                next.Id = NextId(next);
                _loads++;
                Begin(next, ScenePhase.Loading);
            }
        }

        private void Advance(Node node)
        {
            if (node.Phase == ScenePhase.Absent && node.Target == SceneMode.None && node.Work == null)
                _resident.Remove(node.Definition.Key);
            else _resident.Add(node.Definition.Key);
            if (node.Work != null || node.Phase == ScenePhase.Quarantined) return;
            var target = node.Target;
            if (node.Phase == ScenePhase.Absent && target == SceneMode.None && _blocked.Remove(node))
            {
                node.Missing = false;
                node.Isolated = false;
            }
            switch (node.Phase)
            {
                case ScenePhase.Absent:
                    bool ready = target != SceneMode.None && !_blocked.Contains(node)
                        && node.Dependencies.All(dep => dep.Ready(target));
                    if (ready && node.Queued == null)
                    {
                        node.EnqueuedAt = _dispatchCount;
                        node.Queued = _ready.AddLast(node);
                    }
                    else if (!ready && node.Queued != null)
                    {
                        _ready.Remove(node.Queued);
                        node.Queued = null;
                    }
                    return;
                case ScenePhase.Held when target == SceneMode.None:
                    Begin(node, ScenePhase.Unloading);
                    return;
                case ScenePhase.Held when target == SceneMode.Run && !_blocked.Contains(node)
                    && node.Dependencies.All(dep => dep.Ready(target)):
                    Begin(node, ScenePhase.Starting);
                    return;
                case ScenePhase.Active when target != SceneMode.Run:
                    Begin(node, ScenePhase.Stopping);
                    return;
            }
            if (node.Pending.Count == 0) return;
            foreach (var request in node.Pending.ToArray())
                if (node.Ready(request.Mode)) Grant(node, request);
        }

        private SceneInstanceId NextId(Node node) => new(RuntimeId, node.Id.Key, node.Id.Generation + 1);

        public SceneSnapshot Explain(SceneKey key)
        {
            lock (_gate)
            {
                var node = _nodes[key];
                var owners = new List<SceneDemand>();
                var pending = new List<SceneDemand>();
                ScenePreload? Automatic(SceneScope owner) => owner == _preloads?.Owner ? _preloads.Describe(key) : null;
                foreach (var request in node.Pending)
                    pending.Add(new SceneDemand(request.Mode, request.Reason, request.Scope, request.Id,
                        preload: Automatic(request.Scope)));
                foreach (var lease in node.Leases)
                    owners.Add(new SceneDemand(lease.Mode, lease.Reason, lease.Owner, lease.RequestId, lease.LeaseId,
                        preload: Automatic(lease.Owner)));
                foreach (var parent in node.Parents)
                {
                    bool loaded = parent.Phase != ScenePhase.Absent;
                    var edge = new SceneDemand(parent.Forwarded, "requires", parent: loaded ? parent.Id : NextId(parent));
                    (loaded || node.Ready(parent.Forwarded) ? owners : pending).Add(edge);
                }
                return new SceneSnapshot(node.Id, node.ActivationId, node.Work?.Id, node.Phase, node.Target,
                    owners, pending)
                {
                    Preload = _preloads?.Describe(key),
                    OperationElapsed = node.Work?.Elapsed,
                    ObserverCount = node.Observers.Count,
                    IsIsolated = node.Isolated,
                    IsRecovering = _blocked.Contains(node),
                    RetryPhase = node.Phase == ScenePhase.Quarantined ? node.RetryPhase : null,
                    CanRetryCleanup = node.CanRetryCleanup,
                    LastFailure = node.LastFailure
                };
            }
        }
    }
}
