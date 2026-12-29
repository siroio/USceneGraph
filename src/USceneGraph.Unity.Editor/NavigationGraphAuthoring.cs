using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using USceneGraph.Navigation;
using Object = UnityEngine.Object;
using Spec = USceneGraph.Unity.NavigationCatalogAsset.ScreenSpec;
using Link = USceneGraph.Unity.NavigationCatalogAsset.Link;

namespace USceneGraph.Unity.Editor
{
    /// <summary>Validate the complete edit before touching the serialized asset or creating an Undo record.</summary>
    public sealed class NavigationGraphAuthoring
    {
        private readonly NavigationCatalogAsset _asset;
        public NavigationGraphAuthoring(NavigationCatalogAsset asset) =>
            _asset = asset ? asset : throw new ArgumentNullException(nameof(asset));

        private void Check()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode ||
                (EditorUtility.IsPersistent(_asset) && !AssetDatabase.IsOpenForEdit(_asset)))
                throw new InvalidOperationException("読み取り専用のため変更できません。");
        }

        internal void Change(string title, Action<NavigationCatalogAsset> edit)
        {
            Check();
            var copy = Object.Instantiate(_asset);
            try
            {
                edit(copy);
                copy.ValidateTopology(draft: true);
                Undo.RecordObject(_asset, "Navigation " + title);
                copy.name = _asset.name;
                EditorUtility.CopySerializedIfDifferent(copy, _asset);
                EditorUtility.SetDirty(_asset);
            }
            finally { Object.DestroyImmediate(copy); }
        }

        public void Add(string id, string from = null, bool modal = false, string session = "")
        {
            Change("Add", data =>
            {
                var screen = new Spec { id = id, session = session, root = !modal && string.IsNullOrEmpty(from),
                    result = modal ? "System.Boolean" : "" };
                data.screens = data.screens.Append(screen).ToArray();
                if (!modal && !string.IsNullOrEmpty(from))
                    data.routes = data.routes.Append(new Link { from = from, to = id }).ToArray();
            });
        }

        public void Connect(string from, string to) =>
            Change("Connect", data =>
            {
                if (data.router == RouterMode.Tree)
                {
                    var page = data.screens.FirstOrDefault(s => s.id == to);
                    var original = data.routes.Where(r => r.to == to).ToArray();
                    if (page != null && !page.root && string.IsNullOrEmpty(page.treeParent) && original.Length == 1)
                        page.treeParent = original[0].from;
                }
                data.routes = data.routes.Append(new Link { from = from, to = to }).ToArray();
            });

        public void SetRouter(RouterMode mode) => Change("Router", data => data.router = mode);

        public void AddSession(string id, string parent = "", IEnumerable<string> members = null)
        {
            Change("Create session", data =>
            {
                data.sessions = data.sessions.Append(new NavigationCatalogAsset.SessionSpec { id = id, parent = parent }).ToArray();
                if (members == null) return;
                var ids = new HashSet<string>(members);
                foreach (var screen in data.screens.Where(s => ids.Contains(s.id))) screen.session = id;
            });
        }

        public void SetSessionParent(string id, string parent) =>
            Change("Session parent", data => data.sessions.Single(s => s.id == id).parent = parent);

        public void RemoveSession(string id)
        {
            Change("Remove session", data =>
            {
                var section = data.sessions.Single(s => s.id == id);
                foreach (var screen in data.screens.Where(s => s.session == id)) screen.session = section.parent;
                foreach (var child in data.sessions.Where(s => s.parent == id)) child.parent = section.parent;
                data.sessions = data.sessions.Where(s => s != section).ToArray();
            });
        }

        public void SetView(string id, MonoScript script) =>
            EditScreen(id, screen =>
            {
                if (script) SceneBindingSource.ViewType(screen, script);
                screen.viewScript = script;
            });

        public void SetRouting(string id, bool backTarget, string parent, Shortcut shortcut, string scope)
        {
            Change("Screen routing", data =>
            {
                var screen = data.screens.Single(s => s.id == id && !s.Modal);
                screen.skipBack = !backTarget;
                screen.treeParent = parent;
                screen.shortcut = shortcut;
                screen.shortcutScope = shortcut == Shortcut.Scoped ? scope : "";
            });
        }

        internal void EditScreen(string id, Action<Spec> edit) =>
            Change("Screen", data => edit(data.screens.Single(s => s.id == id)));

        internal void EditSession(string id, Action<NavigationCatalogAsset.SessionSpec> edit) =>
            Change("Session", data => edit(data.sessions.Single(s => s.id == id)));

        internal void EditRoute(string from, string to, Action<Link> edit) =>
            Change("Route", data => edit(data.routes.Single(r => r.from == from && r.to == to)));

        public void Remove(IEnumerable<string> screens, IEnumerable<(string From, string To)> links)
        {
            var ids = new HashSet<string>(screens);
            var edges = new HashSet<(string, string)>(links);
            Change("Remove", data =>
            {
                data.screens = data.screens.Where(s => !ids.Contains(s.id)).ToArray();
                data.routes = data.routes.Where(r => !ids.Contains(r.from) && !ids.Contains(r.to) &&
                    !edges.Contains((r.from, r.to))).ToArray();
                foreach (var page in data.screens)
                    if (ids.Contains(page.treeParent) || edges.Contains((page.treeParent, page.id))) page.treeParent = "";
            });
        }

        public void SetPreload(string from, string to, bool enabled, int priority)
        {
            Change("Preload", data =>
            {
                var edge = data.routes.Single(r => r.from == from && r.to == to);
                edge.preload = enabled;
                edge.priority = priority;
            });
        }

        public void SetOptions(string id, bool root, bool single, bool dismiss)
        {
            Change("Screen options", data =>
            {
                var spec = data.screens.Single(s => s.id == id);
                spec.root = root;
                if (root) spec.treeParent = "";
                spec.singleInstance = single;
                spec.dismissOnBack = dismiss;
            });
        }

        public void AssignSession(IEnumerable<string> screens, string session) =>
            Reparent(screens, Array.Empty<string>(), session);

        /// <summary>Move the selected screens and subtrees in one validated, undoable edit.</summary>
        public void Reparent(IEnumerable<string> screens, IEnumerable<string> sessions, string parent)
        {
            var pages = new HashSet<string>(screens, StringComparer.Ordinal);
            var sections = new HashSet<string>(sessions, StringComparer.Ordinal);
            Change("Session", data =>
            {
                if (!string.IsNullOrEmpty(parent) && !data.sessions.Any(s => s.id == parent))
                    throw new ArgumentException("Unknown session " + parent);
                foreach (var page in data.screens)
                    if (pages.Remove(page.id)) page.session = parent;
                foreach (var section in data.sessions)
                    if (sections.Remove(section.id)) section.parent = parent;
                if (pages.Count != 0 || sections.Count != 0) throw new ArgumentException("Unknown selection.");
            });
        }

        public void AutoLayout() => Move(NavigationLayout.Positions(_asset));

        public void Move(IReadOnlyDictionary<string, Vector2> positions)
        {
            Check();
            Undo.RecordObject(_asset, "Navigation Move");
            foreach (var screen in _asset.screens)
                if (positions.TryGetValue(screen.id, out var position))
                {
                    screen.position = position;
                    screen.positioned = true;
                }
            EditorUtility.SetDirty(_asset);
        }

        public void Save()
        {
            Check();
            _asset.ValidateTopology();
            AssetDatabase.SaveAssetIfDirty(_asset);
        }
    }
}
