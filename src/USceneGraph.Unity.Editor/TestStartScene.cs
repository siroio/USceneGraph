using UnityEditor;
using UnityEditor.SceneManagement;

namespace USceneGraph.Unity.Editor
{
    /// <summary>次の一回のテスト再生だけ開始シーンを変更する。編集時のシーン構成の復元は Unity に任せる。</summary>
    [InitializeOnLoad]
    internal static class TestStartScene
    {
        /// <summary>変更前の再生開始シーンの GUID を保持する SessionState のキー。</summary>
        private const string Previous = "USceneGraph.TestStart.Previous";

        /// <summary>一時指定したシーンの GUID を保持し、後から行われたユーザーの変更を見分けるキー。</summary>
        private const string Temporary = "USceneGraph.TestStart.Temporary";

        /// <summary>再生の開始、取り消し、Editor の終了後に一時設定を残さないよう復元処理を登録する。</summary>
        static TestStartScene()
        {
            EditorApplication.playModeStateChanged += state =>
            {
                if (state != PlayModeStateChange.ExitingEditMode) Restore();
            };
            EditorApplication.quitting += Restore;
            if (SessionState.GetString(Temporary, "") != "") EditorApplication.delayCall += RestoreIfCancelled;
        }

        /// <summary>再生開始シーンをアセットの移動後も識別できる GUID に変換する。</summary>
        private static string GuidFor(SceneAsset scene) =>
            scene ? AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(scene)) : "";

        /// <summary>現在の設定を退避して次回の再生開始シーンを差し替える。</summary>
        internal static void Apply(SceneAsset scene)
        {
            var prior = EditorSceneManager.playModeStartScene;
            if (!scene || prior == scene) return;
            SessionState.SetString(Previous, GuidFor(prior));
            SessionState.SetString(Temporary, GuidFor(scene));
            EditorSceneManager.playModeStartScene = scene;
        }

        /// <summary>再生への移行が取り消された場合にだけ一時設定を戻す。</summary>
        internal static void RestoreIfCancelled()
        {
            if (!EditorApplication.isPlayingOrWillChangePlaymode) Restore();
        }

        /// <summary>一時指定がまだ有効なら以前の設定に戻す。ユーザーが後から選んだ設定は変更しない。</summary>
        internal static void Restore()
        {
            var temp = SessionState.GetString(Temporary, "");
            if (temp == "") return;
            var previous = SessionState.GetString(Previous, "");
            SessionState.EraseString(Temporary);
            SessionState.EraseString(Previous);
            if (GuidFor(EditorSceneManager.playModeStartScene) != temp) return;
            EditorSceneManager.playModeStartScene = string.IsNullOrEmpty(previous) ? null :
                AssetDatabase.LoadAssetAtPath<SceneAsset>(AssetDatabase.GUIDToAssetPath(previous));
        }
    }
}
