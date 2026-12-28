using System;
using UnityEditor;
using UnityEngine;

namespace USceneGraph.Unity.Editor
{
    /// <summary>Shareable editor selection. Required scenes and test settings come from the catalog.</summary>
    [CreateAssetMenu(fileName = "SceneWorkset", menuName = "USceneGraph/Scene Workset")]
    public sealed class SceneWorkset : ScriptableObject
    {
        public SceneCatalogAsset catalog;
        public SceneAsset[] scenes = Array.Empty<SceneAsset>();
        public SceneAsset activeScene;
    }
}
