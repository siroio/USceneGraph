using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace USceneGraph.Unity.Editor
{
    /// <summary>グラフで指定したシーンや参照元を Unity のシーン編集画面と Project ウィンドウで開く操作。</summary>
    internal static class SceneNavigation
    {
        /// <summary>選択したシーンと必須の依存先だけをまとめて開く。</summary>
        internal static bool OpenRequired(GraphNode start)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || start.IsScope || start.State != null) return false;
            return OpenAll(GraphQuery.Trace(start).ToArray());
        }

        /// <summary>同じグループのシーンを抽出してまとめて開く。</summary>
        internal static bool OpenGroup(GraphDocument document, string group)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || document.Sample != null ||
                string.IsNullOrWhiteSpace(group)) return false;
            var nodes = GraphQuery.Required(document.Scenes.Values.Where(n => n.Layout.group == group)).ToArray();
            return nodes.Length != 0 && OpenAll(nodes);
        }

        /// <summary>対象の全シーンを先に確認し、参照だけの相手を自動で開かずに必要なものを追加する。</summary>
        private static bool OpenAll(GraphNode[] nodes)
        {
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

        /// <summary>シーンアセットを Project ウィンドウで示す。</summary>
        internal static void Ping(string path)
        {
            var scene = AssetDatabase.LoadAssetAtPath<SceneAsset>(path);
            if (!scene) return;
            Selection.activeObject = scene;
            EditorGUIUtility.PingObject(scene);
        }

        /// <summary>開いているシーンを再利用し、未ロードなら既存の構成を残したまま追加で開く。</summary>
        internal static Scene Open(string path)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || !AssetDatabase.LoadAssetAtPath<SceneAsset>(path))
                return default;
            var scene = SceneManager.GetSceneByPath(path);
            return scene.isLoaded ? scene : EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
        }

        /// <summary>参照を宣言したシーンを開き、記録した位置から元のコンポーネントを選択する。</summary>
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
