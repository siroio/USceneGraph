using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace SharedHarbor.Editor
{
    /// <summary>ユーザーが選んだときだけデモシーン、グラフ、作業セットを開くメニュー。</summary>
    internal static class HarborMenu
    {
        /// <summary>Shared Harbor の全コマンドに共通のメニューパス。</summary>
        private const string Menu = "Tools/Shared Harbor/";

        /// <summary>編集内容の保存を確認してから Bootstrap を単独で開く。</summary>
        [MenuItem(Menu + "デモシーンを開く", false, 10)]
        private static void OpenDemo()
        {
            if (EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                EditorSceneManager.OpenScene("Assets/Scenes/Bootstrap.unity");
        }

        /// <summary>サンプルのシーン定義を Scene Graph で開く。</summary>
        [MenuItem(Menu + "Scene Graph", false, 21)]
        private static void Scenes() => Open("Harbor");

        /// <summary>画面と先読みの設定を Navigation Graph で開く。</summary>
        [MenuItem(Menu + "Navigation Graph", false, 22)]
        private static void Screens() => Open("Routes");

        /// <summary>港のマルチシーン編集用に保存した作業セットを開く。</summary>
        [MenuItem(Menu + "港の作業セット", false, 23)]
        private static void Workset() => Open("Editor/HarborEditing");

        /// <summary>再生開始中と再生中のシーン構成変更を防ぐ。</summary>
        [MenuItem(Menu + "デモシーンを開く", true)]
        [MenuItem(Menu + "港の作業セット", true)]
        private static bool CanEdit() => !EditorApplication.isPlayingOrWillChangePlaymode;

        /// <summary>データ用フォルダーからアセットを取得し、Unity に登録されたエディターを開く。</summary>
        private static void Open(string asset) =>
            AssetDatabase.OpenAsset(AssetDatabase.LoadAssetAtPath<ScriptableObject>($"Assets/Data/{asset}.asset"));
    }
}
