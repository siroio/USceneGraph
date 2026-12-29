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
            [Tooltip("通常の Player 向けカタログから除外します。")] public bool debugOnly;
            [ScenePath] public string assetPath = "";
            [HideInInspector]
            public string addressableGuid = "";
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

        [Serializable]
        public sealed class Service
        {
            public string name = "";
            public string provider = "";
            public string exportId = "";
            [Tooltip("公開する契約型の完全名")] public string contract = "";
            [Tooltip("このサービスを必須とするシーンのキー")] public string[] requiredBy = Array.Empty<string>();
        }

        public Service[] services = Array.Empty<Service>();
        public Entry[] scenes = Array.Empty<Entry>();
        public NavigationCatalogAsset? navigation;
        public WorldMapAsset? world;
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

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SceneCatalog,
            HashSet<SceneKey>> DebugScenes = new();

        internal static bool AllowsDebug(SceneCatalog catalog, SceneKey key) =>
            DebugScenes.TryGetValue(catalog, out var keys) && keys.Contains(key);

        public static NodeLayout GetLayout(SceneCatalog catalog, SceneKey key) =>
            Layouts.TryGetValue(catalog, out var nodes) && nodes.TryGetValue(key, out var layout) ? layout : default;
#endif

        /// <summary>Changing the asset later does not mutate a running host.</summary>
        public SceneCatalog Build() => Build(Application.isEditor || Debug.isDebugBuild);

        public SceneCatalog Build(bool includeDebug)
        {
            if (scenes == null) throw new ArgumentException("Missing catalog entries.");
            var definitions = new List<SceneDefinition>(scenes.Length);
            var excluded = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in scenes)
            {
                if (entry == null) throw new ArgumentException("Missing catalog entry.");
                if (!includeDebug && entry.debugOnly)
                {
                    excluded.Add(entry.key);
                    continue;
                }
                var required = Array.ConvertAll(entry.requires ?? Array.Empty<string>(), key => new SceneKey(key));
                var targets = Array.ConvertAll(entry.preloadTargets ?? Array.Empty<string>(), key => new SceneKey(key));
                SceneDefinition definition;
                if (string.IsNullOrEmpty(entry.addressableGuid))
                    definition = SceneDefinition.ForAsset(entry.key, entry.assetPath, required);
                else
                {
                    if (entry.debugOnly || !Guid.TryParseExact(entry.addressableGuid, "N", out var guid) || guid == Guid.Empty)
                        throw new ArgumentException("Invalid Addressables GUID or debug-only scene: " + entry.key);
                    definition = SceneDefinition.ForLocation(entry.key, entry.assetPath, guid.ToString("N"), required);
                }
                definitions.Add(definition.WithPreload(entry.estimatedMiB, entry.preloadPriority, targets));
            }
            var contracts = new List<SceneService>();
            foreach (var service in services)
            {
                var owners = new List<SceneKey>();
                foreach (var key in service.requiredBy)
                    if (!excluded.Contains(key)) owners.Add(key);
                if (excluded.Contains(service.provider) && owners.Count == 0) continue;
                contracts.Add(new SceneService(service.name, service.provider, service.exportId, service.contract, owners.ToArray()));
            }
            var catalog = new SceneCatalog(definitions, new ScenePreloadLimits(preloadDepth, maxPreloads, preloadBudgetMiB), contracts);
#if UNITY_EDITOR
            var layouts = new Dictionary<SceneKey, NodeLayout>();
            foreach (var entry in scenes)
                if (entry.layout.positioned || !string.IsNullOrWhiteSpace(entry.layout.group))
                    layouts.Add(entry.key, entry.layout);
            if (layouts.Count > 0) Layouts.Add(catalog, layouts);
            if (includeDebug)
            {
                var keys = new HashSet<SceneKey>();
                foreach (var entry in scenes)
                    if (entry.debugOnly) keys.Add(entry.key);
                if (keys.Count != 0) DebugScenes.Add(catalog, keys);
            }
#endif
            if (navigation) navigation!.Validate(catalog);
            if (world) world!.Validate(catalog);
            return catalog;
        }
    }

    internal sealed class ScenePathAttribute : PropertyAttribute { }
}
