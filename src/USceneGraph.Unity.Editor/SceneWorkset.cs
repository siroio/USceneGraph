using System;
using UnityEditor;
using UnityEngine;

namespace USceneGraph.Unity.Editor
{
    /// <summary>Editor でまとめて開くシーンを共有するためのアセット。必須依存とテスト起点はカタログから取得する。</summary>
    [CreateAssetMenu(fileName = "SceneWorkset", menuName = "USceneGraph/Scene Workset")]
    public sealed class SceneWorkset : ScriptableObject
    {
        /// <summary>必須依存とテスト再生の設定を参照するカタログ。</summary>
        public SceneCatalogAsset catalog;

        /// <summary>作業のために明示的に選択したシーン。</summary>
        public SceneAsset[] scenes = Array.Empty<SceneAsset>();

        /// <summary>複数のシーンを開いた後にアクティブにするシーン。</summary>
        public SceneAsset activeScene;
    }
}
