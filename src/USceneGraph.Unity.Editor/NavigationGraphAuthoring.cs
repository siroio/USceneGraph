using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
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

        private void Change(string title, Action<NavigationCatalogAsset> edit)
        {
            Check();
            var copy = Object.Instantiate(_asset);
            try
            {
                edit(copy);
                copy.ValidateTopology();
                Undo.RecordObject(_asset, "Navigation " + title);
                _asset.screens = copy.screens;
                _asset.routes = copy.routes;
                _asset.sessions = copy.sessions;
                EditorUtility.SetDirty(_asset);
            }
            finally { Object.DestroyImmediate(copy); }
        }

        public void Add(string id, string from = null, bool modal = false)
        {
            Change("Add", data =>
            {
                var screen = new Spec { id = id, root = !modal && string.IsNullOrEmpty(from),
                    result = modal ? "System.Boolean" : "" };
                data.screens = data.screens.Append(screen).ToArray();
                if (!modal && !string.IsNullOrEmpty(from))
                    data.routes = data.routes.Append(new Link { from = from, to = id }).ToArray();
            });
        }

        public void Connect(string from, string to) =>
            Change("Connect", data => data.routes = data.routes.Append(new Link { from = from, to = to }).ToArray());

        public void Remove(IEnumerable<string> screens, IEnumerable<(string From, string To)> links)
        {
            var ids = new HashSet<string>(screens);
            var edges = new HashSet<(string, string)>(links);
            Change("Remove", data =>
            {
                data.screens = data.screens.Where(s => !ids.Contains(s.id)).ToArray();
                data.routes = data.routes.Where(r => !ids.Contains(r.from) && !ids.Contains(r.to) &&
                    !edges.Contains((r.from, r.to))).ToArray();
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
                spec.singleInstance = single;
                spec.dismissOnBack = dismiss;
            });
        }

        public void AssignSession(IEnumerable<string> screens, string session)
        {
            var ids = new HashSet<string>(screens);
            Change("Session", data =>
            {
                foreach (var item in data.screens.Where(s => ids.Contains(s.id))) item.session = session;
            });
        }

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
