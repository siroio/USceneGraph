using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Experimental.GraphView;
using UnityEngine;

namespace USceneGraph.Unity.Editor
{
    /// <summary>シーンや接続先を選ぶ候補を作り、絞り込みとキーボード操作を GraphView の標準検索に委ねる。</summary>
    internal sealed class SceneGraphSearch : ScriptableObject, ISearchWindowProvider
    {
        /// <summary>検索結果の選択に必要なキーとパス。候補ごとに SceneAsset をロードしない。</summary>
        internal sealed class Choice
        {
            /// <summary>既に登録されているシーンを選択するときのカタログキー。</summary>
            internal string Key;

            /// <summary>新たに登録するシーンを選択するときのアセットパス。</summary>
            internal string Path;
        }

        /// <summary>検索ウィンドウに表示するグループと候補を含む一覧。</summary>
        private List<SearchTreeEntry> _entries;

        /// <summary>現在提示している候補から選ばれた項目を処理する関数。</summary>
        private Action<Choice> _choose;

        /// <summary>追加操作と接続先の選択に応じて、現在のカタログに適用できる候補を作る。</summary>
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

        /// <summary>検索結果の階層にラベルと選択時に必要な情報を追加する。</summary>
        private void Add(string label, string path, string key, int level)
        {
            _entries.Add(new SearchTreeEntry(new GUIContent(label, path))
                { level = level, userData = new Choice { Key = key, Path = path } });
        }

        /// <summary>Unity の検索ウィンドウへ組み立て済みの候補を返す。</summary>
        public List<SearchTreeEntry> CreateSearchTree(SearchWindowContext context) => _entries;

        /// <summary>現在の一覧に属する有効な候補を選んだ場合だけ選択処理を呼ぶ。</summary>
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
