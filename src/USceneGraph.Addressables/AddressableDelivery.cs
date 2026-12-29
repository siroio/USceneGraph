using System;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.ResourceManagement.ResourceProviders;
using UnityEngine.SceneManagement;
using AddressableAPI = UnityEngine.AddressableAssets.Addressables;

[assembly: UnityEngine.Scripting.AlwaysLinkAssembly]

namespace USceneGraph.Unity
{
    // One load handle per physical scene. The Core already owns all consumer lifetimes.
    internal sealed class AddressableDelivery : ILocatedScene
    {
        private readonly AsyncOperationHandle<SceneInstance> _load;
        public Scene Scene { get; }

        private AddressableDelivery(AsyncOperationHandle<SceneInstance> load)
        {
            _load = load;
            Scene = load.Result.Scene;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterAssembliesLoaded)]
        private static void Register() => UnitySceneLoader.LoadLocation = LoadAsync;

        private static async Task<ILocatedScene> LoadAsync(string guid)
        {
            // A pending activation blocks the native scene queue. SceneEntry controls Hold/Run.
            // The default release mode also cleans up external SceneManager unloads.
            var load = AddressableAPI.LoadSceneAsync(guid, LoadSceneMode.Additive, activateOnLoad: true);
            try
            {
                await Observe(load);
                return new AddressableDelivery(load);
            }
            catch
            {
                if (load.IsValid()) AddressableAPI.Release(load);
                throw;
            }
        }

        public async Task UnloadAsync()
        {
            if (!_load.IsValid()) throw new InvalidOperationException("Addressables lost the handle for " + Scene.path);
            // Addressables consumes the load handle. Only the unload operation is ours to release.
            var unload = AddressableAPI.UnloadSceneAsync(_load, autoReleaseHandle: false);
            try { await Observe(unload); }
            finally { if (unload.IsValid()) AddressableAPI.Release(unload); }
        }

        private static Task Observe(AsyncOperationHandle<SceneInstance> handle)
        {
            var finished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void Complete(AsyncOperationHandle<SceneInstance> op)
            {
                if (op.Status == AsyncOperationStatus.Succeeded) finished.TrySetResult(true);
                else finished.TrySetException(op.OperationException ?? new InvalidOperationException("Addressables scene operation failed."));
            }
            if (handle.IsDone) Complete(handle);
            else handle.Completed += Complete;
            return finished.Task;
        }
    }
}
