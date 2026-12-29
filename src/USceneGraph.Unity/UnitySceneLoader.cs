using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace USceneGraph.Unity
{
    // A provider owns its native handle until Unity unloads that exact scene.
    internal interface ILocatedScene
    {
        Scene Scene { get; }
        Task UnloadAsync();
    }

    // Unity's scene events are global. These two indices only route native callbacks.
    // The Core runtime remains the sole authority for demands and lifecycle decisions.
    internal sealed class UnitySceneLoader : ISceneLoader
    {
        private static readonly Dictionary<string, UnitySceneInstance> Loading = new(StringComparer.Ordinal);
        private static readonly Dictionary<Scene, UnitySceneInstance> Loaded = new();
        private static readonly List<WeakReference<UnitySceneHost>> Hosts = new();
        internal static Func<string, Task<ILocatedScene>>? LoadLocation { get; set; }
        private static int _mainThread;
        private static int _session;
        private readonly int _createdIn = _session;
        private readonly UnitySceneHost _host;
        private readonly Dictionary<SceneInstanceId, Scene> _instances = new();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void BeginSession()
        {
            EndSession();
            _mainThread = Thread.CurrentThread.ManagedThreadId;
            ++_session;
            SceneManager.sceneLoaded += SceneLoaded;
            SceneManager.sceneUnloaded += SceneUnloaded;
            Application.quitting += EndSession;
        }

        private static void EndSession()
        {
            SceneManager.sceneLoaded -= SceneLoaded;
            SceneManager.sceneUnloaded -= SceneUnloaded;
            Application.quitting -= EndSession;
            Loading.Clear();
            Loaded.Clear();
            _mainThread = 0;

            // Enter Play Mode may keep the managed domain alive. Retire old scopes even if
            // gameplay didn't shut down explicitly. Unity itself owns physical teardown now.
            foreach (var weak in Hosts)
                if (weak.TryGetTarget(out var host) && host.Runtime.Root.IsOpen)
                    Retire(host.Runtime);
            Hosts.Clear();
        }

        internal static void Track(UnitySceneHost host)
        {
            Hosts.RemoveAll(weak => !weak.TryGetTarget(out var target) || target.Runtime.IsRetired);
            Hosts.Add(new WeakReference<UnitySceneHost>(host));
        }

#if UNITY_EDITOR
        // The caller keeps these references only for one poll. Never retain a game session in a window.
        internal static void CollectHosts(List<UnitySceneHost> hosts)
        {
            if (_mainThread == 0 || !Application.isPlaying) return;
            CheckThread();
            foreach (var weak in Hosts)
                if (weak.TryGetTarget(out var host) && !host.Runtime.IsRetired) hosts.Add(host);
        }
#endif

        private static async void Retire(SceneRuntime runtime)
        {
            try { await runtime.DisposeAsync(); }
            catch (Exception error) { Debug.LogException(error); }
        }

        internal string AssetPath(SceneKey key) => _host.Runtime.Catalog[key].AssetId;
        internal bool SessionEnded => _mainThread == 0 || _createdIn != _session;

        internal UnitySceneLoader(UnitySceneHost host) => _host = host;

        internal static void CheckThread()
        {
            if (_mainThread != Thread.CurrentThread.ManagedThreadId || !Application.isPlaying)
                throw new InvalidOperationException("Use the Unity main thread in Play Mode.");
        }

        internal bool TryGetScene(SceneInstanceId id, out Scene scene)
        {
            CheckThread();
            if (_createdIn == _session && _instances.TryGetValue(id, out scene) && scene.isLoaded) return true;
            scene = default;
            return false;
        }

#if UNITY_EDITOR
        internal static bool IsEditorScene(string path)
        {
            if (string.IsNullOrEmpty(path) || !path.EndsWith(".unity", StringComparison.Ordinal)) return false;
            var scene = UnityEditor.AssetDatabase.LoadAssetAtPath<UnityEditor.SceneAsset>(path);
            return scene && UnityEditor.AssetDatabase.GetAssetPath(scene) == path;
        }
#endif

        public async Task<ISceneInstance> LoadAsync(SceneLoadRequest request, CancellationToken token)
        {
            CheckThread();
            if (_createdIn != _session) throw new InvalidOperationException("The play session ended.");
            token.ThrowIfCancellationRequested();

            var path = request.Definition.AssetId;
            var location = request.Definition.LocationKey;
            if (Loading.ContainsKey(path) || SceneManager.GetSceneByPath(path).IsValid())
                throw new InvalidOperationException("The scene is already loaded or loading outside this request: " + path);
            var instance = new UnitySceneInstance(this, request.InstanceId, location != null);
            Loading.Add(path, instance);
            try
            {
                // Unity operations already submitted cannot be abandoned by a cancelled waiter.
                if (location == null)
                    await LoadStandardAsync(path, request.InstanceId);
                else
                {
                    if (SceneUtility.GetBuildIndexByScenePath(path) >= 0)
                        throw new ArgumentException("A scene cannot be in both the Scene List and Addressables: " + path);
                    var load = LoadLocation ?? throw new InvalidOperationException(
                        "Install the compatible Addressables package before loading " + path);
                    var delivery = await load(location);
                    if (SessionEnded) throw new InvalidOperationException("The play session ended.");
                    Bind(delivery.Scene, instance, delivery);
                }
                if (!instance.IsLoaded)
                    throw new InvalidOperationException("No matching additive scene arrived for " + path);
                return instance;
            }
            finally
            {
                if (Loading.TryGetValue(path, out var current) && current == instance)
                    Loading.Remove(path);
            }
        }

        private Task LoadStandardAsync(string path, SceneInstanceId id)
        {
            int index = SceneUtility.GetBuildIndexByScenePath(path);
            bool valid = index >= 0 && SceneUtility.GetScenePathByBuildIndex(index) == path;
#if UNITY_EDITOR
            bool editorScene = !valid && SceneCatalogAsset.AllowsDebug(_host.Runtime.Catalog, id.Key) &&
                IsEditorScene(path);
            valid |= editorScene;
#endif
            if (!valid) throw new ArgumentException("Expected an enabled full scene path in the build list: " + path);
            var operation =
#if UNITY_EDITOR
                editorScene ? UnityEditor.SceneManagement.EditorSceneManager.LoadSceneAsyncInPlayMode(path,
                    new LoadSceneParameters(LoadSceneMode.Additive)) :
#endif
                SceneManager.LoadSceneAsync(index, LoadSceneMode.Additive);
            return WaitAsync(operation);
        }

        private static void SceneLoaded(Scene scene, LoadSceneMode mode)
        {
            // Addressables supplies the authoritative Scene via the operation, not a global event.
            if (mode != LoadSceneMode.Additive || !Loading.TryGetValue(scene.path, out var instance) ||
                instance.Located || instance.WasBound) return;
            Bind(scene, instance, null);
        }

        private static void Bind(Scene scene, UnitySceneInstance instance, ILocatedScene? delivery)
        {
            if (!scene.IsValid() || !scene.isLoaded)
                throw new InvalidOperationException("The scene disappeared before binding " + instance.Id);
            instance.Bind(scene, delivery);
            Loaded.Add(scene, instance);
            instance.Loader._instances.Add(instance.Id, scene);
        }

        private static void SceneUnloaded(Scene scene)
        {
            if (!Loaded.TryGetValue(scene, out var instance)) return;
            Forget(instance);
            if (!instance.Releasing)
                _ = instance.Loader._host.Runtime.ReportUnloadedAsync(instance.Id);
        }

        internal static void Forget(UnitySceneInstance instance)
        {
            if (Loaded.TryGetValue(instance.Scene, out var owner) && owner == instance)
                Loaded.Remove(instance.Scene);
            instance.Loader._instances.Remove(instance.Id);
        }

        internal void ReportFault(SceneInstanceId id, Exception cause) =>
            _ = _host.Runtime.ReportFaultAsync(id, cause);

        internal static bool Owns(UnitySceneInstance instance) =>
            Loaded.TryGetValue(instance.Scene, out var current) && current == instance;

        internal static Task WaitAsync(AsyncOperation operation)
        {
            if (operation == null) throw new InvalidOperationException("Unity rejected the scene operation.");
            if (operation.isDone) return Task.CompletedTask;
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            operation.completed += _ => completion.TrySetResult(true);
            return completion.Task;
        }
    }
}
