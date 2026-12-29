using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using USceneGraph.Navigation;

namespace USceneGraph.Unity
{
    /// <summary>Routes and scene ownership are data. Game code supplies the typed view factories.</summary>
    [CreateAssetMenu(menuName = "USceneGraph/Navigation Catalog", fileName = "Navigation")]
    public sealed class NavigationCatalogAsset : ScriptableObject
    {
        [Serializable]
        public sealed class SessionSpec
        {
            public string id = "";
            public string parent = "";
            public string[] scenes = Array.Empty<string>();
            public string[] requiredServices = Array.Empty<string>();
        }

        [Serializable]
        public sealed class ScreenSpec
        {
            public string id = "";
            public string session = "";
            public string arguments = "System.Int32";
            [Tooltip("空欄は通常画面。モーダルは回答の型名を指定します。")]
            public string result = "";
            public bool root;
            public bool singleInstance;
            public bool dismissOnBack = true;
            public string[] scenes = Array.Empty<string>();
            public string[] requiredServices = Array.Empty<string>();
#if UNITY_EDITOR
            [HideInInspector] public Vector2 position;
            [HideInInspector] public bool positioned;
#endif
            public bool Modal => !string.IsNullOrWhiteSpace(result);
        }

        [Serializable]
        public sealed class Link
        {
            public string from = "";
            public string to = "";
            public bool preload;
            public int priority;
        }

        public SessionSpec[] sessions = Array.Empty<SessionSpec>();
        public ScreenSpec[] screens = Array.Empty<ScreenSpec>();
        public Link[] routes = Array.Empty<Link>();
        public TransitionMode transition;
        [Min(0)] public int preloadDepth;
        [Min(0)] public int maxPreloads = 4;
        [Min(0)] public int preloadBudgetMiB = 128;

        public NavigationOptions Options() => new()
        {
            Mode = transition,
            Preloads = new ScenePreloadLimits(preloadDepth, maxPreloads, preloadBudgetMiB)
        };

#if UNITY_EDITOR
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<NavigationMap, NavigationCatalogAsset> Sources = new();
        internal bool Created(NavigationMap map) => Sources.TryGetValue(map, out var asset) && asset == this;
#endif

        public NavigationProgram Bind(NavigationBindings bindings, SceneCatalog? catalog = null)
        {
            if (bindings == null) throw new ArgumentNullException(nameof(bindings));
            if (catalog == null)
            {
                if (screens.Any(s => s.requiredServices.Length > 0) || sessions.Any(s => s.requiredServices.Length > 0))
                    throw new ArgumentException("Provide the scene catalog to resolve required services.");
                ValidateTopology();
            }
            else Validate(catalog);
            var sessionMap = Sessions(bindings, catalog);
            var pages = new Dictionary<string, ScreenDefinition>(StringComparer.Ordinal);
            foreach (var data in screens)
            {
                Session? session = string.IsNullOrEmpty(data.session) ? null : sessionMap[data.session];
                var item = bindings.Create(data, session, Keys(data.scenes, data.requiredServices, catalog));
                if (!pages.TryAdd(data.id, item)) throw new ArgumentException("Duplicate screen " + data.id);
            }
            var program = new NavigationProgram(pages, routes.Select(r =>
                new Route(pages[r.from], pages[r.to], r.preload, r.priority)).ToArray());
#if UNITY_EDITOR
            Sources.Add(program.Map, this);
#endif
            return program;
        }

        internal Dictionary<string, Session> Sessions(NavigationBindings bindings, SceneCatalog? catalog = null)
        {
            var index = sessions.ToDictionary(s => s.id, StringComparer.Ordinal);
            var result = new Dictionary<string, Session>(StringComparer.Ordinal);
            var path = new Stack<SessionSpec>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var session in sessions)
            {
                if (result.ContainsKey(session.id)) continue;
                var current = session;
                seen.Clear();
                while (!result.ContainsKey(current.id))
                {
                    if (!seen.Add(current.id)) throw new ArgumentException("Session cycle at " + current.id);
                    path.Push(current);
                    if (string.IsNullOrEmpty(current.parent)) break;
                    if (!index.TryGetValue(current.parent, out var parent))
                        throw new ArgumentException("Unknown session " + current.parent);
                    current = parent;
                }
                while (path.Count != 0)
                {
                    var spec = path.Pop();
                    Session? parent = string.IsNullOrEmpty(spec.parent) ? null : result[spec.parent];
                    result.Add(spec.id, new Session(spec.id, Keys(spec.scenes, spec.requiredServices, catalog), parent, bindings.Identity(spec.id)));
                }
            }
            return result;
        }

        private static SceneKey[] Keys(string[] names, string[] services, SceneCatalog? catalog)
        {
            var scenes = names.Select(k => new SceneKey(k));
            if (catalog != null) scenes = scenes.Concat(services.Select(id => catalog.Service(id).Provider));
            return scenes.Distinct().ToArray();
        }

