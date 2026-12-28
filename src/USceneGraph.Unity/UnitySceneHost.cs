using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace USceneGraph.Unity
{
    /// <summary>Own one scene runtime per game session. Construct on Unity's main thread in Play Mode.</summary>
    public sealed class UnitySceneHost : IAsyncDisposable
    {
        private readonly UnitySceneLoader _loader;

        public SceneRuntime Runtime { get; }

        public UnitySceneHost(SceneCatalog catalog, SceneRuntimeOptions? options = null)
        {
            UnitySceneLoader.CheckThread();
#if UNITY_EDITOR
            if (UnityEditor.EditorSettings.enterPlayModeOptionsEnabled &&
                (UnityEditor.EditorSettings.enterPlayModeOptions & UnityEditor.EnterPlayModeOptions.DisableSceneReload) != 0)
                throw new InvalidOperationException("Enable Reload Scene in Enter Play Mode Settings before using USceneGraph.");
#endif
            var context = SynchronizationContext.Current ??
                throw new InvalidOperationException("Unity's main thread context is not installed.");
            if (options?.SynchronizationContext != null && options.SynchronizationContext != context)
                throw new ArgumentException("Use the Unity main thread context.", nameof(options));

            options ??= new SceneRuntimeOptions();
            _loader = new UnitySceneLoader(this);
            Runtime = new SceneRuntime(catalog, _loader, new SceneRuntimeOptions
            {
                SynchronizationContext = context,
                OperationTimeout = options.OperationTimeout,
                CancellationGracePeriod = options.CancellationGracePeriod,
                MaxConcurrentLoads = options.MaxConcurrentLoads,
#if UNITY_EDITOR
                TrackDependencyReads = true,
#else
                TrackDependencyReads = options.TrackDependencyReads,
#endif
                HistoryCapacity = options.HistoryCapacity
            });
            UnitySceneLoader.Track(this);
        }

        /// <summary>Inspect a physical scene on the main thread. This does not acquire a lease.</summary>
        public bool TryGetScene(SceneInstanceId id, out Scene scene) => _loader.TryGetScene(id, out scene);

        public ValueTask DisposeAsync() => Runtime.DisposeAsync();
    }
}
