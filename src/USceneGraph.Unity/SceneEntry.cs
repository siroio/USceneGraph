using System;
using UnityEngine;
using UnityEngine.Pool;

namespace USceneGraph.Unity
{
    /// <summary>管理対象シーンの唯一のルートに配置するコンポーネント。ゲームで使うオブジェクトは直下の ContentRoot にまとめる。</summary>
    [DefaultExecutionOrder(-32000)]
    [DisallowMultipleComponent]
    public sealed class SceneEntry : MonoBehaviour
    {
        /// <summary>Inspector で指定する公開対象と消失時の扱い。</summary>
        [Serializable]
        private sealed class ObjectExport
        {
            /// <summary>シーン内で一意の公開 ID。</summary>
            public string id = "";

            /// <summary>自シーンのコンテンツ配下にある公開対象。</summary>
            public GameObject target = null!;

            /// <summary>対象の消失をシーンの異常として扱うか。</summary>
            public bool required = false;
        }

        /// <summary>Inspector で割り当てたコンテンツの親。</summary>
        [SerializeField] private GameObject contentRoot = null!;

        /// <summary>コードを介さずに公開するローカルオブジェクトの宣言。</summary>
        [SerializeField] private ObjectExport[] objects = Array.Empty<ObjectExport>();

        /// <summary>ルートの異常や無効化を通知するシーンの実体。</summary>
        private UnitySceneInstance? _instance;

        /// <summary>現在の Run で生存を監視する公開物。</summary>
        private SceneExports? _exports;

        /// <summary>Run の間だけ有効にする、ルート直下のゲームオブジェクト。</summary>
        public GameObject ContentRoot => contentRoot;

#if UNITY_EDITOR
        /// <summary>Editor での追加ロードではシーン処理より先に呼ばれるため、直下のコンテンツを先に無効化する。</summary>
        private void Awake()
        {
            if (contentRoot && contentRoot.transform.parent == transform)
                contentRoot.SetActive(false);
        }
#endif

        /// <summary>ルート構造とコンテンツの停止状態を確認し、検証済みの実体とコントローラーを紐付ける。</summary>
        internal SceneController? Bind(UnitySceneInstance instance)
        {
            if (!isActiveAndEnabled || transform.parent != null ||
                !contentRoot || contentRoot.transform.parent != transform || transform.childCount != 1)
                throw new InvalidOperationException("SceneEntry needs a single direct content child and an active root.");
            if (contentRoot.activeSelf)
                throw new InvalidOperationException("The content root was active before Run. Check the scene processor.");

            var controller = ValidateComponents();
            ValidateExports();
            _instance = instance;
            return controller;
        }

        /// <summary>ルート上のコントローラーを特定し、Run より先に配下のゲーム処理が動いていないかを調べる。</summary>
        private SceneController? ValidateComponents()
        {
            SceneController? controller = null;
            using var pool = ListPool<MonoBehaviour>.Get(out var scripts);
            GetComponentsInChildren(true, scripts);
            foreach (var script in scripts)
            {
                if (!script) throw new InvalidOperationException("Missing MonoBehaviour in " + gameObject.scene.path);
                if (script is SceneEntry && script != this)
                    throw new InvalidOperationException("Nested SceneEntry in " + gameObject.scene.path);
                if (script is SceneController candidate)
                {
                    if (controller || candidate.gameObject != gameObject || !candidate.enabled)
                        throw new InvalidOperationException("Expected at most one enabled SceneController on the entry root.");
                    controller = candidate;
                }
                if (script.gameObject != gameObject && script.didAwake)
                    throw new InvalidOperationException($"Awake ran before Run on {script.GetType().Name} in {gameObject.scene.path}.");
            }

            return controller;
        }

        /// <summary>宣言した公開 ID に重複がなく、公開先がすべてこのシーンのコンテンツ内にあることを検証する。</summary>
        private void ValidateExports()
        {
            if (objects.Length == 0) return;
            using var pool = HashSetPool<string>.Get(out var ids);
            foreach (var item in objects)
            {
                if (string.IsNullOrWhiteSpace(item.id) || !ids.Add(item.id))
                    throw new InvalidOperationException("Missing or duplicate export ID: " + item.id);
                if (!item.target || !item.target.transform.IsChildOf(contentRoot.transform))
                    throw new InvalidOperationException("Export must reference a local content object: " + item.id);
            }
        }

        /// <summary>Inspector とコントローラーの公開物を同じ起動に登録する。</summary>
        internal void Stage(SceneActivation activation, SceneController? controller)
        {
            if (!contentRoot || contentRoot.activeSelf)
                throw new InvalidOperationException("Missing or already running content root.");

            _exports = new SceneExports(activation, gameObject.scene);
            foreach (var item in objects)
                if (item.required || item.target) _exports.Publish(item.id, item.target!, item.required);
            if (controller) controller!.RegisterExports(_exports);
        }

        /// <summary>シーンの整合性と明示的に公開した対象の生存を確認する。</summary>
        private void LateUpdate()
        {
            if (_instance != null && _instance.CheckIntegrity()) _exports?.CheckTargets();
        }

        /// <summary>通常の解放やセッション終了以外でルートが無効になった場合に整合性を再確認する。</summary>
        private void OnDisable()
        {
            if (_instance != null && !_instance.Releasing && !_instance.Loader.SessionEnded)
                _ = _instance.CheckAfterDisableAsync();
        }

        /// <summary>正常な停止の際に公開物の消失監視を終了する。</summary>
        internal void StopMonitoring() => _exports = null;
    }
}
