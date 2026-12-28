using UnityEditor;
using UnityEditor.SceneManagement;

namespace USceneGraph.Unity.Editor
{
    /// <summary>One Play entry only. Scene restoration belongs to Unity's normal Play Mode lifecycle.</summary>
    [InitializeOnLoad]
    internal static class TestStartScene
    {
        private const string Previous = "USceneGraph.TestStart.Previous";
        private const string Temporary = "USceneGraph.TestStart.Temporary";

        static TestStartScene()
        {
            EditorApplication.playModeStateChanged += state =>
            {
                if (state != PlayModeStateChange.ExitingEditMode) Restore();
            };
            EditorApplication.quitting += Restore;
            if (SessionState.GetString(Temporary, "") != "") EditorApplication.delayCall += RestoreIfCancelled;
        }

        private static string GuidFor(SceneAsset scene) =>
            scene ? AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(scene)) : "";

        internal static void Apply(SceneAsset scene)
        {
            var prior = EditorSceneManager.playModeStartScene;
            if (!scene || prior == scene) return;
            SessionState.SetString(Previous, GuidFor(prior));
            SessionState.SetString(Temporary, GuidFor(scene));
            EditorSceneManager.playModeStartScene = scene;
        }

        internal static void RestoreIfCancelled()
        {
            if (!EditorApplication.isPlayingOrWillChangePlaymode) Restore();
        }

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
