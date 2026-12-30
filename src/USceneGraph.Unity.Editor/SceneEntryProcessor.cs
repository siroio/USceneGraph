using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine.SceneManagement;

namespace USceneGraph.Unity.Editor
{
    /// <summary>ビルド用シーンのコンテンツを、所有者が実行を開始するまで非アクティブにしておく処理。</summary>
    [BuildCallbackVersion(2)]
    internal sealed class SceneEntryProcessor : IProcessSceneWithReport
    {
        /// <summary>Unity がビルド用のシーンを処理する順番。</summary>
        public int callbackOrder => 0;

        /// <summary>編集中のシーンを保存せず、ビルド用の複製で SceneEntry 直下のコンテンツだけを無効にする。バンドルのビルドではレポートが空の場合もある。</summary>
        public void OnProcessScene(Scene scene, BuildReport report)
        {
            if (report == null && EditorApplication.isPlayingOrWillChangePlaymode) return;
            foreach (var root in scene.GetRootGameObjects())
            foreach (var entry in root.GetComponentsInChildren<SceneEntry>(true))
            {
                var content = entry.ContentRoot;
                if (content && content.transform.parent == entry.transform && content.scene == scene)
                    content.SetActive(false);
            }
        }
    }
}
