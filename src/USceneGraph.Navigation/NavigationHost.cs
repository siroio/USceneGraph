using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph.Navigation
{
    /// <summary>One history writer per runtime. Admission never queues a user command.</summary>
    public sealed partial class NavigationHost : INavigation, IAsyncDisposable
    {
        private sealed class Entry
        {
            internal readonly long Id;
            internal readonly ScreenDefinition Screen;
            internal readonly object? Args;
            internal Dictionary<string, object?> State = new();
            internal readonly SessionValues? Values;
            internal Entry(long id, ScreenDefinition screen, object? args, SessionValues? values = null)
            {
                Id = id;
                Screen = screen;
                Args = args;
                Values = values;
            }
        }

        private sealed class Change
        {
            internal readonly NavigationAction Action;
            internal readonly Stopwatch Watch = Stopwatch.StartNew();
            internal readonly TaskCompletionSource<NavigationResult> Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
            internal readonly CancellationTokenSource Abort;
            internal readonly List<Action> Replies = new();
            internal readonly ScreenDefinition? Target;
            internal readonly string? Tab;
            internal readonly object? Value;
            internal readonly SceneScope? Owner;
            internal readonly IReply? Reply;
            internal readonly NavigationStamp? Confirmation;
            internal readonly SessionValues? Sessions;
            internal readonly ScreenContext? Source;
            internal readonly int BackSteps;
            internal readonly TransitionRequest? Transition;
            internal long Id;
            internal bool Committed;
            internal NavigationStage Stage = NavigationStage.Checking;
            internal string Waiting;
            internal string Destination;
            internal ModalEnd? Invalid;
            internal Exception? Error;
            internal Change(NavigationAction action, CancellationToken token, ScreenDefinition? target = null,
                object? value = null, string? tab = null, SceneScope? owner = null, IReply? reply = null,
                NavigationStamp? confirmation = null, SessionValues? sessions = null, ScreenContext? source = null,
                int steps = 1, TransitionRequest? transition = null)
            {
                Action = action;
                Abort = CancellationTokenSource.CreateLinkedTokenSource(token);
                Target = target;
                Value = value;
                Tab = tab;
                Owner = owner;
                Reply = reply;
                Confirmation = confirmation;
                Sessions = sessions;
                Source = source;
                BackSteps = action == NavigationAction.Back ? steps : 0;
                Transition = transition;
                Destination = target?.Id ?? "";
                Waiting = target?.Id ?? action.ToString();
            }
        }

        private readonly object _gate = new();
        private readonly AsyncLocal<long> _running = new();
        private readonly SceneRuntime _runtime;
        private readonly SceneScope _scope;
        private readonly CancellationTokenRegistration _shutdown;
        private readonly TaskCompletionSource<bool> _retired = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Dictionary<string, List<Entry>> _tabs = new(StringComparer.Ordinal);
        private readonly List<Slot> _modals = new();
        private readonly Queue<NavigationEvent> _history = new();
        private readonly Func<NavigationIntent, NavigationStatus>? _guard;
        private readonly Action<bool>? _emergencyDisplay;
        private readonly TimeSpan _timeout;
        private readonly long _budget;
        private readonly int _capacity;
        private readonly IRouter _router;
        private readonly IBackKeyProvider? _backKey;
        private bool _backKeyFailed;
        private readonly TransitionMode _mode;
        private bool Immediate(Change op) => _mode == TransitionMode.Immediate || op.Transition?.IsImmediate == true;
        private readonly TransitionOrder _order;
        private readonly Func<NavigationIntent, ITransition?>? _resolveTransition;
        private readonly Func<NavigationIntent, ITransitionEffect?>? _createEffect;
        private ITransitionEffect? _overlay;
        private bool _overlayFailed;
        private readonly Func<NavigationLoad, IDisposable>? _beginLoading;
        private string _tab = "Main";
        private long _nextEntry, _nextChange, _revision;
        private bool _emergency, _stopping, _closed;
        private Slot? _current, _candidate, _input;
        private Change? _active;
        private Slot? Top => _modals.Count == 0 ? _current : _modals[_modals.Count - 1];
        public NavigationMap Map { get; }
        public CancellationToken Lifetime => _scope.Lifetime;

        public static NavigationHost? Find(SceneRuntime runtime) => runtime.Feature<NavigationHost>();

        public NavigationHost(SceneRuntime runtime, NavigationMap map, NavigationOptions? options = null)
        {
            _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
            Map = map ?? throw new ArgumentNullException(nameof(map));
            options ??= new NavigationOptions();
            if (options.EffectTimeout <= TimeSpan.Zero || options.EffectTimeout.TotalMilliseconds > int.MaxValue ||
                options.UnpreloadAdjacentDepth < 0 || options.HistoryCapacity < 0 || options.MaxResidentMiB < 0 || options.Preloads == null ||
                !Enum.IsDefined(typeof(TransitionMode), options.Mode) || !Enum.IsDefined(typeof(TransitionOrder), options.Order))
                throw new ArgumentOutOfRangeException(nameof(options));
            foreach (var screen in map.Screens)
                foreach (var key in screen.Required)
                    if (!runtime.Catalog.Contains(key)) throw new ArgumentException($"Unknown scene {key} in {screen.Id}.");
            _mode = options.Mode;
            _router = options.Router ?? map;
            _backKey = options.BackKeyProvider;
            _order = options.Order;
            _resolveTransition = options.ResolveTransition;
            _createEffect = options.CreateEffect;
            _beginLoading = options.BeginLoading;
            _timeout = options.EffectTimeout;
            _guard = options.Guard;
            _budget = options.MaxResidentMiB;
            _capacity = options.HistoryCapacity;
            _emergencyDisplay = options.EmergencyDisplay;
            _limits = options.Preloads;
            _strategy = options.PreloadStrategy;
            _adjacentDepth = options.UnpreloadAdjacentDepth;
            _scope = runtime.Root.CreateChild("Navigation");
            try { runtime.Attach(this); }
            catch { _ = _scope.DisposeAsync(); throw; }
            _shutdown = _scope.Lifetime.Register(Stop);
        }

        public Task<NavigationResult> ResetAsync<T>(Screen<T> root, T arguments, string tab = "Main",
            CancellationToken token = default, NavigationStamp? confirmation = null, SessionValues? sessions = null,
            TransitionRequest? transition = null) =>
            Start(new Change(NavigationAction.Reset, token, root, arguments, tab, confirmation: confirmation, sessions: sessions, transition: transition));

        public Task<NavigationResult> PushAsync<T>(Screen<T> screen, T arguments, CancellationToken token = default,
            NavigationStamp? confirmation = null, SessionValues? sessions = null,
            TransitionRequest? transition = null) =>
            Start(new Change(NavigationAction.Push, token, screen, arguments, confirmation: confirmation, sessions: sessions, transition: transition));

        public Task<NavigationResult> ReplaceAsync<T>(Screen<T> screen, T arguments, CancellationToken token = default,
            NavigationStamp? confirmation = null, SessionValues? sessions = null,
            TransitionRequest? transition = null) =>
            Start(new Change(NavigationAction.Replace, token, screen, arguments, confirmation: confirmation, sessions: sessions, transition: transition));

        public Task<NavigationResult> SelectTabAsync<T>(string tab, Screen<T> root, T arguments,
            CancellationToken token = default, NavigationStamp? confirmation = null, SessionValues? sessions = null,
            TransitionRequest? transition = null) =>
            Start(new Change(NavigationAction.SelectTab, token, root, arguments, tab, confirmation: confirmation, sessions: sessions, transition: transition));

        public Task<NavigationResult> BackAsync(CancellationToken token = default, object? returnValue = null,
            NavigationStamp? confirmation = null, TransitionRequest? transition = null) =>
            BackAsync(1, token, returnValue, confirmation, transition);

        public Task<NavigationResult> BackAsync(int steps, CancellationToken token = default, object? returnValue = null,
            NavigationStamp? confirmation = null, TransitionRequest? transition = null)
        {
            if (steps <= 0) throw new ArgumentOutOfRangeException(nameof(steps));
            return Start(new Change(NavigationAction.Back, token, value: returnValue, confirmation: confirmation,
                steps: steps, transition: transition));
        }

        public async Task<Presentation<TResult>> PresentAsync<T, TResult>(SceneScope owner, Dialog<T, TResult> dialog,
            T arguments, CancellationToken token = default, SessionValues? sessions = null,
            TransitionRequest? transition = null)
        {
            var ticket = new ModalTicket<TResult>(this);
            var result = await Start(new Change(NavigationAction.Present, token, dialog, arguments, owner: owner, reply: ticket, sessions: sessions, transition: transition));
            return new Presentation<TResult>(result, ticket);
        }

        internal Task<NavigationResult> ReturnAsync(ScreenDefinition target, ScreenContext source, object? value,
            CancellationToken token, TransitionRequest? transition) =>
            Start(new Change(NavigationAction.Back, token, target, value, source: source, transition: transition));

        internal Task<NavigationResult> ResolveAsync<TResult>(ModalTicket<TResult> ticket, TResult answer,
            CancellationToken token, TransitionRequest? transition) =>
            Start(new Change(NavigationAction.Resolve, token, value: answer, reply: ticket, transition: transition));

        public Task WhenIdleAsync()
        {
            CheckWait();
            lock (_gate) return _active?.Done.Task ?? Task.CompletedTask;
        }

        private void CheckWait()
        {
            _runtime.EnsureOutsideHook();
            lock (_gate)
                if (_active != null && (_running.Value == _active.Id || Preparing) ||
                    _disposing.Value != null && _draining.Contains(_disposing.Value))
                    throw new InvalidOperationException("A navigation callback cannot wait for its own transition.");
        }

        private NavigationStamp Stamp => new(_runtime.RuntimeId, _scope.ScopeId, _current?.Entry.Id ?? 0, _revision);

        private Task<NavigationResult> Start(Change op)
        {
            try { _runtime.EnsureOutsideHook(); }
            catch { op.Abort.Dispose(); throw; }
            lock (_gate)
            {
                if (_stopping || !_scope.IsOpen || _active != null || Preparing)
                {
                    var reason = _stopping || !_scope.IsOpen ? NavigationStatus.Disposed : NavigationStatus.Busy;
                    op.Abort.Dispose();
                    Log(op, reason, kind: NavigationEventKind.Rejected);
                    return Task.FromResult(new NavigationResult(reason, _active?.Id ?? 0, Stamp, null));
                }
                Enter(op);
            }
            Dispatch(op, false);
            return op.Done.Task;
        }

        private void Enter(Change op)
        {
            _active = op;
            op.Id = ++_nextChange;
            Log(op, kind: NavigationEventKind.Begin);
        }

        private void Dispatch(Change op, bool defer)
        {
            var context = _runtime.Context;
            if (context != null && (defer || context != SynchronizationContext.Current))
                context.Post(state => { _ = DriveAsync(op); }, null);
            else if (defer) ThreadPool.UnsafeQueueUserWorkItem(state => { _ = DriveAsync(op); }, null);
            else _ = DriveAsync(op);
        }

        private void Log(Change op, NavigationStatus? status = null, Exception? error = null,
            NavigationEventKind kind = NavigationEventKind.Diagnostic, string? target = null)
        {
            if (_capacity == 0) return;
            lock (_gate) Record(new NavigationEvent(kind, op.Id, op.Action, op.Stage,
                target ?? (status.HasValue ? op.Destination : op.Waiting), status, op.Watch.Elapsed,
                error?.GetType().Name));
        }

        private void Record(NavigationEvent item)
        {
            if (_capacity == 0) return;
            if (_history.Count == _capacity) _history.Dequeue();
            _history.Enqueue(item);
        }

        private void UpdateFailed(string target, Exception error)
        {
            NavigationEvent failure;
            lock (_gate)
            {
                failure = new NavigationEvent(NavigationEventKind.Diagnostic, _active?.Id ?? 0,
                    NavigationAction.Update, _active?.Stage ?? NavigationStage.Idle, target, NavigationStatus.Failed,
                    _active?.Watch.Elapsed ?? TimeSpan.Zero, error.GetType().Name);
                Record(failure);
            }
            Publish(Transition, failure);
        }

        private void Stage(Change op, NavigationStage stage, string waiting)
        {
            lock (_gate)
            {
                op.Stage = stage;
                op.Waiting = waiting;
                Log(op, kind: NavigationEventKind.Stage);
            }
        }

        private static void Cancel(CancellationTokenSource? source)
        {
            try { source?.Cancel(); }
            catch (ObjectDisposedException) { }
            catch (AggregateException) { /* A subscriber cannot prevent the remaining cleanup. */ }
        }

        private void Stop()
        {
            Change? cleanup = null;
            CancellationTokenSource? abort = null;
            lock (_gate)
            {
                if (_stopping) return;
                _stopping = true;
                if (_active == null) Enter(cleanup = new Change(NavigationAction.Shutdown, default));
                else if (!_active.Committed) abort = _active.Abort;
            }
            Cancel(abort);
            if (cleanup != null) Dispatch(cleanup, true);
        }

        public ValueTask DisposeAsync()
        {
            CheckWait();
            Stop();
            return new ValueTask(_retired.Task);
        }

        public NavigationSnapshot Inspect()
        {
            var resident = ResidentSize();
            lock (_gate)
            {
                ScreenInfo Describe(Entry entry, string tab, Slot? live) =>
                    new(entry.Screen.Id, tab, entry.Id, entry.Screen.IsModal, live?.Scope.ScopeId,
                        live?.Owner?.ScopeId, live?.Owner?.Path, live != null && live == _input && live.Invalid == null,
                        entry.Screen.Required.ToArray());
                var screens = _tabs.SelectMany(pair => pair.Value.Select(e =>
                    Describe(e, pair.Key, _current?.Entry == e ? _current : null)))
                    .Concat(_modals.Select(m => Describe(m.Entry, _tab, m))).ToArray();
                return new NavigationSnapshot(_runtime.RuntimeId, _tab, _active?.Id ?? _nextChange,
                    _active?.Stage ?? NavigationStage.Idle, _active?.Waiting ?? "",
                    _active?.Watch.Elapsed ?? TimeSpan.Zero, _emergency, _quarantined.Count + _draining.Count, screens,
                    _history.ToArray(), _preloads.Keys.ToArray(), ResourceSnapshot(), resident, _budget,
                    _resourceHits, _resourceStarts, PreloadReasons(), _strategy?.GetType().Name ?? "Graph",
                    ReferenceEquals(_router, Map) ? Map.Mode.ToString() : _router.GetType().Name);
            }
        }
    }
}
