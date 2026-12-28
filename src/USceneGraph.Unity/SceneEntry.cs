using System;
using System.Collections.Generic;
using UnityEngine;

namespace USceneGraph.Unity
{
    /// <summary>Place on the single active root of a managed scene. Gameplay lives under Content Root.</summary>
    [DefaultExecutionOrder(-32000)]
    [DisallowMultipleComponent]
    public sealed class SceneEntry : MonoBehaviour
    {
        [Serializable]
        private sealed class ObjectExport
        {
            public string id = "";
            public GameObject target = null!;
            public bool required = false;
        }

        [SerializeField] private GameObject contentRoot = null!;
        [SerializeField] private ObjectExport[] objects = Array.Empty<ObjectExport>();

        private UnitySceneInstance? _instance;
        private SceneExports? _exports;
        public GameObject ContentRoot => contentRoot;

#if UNITY_EDITOR
        // When loaded additively during Play Mode Unity calls scene processors after Awake.
        private void Awake()
        {
            if (contentRoot && contentRoot.transform.parent == transform)
                contentRoot.SetActive(false);
        }
#endif

        internal SceneController? Bind(UnitySceneInstance instance)
        {
            if (!isActiveAndEnabled || transform.parent != null ||
                !contentRoot || contentRoot.transform.parent != transform || transform.childCount != 1)
                throw new InvalidOperationException("SceneEntry needs a single direct content child and an active root.");
            if (contentRoot.activeSelf)
                throw new InvalidOperationException("The content root was active before Run. Check the scene processor.");

            SceneController? controller = null;
            foreach (var script in GetComponentsInChildren<MonoBehaviour>(true))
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

            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in objects)
            {
                if (string.IsNullOrWhiteSpace(item.id) || !ids.Add(item.id))
                    throw new InvalidOperationException("Missing or duplicate export ID: " + item.id);
                if (!item.target || !item.target.transform.IsChildOf(contentRoot.transform))
                    throw new InvalidOperationException("Export must reference a local content object: " + item.id);
            }
            _instance = instance;
            return controller;
        }

        internal void Stage(SceneActivation activation, SceneController? controller)
        {
            if (!contentRoot || contentRoot.activeSelf)
                throw new InvalidOperationException("Missing or already running content root.");

            _exports = new SceneExports(activation, gameObject.scene);
            foreach (var item in objects)
                if (item.required || item.target) _exports.Publish(item.id, item.target!, item.required);
            if (controller) controller!.RegisterExports(_exports);
        }

        private void LateUpdate()
        {
            if (_instance != null && _instance.CheckIntegrity()) _exports?.CheckTargets();
        }

        private void OnDisable()
        {
            if (_instance != null && !_instance.Releasing && !_instance.Loader.SessionEnded)
                _ = _instance.CheckAfterDisableAsync();
        }

        internal void StopMonitoring() => _exports = null;
    }
}
