using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace USceneGraph.Unity
{
    /// <summary>
    /// Optional, on the same root as SceneEntry. Put gameplay initialization here.
    /// Unity messages on this root can run during Hold. Never wait on another acquisition from a hook.
    /// </summary>
    [DisallowMultipleComponent, RequireComponent(typeof(SceneEntry))]
    public abstract class SceneController : MonoBehaviour
    {
        /// <summary>Stage local typed exports once per Run, before InitializeAsync.</summary>
        [SceneLifecycle]
        public virtual void RegisterExports(SceneExports exports) { }

        /// <summary>Read declared dependencies while content is still inactive.</summary>
        [SceneLifecycle]
        public virtual Task InitializeAsync(SceneActivation activation, CancellationToken lifetime) =>
            Task.CompletedTask;

        /// <summary>Finish starting the enabled content. Exports are still private.</summary>
        [SceneLifecycle]
        public virtual Task ActivateAsync(SceneActivation activation, CancellationToken lifetime) =>
            Task.CompletedTask;

        /// <summary>Undo a complete or partial ActivateAsync, after public handles have expired.</summary>
        [SceneLifecycle]
        public virtual Task DeactivateAsync(SceneActivation activation, CancellationToken cleanup) =>
            Task.CompletedTask;

        /// <summary>Undo a complete or partial InitializeAsync, with content disabled.</summary>
        [SceneLifecycle]
        public virtual Task TerminateAsync(SceneActivation activation, CancellationToken cleanup) =>
            Task.CompletedTask;
    }
}
