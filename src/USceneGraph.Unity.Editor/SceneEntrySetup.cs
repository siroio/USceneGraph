using System;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace USceneGraph.Unity.Editor
{
    /// <summary>開いている管理対象のシーンに、ひとまとめに取り消せる Entry と Content を用意する。</summary>
    internal static class SceneEntrySetup
    {
        /// <summary>どのウィンドウからも対象が明確な、アクティブシーン用のコマンド。</summary>
        private const string Menu = "Tools/USceneGraph/アクティブシーンに SceneEntry を作成";

        /// <summary>Hierarchy に対する一回分の変更名。</summary>
        private const string Operation = "SceneEntry を作成";

        /// <summary>インポート中、再生中、Prefab やプレビューの編集中には実行しない。</summary>
        [MenuItem(Menu, true)]
        private static bool Available() => CanPrepare(SceneManager.GetActiveScene());

        /// <summary>対象が現在の編集シーンであり、保存先が書き込み可能か確認する。</summary>
        private static bool CanPrepare(Scene scene) =>
            !EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isCompiling &&
            !EditorApplication.isUpdating && PrefabStageUtility.GetCurrentPrefabStage() == null &&
            scene.IsValid() && scene.isLoaded && scene == SceneManager.GetActiveScene() &&
            !EditorSceneManager.IsPreviewScene(scene) &&
            (string.IsNullOrEmpty(scene.path) || AssetDatabase.IsOpenForEdit(scene.path));

        /// <summary>カタログからの操作は選択したシーンがアクティブのときだけ許可する。</summary>
        internal static bool Matches(string path) =>
            !string.IsNullOrEmpty(path) && SceneManager.GetActiveScene().path == path && Available();

        /// <summary>プロジェクトメニューから対象の名前と変更範囲を確認する。</summary>
        [MenuItem(Menu)]
        private static void FromMenu() => Request(SceneManager.GetActiveScene());

        /// <summary>メニューを開いた後にアクティブシーンが変わった場合は何もしない。</summary>
        internal static void FromGraph(string path)
        {
            if (Matches(path)) FromMenu();
        }

        /// <summary>シーンを保存せず、ユーザーが確認したときだけ階層を一括変更する。</summary>
        private static void Request(Scene scene)
        {
            try
            {
                var roots = Check(scene);
                var title = string.IsNullOrEmpty(scene.path) ? "未保存のシーン" : scene.path;
                if (!EditorUtility.DisplayDialog(Operation,
                    $"{title}\n\nルート {roots.Length} 件を Entry / Content の下に移します。\n" +
                    "起動用のシーンは対象にしないでください。変更後に Undo できます。", "作成", "キャンセル")) return;
                Selection.activeGameObject = Prepare(scene).gameObject;
            }
            catch (InvalidOperationException error)
            {
                EditorUtility.DisplayDialog(Operation, error.Message, "閉じる");
            }
        }

        /// <summary>既存の入口や単独で移せないコンポーネントがあれば、変更前に中止する。</summary>
        private static GameObject[] Check(Scene scene)
        {
            if (!CanPrepare(scene)) throw new InvalidOperationException("編集可能なシーンをアクティブにしてください。");
            var roots = scene.GetRootGameObjects();
            foreach (var root in roots)
            {
                if (root.GetComponentInChildren<SceneEntry>(true))
                    throw new InvalidOperationException("このシーンにはすでに SceneEntry があります。");
                if (root.GetComponentInChildren<SceneController>(true))
                    throw new InvalidOperationException("既存の SceneController は Entry に配置してください。自動で移動できません。");
                if ((root.hideFlags & (HideFlags.NotEditable | HideFlags.DontSaveInEditor)) != 0)
                    throw new InvalidOperationException($"編集できないルートがあります。{root.name}");
            }
            return roots;
        }

        /// <summary>既存ルートの順序、姿勢、アクティブ状態を保ち、失敗時には途中の変更を取り消す。</summary>
        internal static SceneEntry Prepare(Scene scene)
        {
            var roots = Check(scene);
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName(Operation);
            try
            {
                var root = new GameObject("Entry");
                Undo.RegisterCreatedObjectUndo(root, Operation);
                var content = new GameObject("Content");
                Undo.RegisterCreatedObjectUndo(content, Operation);
                Undo.SetTransformParent(content.transform, root.transform, false, Operation);
                var entry = Undo.AddComponent<SceneEntry>(root);
                using var data = new SerializedObject(entry);
                data.FindProperty("contentRoot").objectReferenceValue = content;
                data.ApplyModifiedProperties();
                foreach (var item in roots)
                    Undo.SetTransformParent(item.transform, content.transform, false, Operation);
                Undo.CollapseUndoOperations(group);
                return entry;
            }
            catch
            {
                Undo.RevertAllDownToGroup(group);
                throw;
            }
            finally { Undo.IncrementCurrentGroup(); }
        }
    }
}
