using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;

namespace USceneGraph.Unity.Editor
{
    // A preview is bound to the exact setup the user saw. Never infer membership from a
    // preload, object reference, or the subset that happens to be visible on the canvas.
    internal sealed class WorksetPlan
    {
        internal sealed class Item
        {
            internal string Key;
            internal string Path;
            internal bool Required;
            internal bool Loaded;
        }

        private GraphDocument _document;
        internal bool Current => _document?.IsCurrentCatalog == true;
        internal readonly List<Item> Scenes = new();
        internal readonly List<string> Errors = new();
        internal readonly SceneSetup[] Before = EditorSceneManager.GetSceneManagerSetup();
        internal SceneSetup[] Closing { get; private set; }
        internal string Active { get; private set; }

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
