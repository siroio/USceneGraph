using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace USceneGraph.Unity.Editor
{
    internal static class SceneNavigation
    {
        internal static bool OpenRequired(GraphNode start)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || start.IsScope || start.State != null) return false;
            return OpenAll(GraphQuery.Trace(start).ToArray());
        }

        internal static bool OpenGroup(GraphDocument document, string group)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || document.Sample != null ||
                string.IsNullOrWhiteSpace(group)) return false;
            var nodes = document.Scenes.Values.Where(n => n.Layout.group == group)
                .SelectMany(GraphQuery.Trace).Distinct().ToArray();
            return nodes.Length != 0 && OpenAll(nodes);
        }

        private static bool OpenAll(GraphNode[] nodes)
        {
            // Preflight the entire closure before opening anything. A reference never opens its target.
            if (nodes.Any(n => n.Missing || !AssetDatabase.LoadAssetAtPath<SceneAsset>(n.Path)))
            {
                EditorWindow.focusedWindow?.ShowNotification(new GUIContent("必須シーンのパスを確認してください。"));
                return false;
            }

            var active = SceneManager.GetActiveScene();
            try
            {
                foreach (var node in nodes)
                    if (!Open(node.Path).isLoaded) return false;
                return true;
            }
            finally
            {
                if (active.IsValid() && active.isLoaded && SceneManager.GetActiveScene() != active)
                    SceneManager.SetActiveScene(active);
            }
        }

        internal static void Ping(string path)
        {
            var scene = AssetDatabase.LoadAssetAtPath<SceneAsset>(path);
            if (!scene) return;
            Selection.activeObject = scene;
            EditorGUIUtility.PingObject(scene);
        }

        internal static Scene Open(string path)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || !AssetDatabase.LoadAssetAtPath<SceneAsset>(path))
                return default;
            var scene = SceneManager.GetSceneByPath(path);
            return scene.isLoaded ? scene : EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
        }

        internal static void SelectSource(GraphEdge edge)
        {
            Scene scene = default;
            if (edge.From.State == null) scene = Open(edge.From.Path);
            else
            {
                var hosts = new List<UnitySceneHost>();
                UnitySceneLoader.CollectHosts(hosts);
                foreach (var host in hosts)
                    if (host.TryGetScene(edge.From.State.InstanceId, out scene)) break;
            }
            var source = scene.IsValid() ? edge.Location.Resolve(scene) as MonoBehaviour : null;
            if (!source)
            {
                EditorWindow.focusedWindow?.ShowNotification(new GUIContent("参照元が未ロードか変更されています。再検査してください。"));
                return;
            }
            Selection.activeGameObject = source.gameObject;
            EditorGUIUtility.PingObject(source);
        }
    }
}
