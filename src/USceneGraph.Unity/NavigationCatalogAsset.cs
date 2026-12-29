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
            public string arguments = "";
            public TransitionOrder order;
            public string effect = "";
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
            public bool generateArguments;
            public string backResult = "";
            public bool skipBack;
            public string treeParent = "";
            public Shortcut shortcut;
            public string shortcutScope = "";
            public bool preloadAll;
            [Min(0)] public int preparationMiB;
            public string effect = "";
            public bool singleInstance;
            public bool dismissOnBack = true;
            public string[] scenes = Array.Empty<string>();
            public string[] requiredServices = Array.Empty<string>();
#if UNITY_EDITOR
            [Tooltip("同じビューを複数の画面で使用する場合に割り当てます。")]
            public UnityEditor.MonoScript? viewScript;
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
            public TransitionOrder order;
            public string effect = "";
        }

        public SessionSpec[] sessions = Array.Empty<SessionSpec>();
        public ScreenSpec[] screens = Array.Empty<ScreenSpec>();
        public Link[] routes = Array.Empty<Link>();
        public RouterMode router;
        public TransitionMode transition;
        public TransitionOrder order;
        [Min(0)] public int unpreloadAdjacentDepth = 1;
        [Min(0)] public int maxResidentMiB;
        public bool manageLoadingPriority;
        [Min(0)] public int preloadDepth;
        [Min(0)] public int maxPreloads = 4;
        [Min(0)] public int preloadBudgetMiB = 128;

        public NavigationOptions Options() => new()
        {
            Mode = transition,
            Order = order,
            UnpreloadAdjacentDepth = unpreloadAdjacentDepth,
            MaxResidentMiB = maxResidentMiB > 0 ? maxResidentMiB : long.MaxValue,
            BeginLoading = manageLoadingPriority ? UnityLoadingPriority.Enter : null,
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
            var program = new NavigationProgram(pages, sessionMap, CreateMap(pages), Options());
            program.Options.CreateEffect = bindings.Effects(this);
#if UNITY_EDITOR
            Sources.Add(program.Map, this);
#endif
            return program;
        }

        internal Dictionary<string, Session> Sessions(NavigationBindings bindings, SceneCatalog? catalog = null, bool validating = false)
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
                    result.Add(spec.id, bindings.CreateSession(spec, Keys(spec.scenes, spec.requiredServices, catalog), parent, validating));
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

        private NavigationMap CreateMap(Dictionary<string, ScreenDefinition> pages)
        {
            var byId = screens.ToDictionary(s => s.id, StringComparer.Ordinal);
            ScreenDefinition? Lookup(string id)
            {
                if (string.IsNullOrEmpty(id)) return null;
                if (pages.TryGetValue(id, out var page)) return page;
                throw new ArgumentException("Unknown tree screen " + id);
            }
            var links = routes.Select(r => new Route(pages[r.from], pages[r.to],
                r.preload || byId[r.from].preloadAll, r.priority, r.order));
            bool tree = router == RouterMode.Tree;
            var rules = screens.Where(s => !s.Modal).Select(s => new ScreenRule(pages[s.id], !s.skipBack,
                tree ? Lookup(s.treeParent) : null, tree ? s.shortcut : Shortcut.None,
                tree && s.shortcut == Shortcut.Scoped ? Lookup(s.shortcutScope) : null));
            return new NavigationMap(router, pages.Values, links, rules);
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

        internal void ValidateTopology() => ValidateTopology(false);

        internal void ValidateTopology(bool draft)
        {
            if (unpreloadAdjacentDepth < 0 || maxResidentMiB < 0 ||
                !Enum.IsDefined(typeof(TransitionMode), transition) || !Enum.IsDefined(typeof(TransitionOrder), order) ||
                !Enum.IsDefined(typeof(RouterMode), router))
                throw new ArgumentException("Invalid navigation options.");
            _ = Options();
            _ = Sessions(new NavigationBindings(), validating: true);
            var ids = screens.ToDictionary(s => s.id, StringComparer.Ordinal);
            foreach (var screen in screens)
            {
                if (string.IsNullOrWhiteSpace(screen.id) || screen.id.Contains("/") ||
                    (!screen.generateArguments && string.IsNullOrWhiteSpace(screen.arguments)) ||
                    screen.preparationMiB < 0 || screen.Modal && (screen.root || !string.IsNullOrEmpty(screen.backResult)))
                    throw new ArgumentException("Invalid screen definition " + screen.id);
                if (!string.IsNullOrEmpty(screen.session) && !sessions.Any(s => s.id == screen.session))
                    throw new ArgumentException("Unknown session " + screen.session);
            }
            var edges = new HashSet<(string, string)>();
            foreach (var route in routes)
                if (!ids.ContainsKey(route.from) || !ids.ContainsKey(route.to) || ids[route.from].Modal ||
                    ids[route.to].Modal || !edges.Add((route.from, route.to)))
                    throw new ArgumentException("Invalid navigation route " + route.from + " → " + route.to);
            if (sessions.Any(s => !Enum.IsDefined(typeof(TransitionOrder), s.order)) ||
                routes.Any(r => !Enum.IsDefined(typeof(TransitionOrder), r.order)))
                throw new ArgumentException("Unknown transition order.");
            // Allow configuring an empty graph before adding its first root. Saving, generating
            // and binding still require an entry point.
            if (draft && screens.Length == 0) return;
            // Apply the runtime policy to placeholders, without running a game factory or loading a scene.
            var pages = screens.ToDictionary(s => s.id, s => s.Modal
                ? (ScreenDefinition)new Dialog<int, bool>(s.id, (_, _) => throw new NotSupportedException())
                : new Screen<int>(s.id, (_, _) => throw new NotSupportedException(), root: s.root), StringComparer.Ordinal);
            _ = CreateMap(pages);
            if (router != RouterMode.Routes) return;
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

}
