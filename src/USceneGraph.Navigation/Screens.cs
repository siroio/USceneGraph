using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph.Navigation
{
    /// <summary>An ID identifies a definition. The router determines whether revisiting a definition trims history.</summary>
    public abstract class ScreenDefinition
    {
        internal ScreenDefinition(string id, SceneKey[]? scenes, Session? session, bool root, bool single,
            bool modal, bool dismissible, Func<NavigationNode>? lifecycle)
        {
            Id = CheckId(id);
            Scenes = Keys(scenes);
            Session = session;
            IsRoot = root;
            SingleInstance = single;
            IsModal = modal;
            DismissOnBack = dismissible;
            Lifecycle = lifecycle;
        }

        public string Id { get; }
        public IReadOnlyList<SceneKey> Scenes { get; }
        public Session? Session { get; }
        public bool IsRoot { get; }
        public bool IsModal { get; }
        public bool SingleInstance { get; }
        public bool DismissOnBack { get; }
        public ScreenPreparation? Preparation { get; internal set; }
        public Func<NavigationNode>? Lifecycle { get; }
        internal virtual bool Accepts(object? result) => true;
        internal virtual object? DefaultArguments() => null;
        internal abstract NavigationView Create(ScreenContext context, object? args);

        internal static string CheckId(string id) => string.IsNullOrWhiteSpace(id) || id.Contains("/")
            ? throw new ArgumentException("An ID must be one non-empty path component.", nameof(id)) : id;

        internal static IReadOnlyList<SceneKey> Keys(SceneKey[]? scenes)
        {
            var keys = (scenes ?? Array.Empty<SceneKey>()).Distinct().ToArray();
            if (keys.Any(k => k == default)) throw new ArgumentException("Invalid scene key.", nameof(scenes));
            return Array.AsReadOnly(keys);
        }

        internal IEnumerable<Session> Ancestors()
        {
            var stack = new Stack<Session>();
            for (var current = Session; current != null; current = current.Parent) stack.Push(current);
            return stack;
        }

        internal IEnumerable<SceneKey> Required => Ancestors().SelectMany(s => s.Scenes).Concat(Scenes).Distinct();
    }

    /// <summary>Reuse the common path only while both the definition and sharing key agree.</summary>
    public class Session
    {
        private readonly Func<object?, object>? _identity;
        public string Id { get; }
        public Session? Parent { get; }
        public TransitionOrder Order { get; }
        public IReadOnlyList<SceneKey> Scenes { get; }

        public Session(string id, SceneKey[]? scenes = null, Session? parent = null,
            Func<object?, object>? identity = null, TransitionOrder order = TransitionOrder.Default,
            Func<NavigationNode>? lifecycle = null)
        {
            Id = ScreenDefinition.CheckId(id);
            Scenes = ScreenDefinition.Keys(scenes);
            Parent = parent;
            _identity = identity;
            Order = order;
            Lifecycle = lifecycle;
        }

        public Func<NavigationNode>? Lifecycle { get; }
        internal virtual object? Argument(SessionValues? values, object? screen) => screen;
        internal object Key(object? args)
        {
            if (_identity == null) return Id;
            var value = _identity(args);
            if (value == null || (!value.GetType().IsValueType && !(value is string)))
                throw new ArgumentException($"Session '{Id}' requires a value key.");
            return value;
        }
    }

    public class Screen<T> : ScreenDefinition
    {
        private readonly Func<ScreenContext, T, NavigationView> _create;
        private readonly Func<T>? _defaultArguments;
        public Screen(string id, Func<ScreenContext, T, NavigationView> create, SceneKey[]? scenes = null,
            bool root = false, Session? session = null, bool singleInstance = false, Func<T>? defaultArguments = null,
            Func<NavigationNode>? lifecycle = null, ScreenPreparation? preparation = null)
            : base(id, scenes, session, root, singleInstance, false, false, lifecycle)
        {
            _create = create ?? throw new ArgumentNullException(nameof(create));
            _defaultArguments = defaultArguments;
            Preparation = preparation;
        }

        internal override object? DefaultArguments() => _defaultArguments == null ? default(T) : _defaultArguments();
        internal override NavigationView Create(ScreenContext context, object? args) => _create(context, (T)args!);
    }

    public sealed class Dialog<T, TResult> : ScreenDefinition
    {
        private readonly Func<ScreenContext, T, NavigationView> _create;
        public Dialog(string id, Func<ScreenContext, T, NavigationView> create, SceneKey[]? scenes = null,
            bool dismissOnBack = true, Session? session = null, bool singleInstance = false,
            Func<NavigationNode>? lifecycle = null, ScreenPreparation? preparation = null)
            : base(id, scenes, session, false, singleInstance, true, dismissOnBack, lifecycle)
        {
            _create = create ?? throw new ArgumentNullException(nameof(create));
            Preparation = preparation;
        }

        internal override NavigationView Create(ScreenContext context, object? args) => _create(context, (T)args!);
    }

    public readonly struct Route
    {
        public ScreenDefinition From { get; }
        public ScreenDefinition To { get; }
        public bool Preload { get; }
        public int Priority { get; }
        public TransitionOrder Order { get; }

        public Route(ScreenDefinition from, ScreenDefinition to, bool preload = false, int priority = 0,
            TransitionOrder order = TransitionOrder.Default)
        {
            From = from;
            To = to;
            Preload = preload;
            Priority = priority;
            Order = order;
        }
    }

    /// <summary>Only explicit edges participate in preload planning. Modals require an owner.</summary>
    public sealed partial class NavigationMap
    {
        private readonly Dictionary<string, ScreenDefinition> _screens = new(StringComparer.Ordinal);
        private readonly Dictionary<ScreenDefinition, List<Route>> _edges = new();
        public IReadOnlyList<ScreenDefinition> Screens { get; }
        public IReadOnlyList<Route> Routes { get; }

        public NavigationMap(IEnumerable<ScreenDefinition> screens, params Route[] routes)
            : this(RouterMode.Routes, screens, routes) { }

        public NavigationMap(RouterMode mode, IEnumerable<ScreenDefinition> screens,
            IEnumerable<Route> routes, IEnumerable<ScreenRule>? rules = null)
        {
            Mode = mode;
            var sessions = new Dictionary<string, Session>(StringComparer.Ordinal);
            foreach (var screen in screens)
            {
                if (screen == null || !_screens.TryAdd(screen.Id, screen))
                    throw new ArgumentException("Duplicate or null screen: " + screen?.Id, nameof(screens));
                _edges.Add(screen, new List<Route>());
                foreach (var path in screen.Ancestors())
                    if (!sessions.TryAdd(path.Id, path) && sessions[path.Id] != path)
                        throw new ArgumentException("Conflicting session definitions: " + path.Id);
            }
            if (!_screens.Values.Any(s => s.IsRoot)) throw new ArgumentException("Declare a start screen.");
            var links = routes.ToArray();
            foreach (var route in links)
            {
                if (!Contains(route.From) || !Contains(route.To) || route.From.IsModal || route.To.IsModal ||
                    _edges[route.From].Any(r => r.To == route.To))
                    throw new ArgumentException("Invalid or duplicate navigation route.", nameof(routes));
                _edges[route.From].Add(route);
            }
            Screens = Array.AsReadOnly(_screens.Values.ToArray());
            Routes = Array.AsReadOnly(links);
            ConfigureRouter(rules);
        }

        public bool Contains(ScreenDefinition screen) => screen != null && _edges.ContainsKey(screen);

        internal IEnumerable<Route> Exits(ScreenDefinition screen) => _edges[screen];
    }

    /// <summary>The host controls lifetime, visibility and input. Overrides perform effects only.</summary>
    public abstract class NavigationView : IAsyncDisposable
    {
        public abstract void SetVisible(bool visible);
        public abstract void SetInput(bool enabled);
        public virtual void BeforeOpen() { }
        public virtual void AfterOpen() { }
        public virtual void BeforeClose() { }
        public virtual void AfterClose() { }
        public virtual Task OpenAsync(CancellationToken token) => Task.CompletedTask;
        public virtual Task CloseAsync(CancellationToken token) => Task.CompletedTask;
        public virtual Task RestoreAsync(CancellationToken token) => OpenAsync(token);
        /// <summary>Remove this view's write target synchronously before waiting for outstanding effects.</summary>
        public abstract void Detach();
        public virtual ValueTask DisposeAsync() => default;
    }

    public sealed class ScreenContext
    {
        private readonly Dictionary<string, object?> _state;
        private readonly Action _lost;
        internal ScreenContext(INavigation navigation, long entry, SceneScope scope,
            IReadOnlyList<SceneLease> leases, Dictionary<string, object?> state, Action lost, object? result)
        {
            Navigation = navigation;
            EntryId = entry;
            Scope = scope;
            Leases = leases;
            _state = state;
            _lost = lost;
            ReturnValue = result;
        }
        public INavigation Navigation { get; }
        public long EntryId { get; }
        public SceneScope Scope { get; }
        public IReadOnlyList<SceneLease> Leases { get; }
        public object? ReturnValue { get; }
        public CancellationToken ActiveToken { get; internal set; } = new(true);
        public NodeContext? Node { get; internal set; }
        public ScreenResource? Resource { get; internal set; }
        public bool TryGetResult<T>(out T value)
        {
            if (ReturnValue is T match) { value = match; return true; }
            value = default!;
            return false;
        }
        public void Save<T>(string name, T value) where T : struct => _state[name] = value;
        public void Save(string name, string value) => _state[name] = value;
        public bool TryRestore<T>(string name, out T value)
        {
            if (_state.TryGetValue(name, out var raw) && raw is T match)
            {
                value = match;
                return true;
            }
            value = default!;
            return false;
        }

        internal IReply? Reply { get; set; }
        public Task<NavigationResult> AnswerAsync<TResult>(TResult answer, CancellationToken token = default,
            TransitionRequest? transition = null)
        {
            if (!(Reply is ModalTicket<TResult> ticket)) throw new InvalidOperationException("Unexpected dialog result type.");
            return ticket.ResolveAsync(answer, token, transition);
        }

        public void ReportDependencyLost() => _lost();
    }
}
