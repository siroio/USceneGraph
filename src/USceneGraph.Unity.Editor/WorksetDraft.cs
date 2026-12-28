using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace USceneGraph.Unity.Editor
{
    // The scratch selection belongs to this window. Once an asset is selected,
    // edits go through the same native Undo/Save model as the scene catalog.
    [Serializable]
    internal sealed class WorksetDraft
    {
        [SerializeField] internal bool visible;
        [SerializeField] private SceneCatalogAsset catalog;
        [SerializeField] private SceneWorkset file;
        [SerializeField] private SceneAsset[] scenes = Array.Empty<SceneAsset>();
        [SerializeField] private SceneAsset active;

        internal SceneWorkset File => file;
        internal SceneAsset[] Scenes => (file ? file.scenes : scenes) ?? Array.Empty<SceneAsset>();
        internal SceneAsset Active => file ? file.activeScene : active;
        internal bool Writable => !file || AssetDatabase.IsOpenForEdit(file);

        internal void UseCatalog(SceneCatalogAsset asset)
        {
            if (catalog == asset) return;
            catalog = asset;
            file = null;
            scenes = Array.Empty<SceneAsset>();
            active = null;
        }

        internal void Load(SceneWorkset asset)
        {
            if (asset && asset.catalog != catalog)
                throw new InvalidOperationException("作業セットのカタログが異なります。");
            file = asset;
        }

        internal void Set(IEnumerable<SceneAsset> members, SceneAsset destination)
        {
            if (!Writable) throw new InvalidOperationException("作業セットは読み取り専用です。");
            var list = members.Distinct().ToArray();
            if (file)
            {
                Undo.RecordObject(file, "Scene Graph Workset");
                file.scenes = list;
                file.activeScene = destination;
                EditorUtility.SetDirty(file);
            }
            else
            {
                scenes = list;
                active = destination;
            }
        }

        internal void Create(string path)
        {
            if (!catalog || Scenes.Length == 0) throw new InvalidOperationException("シーンを指定してください。");
            var asset = ScriptableObject.CreateInstance<SceneWorkset>();
            asset.catalog = catalog;
            asset.scenes = Scenes.ToArray();
            asset.activeScene = Active;
            AssetDatabase.CreateAsset(asset, AssetDatabase.GenerateUniqueAssetPath(path));
            file = asset;
        }
    }
}
