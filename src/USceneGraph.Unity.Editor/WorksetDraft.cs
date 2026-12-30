using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace USceneGraph.Unity.Editor
{
    /// <summary>ウィンドウ内の一時選択と保存済みの作業セットを切り替える。アセットの変更は Unity の Undo で扱う。</summary>
    [Serializable]
    internal sealed class WorksetDraft
    {
        /// <summary>作業セットタブの選択状態を再構築後に引き継ぐか。</summary>
        [SerializeField] internal bool visible;

        /// <summary>選択中の作業セットが対象とするシーンカタログ。</summary>
        [SerializeField] private SceneCatalogAsset catalog;

        /// <summary>編集中の保存済み作業セット。空なら一時選択を使う。</summary>
        [SerializeField] private SceneWorkset file;

        /// <summary>保存先を持たない一時選択のシーン一覧。</summary>
        [SerializeField] private SceneAsset[] scenes = Array.Empty<SceneAsset>();

        /// <summary>一時選択を開いた後に編集対象とするシーン。</summary>
        [SerializeField] private SceneAsset active;

        /// <summary>現在の変更を反映する作業セットアセット。</summary>
        internal SceneWorkset File => file;

        /// <summary>保存済みアセットまたは一時選択で明示されたシーン。</summary>
        internal SceneAsset[] Scenes => (file ? file.scenes : scenes) ?? Array.Empty<SceneAsset>();

        /// <summary>選択中の作業セットで編集先に指定されたシーン。</summary>
        internal SceneAsset Active => file ? file.activeScene : active;

        /// <summary>現在の選択を変更できるか。保存済みの場合はアセットの編集可否を確認する。</summary>
        internal bool Writable => !file || AssetDatabase.IsOpenForEdit(file);

        /// <summary>カタログが変わったときだけ前のアセットと一時選択を解除する。</summary>
        internal void UseCatalog(SceneCatalogAsset asset)
        {
            if (catalog == asset) return;
            catalog = asset;
            file = null;
            scenes = Array.Empty<SceneAsset>();
            active = null;
        }

        /// <summary>同じカタログの作業セットに切り替える。指定がなければ一時選択へ戻る。</summary>
        internal void Load(SceneWorkset asset)
        {
            if (asset && asset.catalog != catalog)
                throw new InvalidOperationException("作業セットのカタログが異なります。");
            file = asset;
        }

        /// <summary>重複を除いた対象と編集先を記録する。アセットを変更するときだけ Undo を登録する。</summary>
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

        /// <summary>現在の選択を重複しないパスに新しい作業セットとして保存する。</summary>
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