        /// <summary>Validate topology without constructing any game-owned views.</summary>
        public void Validate(SceneCatalog catalog)
        {
            foreach (var key in sessions.SelectMany(s => s.scenes).Concat(screens.SelectMany(s => s.scenes)))
                if (!catalog.Contains(key)) throw new ArgumentException("Unknown navigation scene " + key);
            foreach (var id in sessions.SelectMany(s => s.requiredServices).Concat(screens.SelectMany(s => s.requiredServices)))
                _ = catalog.Service(id);
            ValidateTopology();
        }

        internal void ValidateTopology()
        {
            _ = Options();
            _ = Sessions(new NavigationBindings());
            var ids = screens.ToDictionary(s => s.id, StringComparer.Ordinal);
            foreach (var screen in screens)
            {
                if (string.IsNullOrWhiteSpace(screen.id) || screen.id.Contains("/") ||
                    string.IsNullOrWhiteSpace(screen.arguments) || (screen.Modal && screen.root))
                    throw new ArgumentException("Invalid screen definition " + screen.id);
                if (!string.IsNullOrEmpty(screen.session) && !sessions.Any(s => s.id == screen.session))
                    throw new ArgumentException("Unknown session " + screen.session);
            }
            var edges = new HashSet<(string, string)>();
            foreach (var route in routes)
                if (!ids.ContainsKey(route.from) || !ids.ContainsKey(route.to) || ids[route.from].Modal ||
                    ids[route.to].Modal || !edges.Add((route.from, route.to)))
                    throw new ArgumentException("Invalid navigation route " + route.from + " → " + route.to);
            var visited = new HashSet<string>(StringComparer.Ordinal);
            var pending = new Queue<string>(screens.Where(s => s.root).Select(s => s.id));
            if (pending.Count == 0) throw new ArgumentException("Missing start screen.");
            var outgoing = routes.ToLookup(r => r.from);
            while (pending.Count != 0)
            {
                var id = pending.Dequeue();
                if (!visited.Add(id)) continue;
                foreach (var route in outgoing[id]) pending.Enqueue(route.to);
            }
            foreach (var page in screens)
                if (!page.Modal && !visited.Contains(page.id)) throw new ArgumentException("Unreachable screen " + page.id);
        }
    }

    public sealed class NavigationBindings
    {
        private readonly Dictionary<string, Func<NavigationCatalogAsset.ScreenSpec, Session?, SceneKey[], ScreenDefinition>> _make =
            new(StringComparer.Ordinal);
        private readonly Dictionary<string, Func<object?, object>> _keys = new(StringComparer.Ordinal);

        public NavigationBindings ShareBy(string id, Func<object?, object> identity)
        {
            _keys.Add(id, identity ?? throw new ArgumentNullException(nameof(identity)));
            return this;
        }
        internal Func<object?, object>? Identity(string id) => _keys.TryGetValue(id, out var get) ? get : null;

        public NavigationBindings Screen<T>(string id, Func<ScreenContext, T, NavigationView> factory)
        {
            _make.Add(id, (spec, session, keys) =>
            {
                Check(spec, typeof(T), null);
                return new Screen<T>(id, factory, keys,
                    spec.root, session, spec.singleInstance);
            });
            return this;
        }

        public NavigationBindings Dialog<T, TResult>(string id, Func<ScreenContext, T, NavigationView> factory)
        {
            _make.Add(id, (spec, session, keys) =>
            {
                Check(spec, typeof(T), typeof(TResult));
                return new Dialog<T, TResult>(id, factory, keys,
                    spec.dismissOnBack, session, spec.singleInstance);
            });
            return this;
        }

        private static void Check(NavigationCatalogAsset.ScreenSpec spec, Type arguments, Type? result)
        {
            if (spec.arguments != arguments.FullName || (spec.Modal ? spec.result : null) != result?.FullName)
                throw new ArgumentException("View binding does not match the declared types of " + spec.id);
        }

        internal ScreenDefinition Create(NavigationCatalogAsset.ScreenSpec spec, Session? session, SceneKey[] keys) =>
            _make.TryGetValue(spec.id, out var factory) ? factory(spec, session, keys) :
                throw new ArgumentException("Missing view factory for " + spec.id);
    }

    public sealed class NavigationProgram
    {
        private readonly Dictionary<string, ScreenDefinition> _pages;
        internal NavigationProgram(Dictionary<string, ScreenDefinition> pages, Route[] routes)
        {
            _pages = pages;
            Map = new NavigationMap(pages.Values, routes);
        }
        public NavigationMap Map { get; }
        public Screen<T> Screen<T>(string id) => (Screen<T>)_pages[id];
        public Dialog<T, TResult> Dialog<T, TResult>(string id) => (Dialog<T, TResult>)_pages[id];
    }
}
