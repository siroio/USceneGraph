using System;
using System.Collections.Generic;
using UnityEngine;

namespace USceneGraph.Unity
{
    /// <summary>Shared source for the Inspector, the scene graph and the immutable runtime catalog.</summary>
    [CreateAssetMenu(menuName = "USceneGraph/Scene Catalog", fileName = "SceneCatalog")]
    public sealed class SceneCatalogAsset : ScriptableObject
    {
        [Serializable]
        public sealed class Entry
        {
            public string key = "";
            [ScenePath] public string assetPath = "";
            public string[] requires = Array.Empty<string>();
            public string[] preloadTargets = Array.Empty<string>();
            [Min(0), Tooltip("追加メモリの見積もり。0 は未設定で、自動先読みの対象外です。")]
            public int estimatedMiB;
            public int preloadPriority;
#if UNITY_EDITOR
            [HideInInspector] public NodeLayout layout;
#endif

            public Entry() { }

            public Entry(string key, string assetPath, params string[] requires)
            {
                this.key = key;
                this.assetPath = assetPath;
                this.requires = requires;
            }
        }

        public Entry[] scenes = Array.Empty<Entry>();
        [Min(0), Tooltip("0 で自動先読みを無効にします。")] public int preloadDepth;
        [Min(0)] public int maxPreloads = 4;
        [Min(0)] public int preloadBudgetMiB = 128;

#if UNITY_EDITOR
        [Tooltip("テスト再生時だけ使う起動シーン。管理対象を含まない Bootstrap を指定します。")]
        public UnityEditor.SceneAsset? testStartScene;

        [Serializable]
        public struct NodeLayout
        {
            public bool positioned;
            public Vector2 position;
            public string group;
        }

        // Keep the exact layout used by each host without rooting an asset or a scene runtime.
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SceneCatalog,
            Dictionary<SceneKey, NodeLayout>> Layouts = new();

        public static NodeLayout GetLayout(SceneCatalog catalog, SceneKey key) =>
            Layouts.TryGetValue(catalog, out var nodes) && nodes.TryGetValue(key, out var layout) ? layout : default;
#endif

        /// <summary>Changing the asset later does not mutate a running host.</summary>
        public SceneCatalog Build()
        {
            if (scenes == null) throw new ArgumentException("Missing catalog entries.");
            var definitions = new List<SceneDefinition>(scenes.Length);
            foreach (var entry in scenes)
            {
                if (entry == null) throw new ArgumentException("Missing catalog entry.");
                var required = Array.ConvertAll(entry.requires ?? Array.Empty<string>(), key => new SceneKey(key));
                var targets = Array.ConvertAll(entry.preloadTargets ?? Array.Empty<string>(), key => new SceneKey(key));
                definitions.Add(SceneDefinition.ForAsset(entry.key, entry.assetPath, required)
                    .WithPreload(entry.estimatedMiB, entry.preloadPriority, targets));
            }
            var catalog = new SceneCatalog(definitions, new ScenePreloadLimits(preloadDepth, maxPreloads, preloadBudgetMiB));
#if UNITY_EDITOR
            var layouts = new Dictionary<SceneKey, NodeLayout>();
            foreach (var entry in scenes)
                if (entry.layout.positioned || !string.IsNullOrWhiteSpace(entry.layout.group))
                    layouts.Add(entry.key, entry.layout);
            if (layouts.Count > 0) Layouts.Add(catalog, layouts);
#endif
            return catalog;
        }
    }

    internal sealed class ScenePathAttribute : PropertyAttribute { }
}
