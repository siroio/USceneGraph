using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;

namespace USceneGraph.Unity.Editor
{
    /// <summary>ユーザーが確認する時点のシーン構成と、選択したシーンの必須依存を含めた変更予定。</summary>
    internal sealed class WorksetPlan
    {
        /// <summary>作業セットに直接指定されたシーン、または依存をたどって追加したシーン。</summary>
        internal sealed class Item
        {
            /// <summary>カタログのシーンキー。</summary>
            internal string Key;

            /// <summary>Editor でシーンを開くときのアセットパス。</summary>
            internal string Path;

            /// <summary>ユーザーの直接指定ではなく必須の依存から加わったか。</summary>
            internal bool Required;

            /// <summary>差分を作成した時点で既にロードされていたか。</summary>
            internal bool Loaded;
        }

        /// <summary>差分を計算したカタログの変更を検出するためのグラフ。</summary>
        private GraphDocument _document;

        /// <summary>差分を作った後もカタログが同じ版のままか。</summary>
        internal bool Current => _document?.IsCurrentCatalog == true;

        /// <summary>明示的な選択と必須依存を合わせた対象の一覧。</summary>
        internal readonly List<Item> Scenes = new();

        /// <summary>対象の不足、重複、編集先の不整合など適用を妨げる理由。</summary>
        internal readonly List<string> Errors = new();

        /// <summary>差分を提示したときの開いているシーンの順番、ロード状態、編集先。</summary>
        internal readonly SceneSetup[] Before = EditorSceneManager.GetSceneManagerSetup();

        /// <summary>置き換えを選択したときだけ閉じる既存のシーン。</summary>
        internal SceneSetup[] Closing { get; private set; }

        /// <summary>切り替え後に編集先として有効にするシーンのパス。</summary>
        internal string Active { get; private set; }

        /// <summary>選択から必須依存だけをたどって対象を確定する。先読み、参照、キャンバスの表示範囲は対象選択に使わない。</summary>
        internal static WorksetPlan Build(GraphDocument doc, IEnumerable<SceneAsset> selection, SceneAsset active)
        {
            var plan = new WorksetPlan { _document = doc };
            var roots = new HashSet<GraphNode>();
            var ordered = new List<GraphNode>();
            var members = new HashSet<string>(StringComparer.Ordinal);
            var loaded = new HashSet<string>(plan.Before.Where(s => s.isLoaded).Select(s => s.path));
            var byPath = new Dictionary<string, GraphNode>(StringComparer.Ordinal);
            if (doc?.Catalog == null || doc.Sample != null) plan.Errors.Add("カタログの定義を確認してください。");
            if (doc != null)
                foreach (var node in doc.Scenes.Values)
                    if (!node.Missing && !string.IsNullOrEmpty(node.Path)) byPath.TryAdd(node.Path, node);

            foreach (var scene in selection)
            {
                string path = scene ? AssetDatabase.GetAssetPath(scene) : "";
                if (!byPath.TryGetValue(path, out var node))
                    plan.Errors.Add(scene ? "カタログに未登録  " + path : "見つからないシーンがあります。");
                else if (roots.Add(node)) ordered.Add(node);
            }
            foreach (var node in GraphQuery.Required(ordered))
            {
                if (node.Missing || !AssetDatabase.LoadAssetAtPath<SceneAsset>(node.Path))
                {
                    plan.Errors.Add($"シーンが見つかりません  {node.Key}  {node.Path}");
                    continue;
                }
                if (!members.Add(node.Path))
                {
                    plan.Errors.Add("シーンの重複  " + node.Path);
                    continue;
                }
                plan.Scenes.Add(new Item { Key = node.Key, Path = node.Path,
                    Required = !roots.Contains(node), Loaded = loaded.Contains(node.Path) });
            }
            plan.Active = active ? AssetDatabase.GetAssetPath(active) : null;
            if (plan.Scenes.Count == 0 && plan.Errors.Count == 0) plan.Errors.Add("シーンを選択してください。");
            else if (plan.Scenes.Count > 0 && !members.Contains(plan.Active)) plan.Errors.Add("編集先を選択してください。");
            plan.Closing = plan.Before.Where(s => !members.Contains(s.path)).ToArray();
            return plan;
        }

        /// <summary>追加か置き換えかに応じて既存のシーン順を保ったまま、適用する構成と編集先を計算する。</summary>
        internal SceneSetup[] Target(bool additive)
        {
            var result = new List<SceneSetup>();
            var paths = new HashSet<string>(Scenes.Select(s => s.Path), StringComparer.Ordinal);
            foreach (var entry in Before)
            {
                bool requested = paths.Remove(entry.path);
                if (requested || additive)
                    result.Add(new SceneSetup { path = entry.path, isLoaded = requested || entry.isLoaded,
                        isActive = entry.path == Active });
            }
            foreach (var scene in Scenes)
                if (paths.Contains(scene.Path))
                    result.Add(new SceneSetup { path = scene.Path, isLoaded = true, isActive = scene.Path == Active });
            return result.ToArray();
        }
    }
}
