using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine.SceneManagement;

namespace USceneGraph.Unity.Editor
{
    // The Editor supplies the build copy. Never dirty or save the authored scene.
    [BuildCallbackVersion(2)]
    internal sealed class SceneEntryProcessor : IProcessSceneWithReport
    {
        public int callbackOrder => 0;

        public void OnProcessScene(Scene scene, BuildReport report)
        {
            // Scriptable Build Pipeline also passes a null report for scene bundles.
            // In Play Mode SceneEntry.Awake is earlier than this callback.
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
