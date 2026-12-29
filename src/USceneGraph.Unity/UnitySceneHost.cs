using System;
using System.Threading;
using System.Threading.Tasks;
using USceneGraph.Navigation;
using USceneGraph.Streaming;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace USceneGraph.Unity
{
    /// <summary>Own one scene runtime per game session. Construct on Unity's main thread in Play Mode.</summary>
    public sealed class UnitySceneHost : IAsyncDisposable
    {
        private readonly UnitySceneLoader _loader;

        public SceneRuntime Runtime { get; }
        public NavigationHost? Navigation => NavigationHost.Find(Runtime);
        public WorldStream? World => WorldStream.Find(Runtime);

        public NavigationHost StartNavigation(NavigationMap map, NavigationOptions? options = null,
            VisualElement? backRoot = null)
        {
            UnitySceneLoader.CheckThread();
            var host = new NavigationHost(Runtime, map, options);
            _ = UpdateNavigationAsync(host, options?.BackKeyProvider == null ? backRoot : null);
            return host;
        }

        /// <summary>Controls can consume NavigationCancelEvent first. A custom provider replaces panel input.</summary>
        public NavigationHost StartNavigation(NavigationProgram program, VisualElement? backRoot = null) =>
            StartNavigation(program.Map, program.Options, backRoot);

        private static readonly global::Unity.Profiling.ProfilerMarker NavigationUpdate = new("USceneGraph.Navigation.Update");

        private async Awaitable UpdateNavigationAsync(NavigationHost host, VisualElement? backRoot)
        {
            void Cancel(NavigationCancelEvent evt)
            {
                if (host.Lifetime.IsCancellationRequested || Navigation != host) return;
                var task = host.BackAsync();
                if (task.IsCompletedSuccessfully && task.Result.Status == NavigationStatus.Unhandled) return;
                evt.StopImmediatePropagation();
            }

            var exit = Application.exitCancellationToken;
            try
            {
                backRoot?.RegisterCallback<NavigationCancelEvent>(Cancel);
                while (!exit.IsCancellationRequested && Runtime.Root.IsOpen)
                {
                    await Awaitable.NextFrameAsync(exit);
                    if (Navigation != host) break;
                    using (NavigationUpdate.Auto()) host.Tick(Time.unscaledDeltaTime);
                }
            }
            catch (OperationCanceledException) when (exit.IsCancellationRequested) { }
            catch (Exception error) { Debug.LogException(error); }
            finally { backRoot?.UnregisterCallback<NavigationCancelEvent>(Cancel); }
        }

        public WorldStream StartWorld(WorldIndex index, WorldOptions? options = null)
        {
            UnitySceneLoader.CheckThread();
            return new WorldStream(Runtime, index, options);
        }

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

        public async ValueTask DisposeAsync()
        {
            var navigation = Navigation;
            var stream = World;
            if (navigation != null || stream != null)
                await Task.WhenAll(navigation?.DisposeAsync().AsTask() ?? Task.CompletedTask,
                    stream?.DisposeAsync().AsTask() ?? Task.CompletedTask);
            await Runtime.DisposeAsync();
        }
    }
}
