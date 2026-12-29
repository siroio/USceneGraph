using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph.Navigation
{
    /// <summary>An ID identifies a definition. Every push creates a new entry and a distinct view.</summary>
    public abstract class ScreenDefinition
    {
        internal ScreenDefinition(string id, SceneKey[]? scenes, Session? session, bool root, bool single,
            bool modal, bool dismissible)
        {
            Id = CheckId(id);
            Scenes = Keys(scenes);
            Session = session;
            IsRoot = root;
            SingleInstance = single;
            IsModal = modal;
            DismissOnBack = dismissible;
        }

        public string Id { get; }
        public IReadOnlyList<SceneKey> Scenes { get; }
        public Session? Session { get; }
        public bool IsRoot { get; }
        public bool IsModal { get; }
        public bool SingleInstance { get; }
        public bool DismissOnBack { get; }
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
    public sealed class Session
    {
        private readonly Func<object?, object>? _identity;
        public string Id { get; }
        public Session? Parent { get; }
        public IReadOnlyList<SceneKey> Scenes { get; }

        public Session(string id, SceneKey[]? scenes = null, Session? parent = null,
            Func<object?, object>? identity = null)
        {
            Id = ScreenDefinition.CheckId(id);
            Scenes = ScreenDefinition.Keys(scenes);
            Parent = parent;
            _identity = identity;
        }

        internal object Key(object? args)
        {
            if (_identity == null) return Id;
            var value = _identity(args);
            if (value == null || (!value.GetType().IsValueType && !(value is string)))
                throw new ArgumentException($"Session '{Id}' requires a value key.");
            return value;
        }
    }

    public sealed class Screen<T> : ScreenDefinition
    {
        private readonly Func<ScreenContext, T, NavigationView> _create;
        public Screen(string id, Func<ScreenContext, T, NavigationView> create, SceneKey[]? scenes = null,
            bool root = false, Session? session = null, bool singleInstance = false)
            : base(id, scenes, session, root, singleInstance, false, false) =>
            _create = create ?? throw new ArgumentNullException(nameof(create));

        internal override NavigationView Create(ScreenContext context, object? args) => _create(context, (T)args!);
    }

    public sealed class Dialog<T, TResult> : ScreenDefinition
    {
        private readonly Func<ScreenContext, T, NavigationView> _create;
        public Dialog(string id, Func<ScreenContext, T, NavigationView> create, SceneKey[]? scenes = null,
            bool dismissOnBack = true, Session? session = null, bool singleInstance = false)
            : base(id, scenes, session, false, singleInstance, true, dismissOnBack) =>
            _create = create ?? throw new ArgumentNullException(nameof(create));

        internal override NavigationView Create(ScreenContext context, object? args) => _create(context, (T)args!);
    }

    public readonly struct Route
    {
        public ScreenDefinition From { get; }
        public ScreenDefinition To { get; }
        public bool Preload { get; }
        public int Priority { get; }

        public Route(ScreenDefinition from, ScreenDefinition to, bool preload = false, int priority = 0)
        {
            From = from;
            To = to;
            Preload = preload;
            Priority = priority;
        }
    }

    /// <summary>Explicit normal routes. Modals are presented by an owner and cannot appear in tab history.</summary>
    public sealed class NavigationMap
    {
        private readonly Dictionary<string, ScreenDefinition> _screens = new(StringComparer.Ordinal);
        private readonly Dictionary<ScreenDefinition, List<Route>> _edges = new();
        public IReadOnlyList<ScreenDefinition> Screens { get; }
        public IReadOnlyList<Route> Routes { get; }

        public NavigationMap(IEnumerable<ScreenDefinition> screens, params Route[] routes)
        {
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
            foreach (var route in routes)
            {
                if (!Contains(route.From) || !Contains(route.To) || route.From.IsModal || route.To.IsModal ||
                    _edges[route.From].Any(r => r.To == route.To))
                    throw new ArgumentException("Invalid or duplicate navigation route.", nameof(routes));
                _edges[route.From].Add(route);
            }
            Screens = Array.AsReadOnly(_screens.Values.ToArray());
            Routes = Array.AsReadOnly(routes.ToArray());
        }

        public bool Contains(ScreenDefinition screen) => screen != null && _edges.ContainsKey(screen);
        public bool Allows(ScreenDefinition from, ScreenDefinition to) =>
            Contains(from) && _edges[from].Any(r => r.To == to);

        internal IEnumerable<Route> Exits(ScreenDefinition screen) => _edges[screen];
    }

    /// <summary>The host controls lifetime, visibility and input. Overrides perform effects only.</summary>
    public abstract class NavigationView : IAsyncDisposable
    {
        public abstract void SetVisible(bool visible);
        public abstract void SetInput(bool enabled);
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
        public Task<NavigationResult> AnswerAsync<TResult>(TResult answer, CancellationToken token = default)
        {
            if (!(Reply is ModalTicket<TResult> ticket)) throw new InvalidOperationException("Unexpected dialog result type.");
            return ticket.ResolveAsync(answer, token);
        }

        public void ReportDependencyLost() => _lost();
    }
}
