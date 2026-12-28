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

            public Entry() { }

            public Entry(string key, string assetPath, params string[] requires)
            {
                this.key = key;
                this.assetPath = assetPath;
                this.requires = requires;
            }
        }

        public Entry[] scenes = Array.Empty<Entry>();

        /// <summary>Changing the asset later does not mutate a running host.</summary>
        public SceneCatalog Build()
        {
            if (scenes == null) throw new ArgumentException("Missing catalog entries.");
            var definitions = new List<SceneDefinition>(scenes.Length);
            foreach (var entry in scenes)
            {
                if (entry == null) throw new ArgumentException("Missing catalog entry.");
                var required = Array.ConvertAll(entry.requires ?? Array.Empty<string>(), key => new SceneKey(key));
                definitions.Add(SceneDefinition.ForAsset(entry.key, entry.assetPath, required));
            }
            return new SceneCatalog(definitions);
        }
    }

    internal sealed class ScenePathAttribute : PropertyAttribute { }
}
