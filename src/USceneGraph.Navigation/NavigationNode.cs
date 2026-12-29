using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph.Navigation
{
    public enum NodePhase { Standby, Load, Initialize, Activate, Deactivate, Terminate, Unload, Release }

    public readonly struct NodeEvent
    {
        public long TransitionId { get; }
        public string Id { get; }
        public bool IsSession { get; }
        public NodePhase Phase { get; }
        public bool Begin { get; }
        public NavigationStatus? Outcome { get; }
        public TimeSpan Duration { get; }
        internal NodeEvent(long transition, NodeContext node, NodePhase phase, bool begin,
            NavigationStatus? outcome, TimeSpan duration)
        {
            TransitionId = transition;
            Id = node.Id;
            IsSession = node.IsSession;
            Phase = phase;
            Begin = begin;
            Outcome = outcome;
            Duration = duration;
        }
    }

    /// <summary>A new instance belongs to one live Session or Screen. Tokens end before the paired exit hook.</summary>
    public abstract class NavigationNode
    {
        public virtual void Standby(NodeContext context, CancellationToken token) { }
        public virtual Task LoadAsync(CancellationToken token) => Task.CompletedTask;
        public virtual Task InitializeAsync(CancellationToken token) => Task.CompletedTask;
        public virtual void Activate(CancellationToken token) { }
        public virtual void Update(float deltaTime) { }
        public virtual void UpdateAlways(float deltaTime) { }
        public virtual void Deactivate() { }
        public virtual void Terminate() { }
        public virtual Task UnloadAsync() => Task.CompletedTask;
        public virtual void Release() { }
    }

    public sealed class NodeContext
    {
        public string Id { get; }
        public bool IsSession { get; }
        public INavigation Navigation { get; }
        public SceneScope Scope { get; }
        public IReadOnlyList<SceneLease> Leases { get; }
        public NodeContext? Parent { get; }
        public NavigationNode Node { get; }
        public ScreenResource? Resource { get; internal set; }
        public object? Arguments { get; }
        public object? ReturnValue { get; }

        internal NodeContext(string id, bool session, INavigation navigation, SceneScope scope,
            IReadOnlyList<SceneLease> leases, NodeContext? parent, NavigationNode node, object? args, object? result)
        {
            Id = id;
            IsSession = session;
            Navigation = navigation;
            Scope = scope;
            Leases = leases;
            Parent = parent;
            Node = node;
            Arguments = args;
            ReturnValue = result;
        }
    }

    public sealed class Session<T> : Session
    {
        public Session(string id, SceneKey[]? scenes = null, Session? parent = null, Func<T, object>? identity = null,
            TransitionOrder order = TransitionOrder.Default, Func<NavigationNode>? lifecycle = null)
            : base(id, scenes, parent, identity == null ? null : args => identity((T)args!), order, lifecycle) { }

        internal override object? Argument(SessionValues? values, object? screen) =>
            values != null && values.TryGet(this, out var value) ? value : default(T);
    }

    /// <summary>Immutable values keyed by session definition. Two sessions can use the same parameter type.</summary>
    public sealed class SessionValues
    {
        private readonly Dictionary<Session, object?> _items;
        private SessionValues(Dictionary<Session, object?> items) => _items = items;
        public static SessionValues For<T>(Session<T> session, T value) =>
            new(new Dictionary<Session, object?> { [session] = value });
        public SessionValues With<T>(Session<T> session, T value) =>
            new(new Dictionary<Session, object?>(_items) { [session] = value });
        internal bool TryGet(Session session, out object? value) => _items.TryGetValue(session, out value);

        internal static SessionValues? Select(ScreenDefinition screen, SessionValues? supplied, SessionValues? inherited)
        {
            if (supplied == null && inherited == null) return null;
            var result = new Dictionary<Session, object?>();
            foreach (var session in screen.Ancestors())
                if (supplied != null && supplied.TryGet(session, out var value) ||
                    inherited != null && inherited.TryGet(session, out value))
                    result.Add(session, value);
            return result.Count == 0 ? null : new SessionValues(result);
        }
    }

    /// <summary>Optional typed reply contract for a normal screen. Only its current live context may return.</summary>
    public sealed class Screen<T, TResult> : Screen<T>
    {
        public Screen(string id, Func<ScreenContext, T, NavigationView> create, SceneKey[]? scenes = null,
            bool root = false, Session? session = null, bool singleInstance = false, Func<T>? defaultArguments = null,
            Func<NavigationNode>? lifecycle = null, ScreenPreparation? preparation = null)
            : base(id, create, scenes, root, session, singleInstance, defaultArguments, lifecycle, preparation) { }

        internal override bool Accepts(object? result) => result == null || result is TResult;

        public Task<NavigationResult> ReturnAsync(ScreenContext source, TResult value, CancellationToken token = default,
            TransitionRequest? transition = null) =>
            ((NavigationHost)source.Navigation).ReturnAsync(this, source, value, token, transition);
    }
}
