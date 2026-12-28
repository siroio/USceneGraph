using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Experimental.GraphView;
using UnityEngine;

namespace USceneGraph.Unity.Editor
{
    // The native GraphView search window handles filtering, keyboard navigation and selection.
    // Store paths rather than loading a SceneAsset for every result.
    internal sealed class SceneGraphSearch : ScriptableObject, ISearchWindowProvider
    {
        internal sealed class Choice
        {
            internal string Key;
            internal string Path;
        }

        private List<SearchTreeEntry> _entries;
        private Action<Choice> _choose;

        internal void Populate(SceneGraphAuthoring edit, string source, SceneLink kind, Action<Choice> choose)
        {
            _choose = choose;
            var entries = edit.Entries.Where(e => e != null).ToArray();
            var paths = new HashSet<string>(entries.Select(e => e.assetPath));
            if (edit.TestStartScene) paths.Add(AssetDatabase.GetAssetPath(edit.TestStartScene));
            string title = source == null ? "シーンを追加" :
                source + (kind == SceneLink.Required ? " の必須依存を追加" : " の先読みを追加");
            _entries = new List<SearchTreeEntry> { new SearchTreeGroupEntry(new GUIContent(title), 0) };
            if (source != null)
            {
                var excluded = edit.Incompatible(source, kind, true);
                foreach (var entry in entries.OrderBy(e => e.key, StringComparer.Ordinal))
                {
                    if (string.IsNullOrWhiteSpace(entry.key) || excluded.Contains(entry.key)) continue;
                    Add(entry.key + "    " + GraphElements.SceneName(entry.assetPath), entry.assetPath, entry.key, 1);
                }
            }

            var extra = AssetDatabase.FindAssets("t:Scene", new[] { "Assets" })
                .Select(AssetDatabase.GUIDToAssetPath)
                .Where(path => path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase) && !paths.Contains(path))
                .OrderBy(path => path, StringComparer.Ordinal).ToArray();
            bool group = source != null && _entries.Count > 1 && extra.Length > 0;
            if (group) _entries.Add(new SearchTreeGroupEntry(new GUIContent("未登録のシーンを追加して接続"), 1));
            foreach (var path in extra)
                Add(Path.GetFileNameWithoutExtension(path) + "    " + Path.GetDirectoryName(path)?.Replace('\\', '/'),
                    path, null, group ? 2 : 1);
        }

        private void Add(string label, string path, string key, int level)
        {
            _entries.Add(new SearchTreeEntry(new GUIContent(label, path))
                { level = level, userData = new Choice { Key = key, Path = path } });
        }

        public List<SearchTreeEntry> CreateSearchTree(SearchWindowContext context) => _entries;

        public bool OnSelectEntry(SearchTreeEntry entry, SearchWindowContext context)
        {
            if (entry.userData is not Choice choice || !_entries.Contains(entry) || _choose == null) return false;
            var choose = _choose;
            _choose = null;
            choose(choice);
            return true;
        }
    }
}
