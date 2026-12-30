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
    /// <summary>一つの物理シーンの Addressables ハンドルを保持する。利用者別の所有権は Core が集約する。</summary>
    internal sealed class AddressableDelivery : ILocatedScene
    {
        /// <summary>アンロード時に Addressables へ渡す取得ハンドル。</summary>
        private readonly AsyncOperationHandle<SceneInstance> _load;

        /// <summary>Addressables の完了結果が示す実際のシーン。</summary>
        public Scene Scene { get; }

        /// <summary>成功したロード操作から解放用ハンドルとシーンを取り出す。</summary>
        private AddressableDelivery(AsyncOperationHandle<SceneInstance> load)
        {
            _load = load;
            Scene = load.Result.Scene;
        }

        /// <summary>実行時に配信キーを使うロード処理を Unity アダプターへ登録する。</summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterAssembliesLoaded)]
        private static void Register() => UnitySceneLoader.LoadLocation = LoadAsync;

        /// <summary>Unity のシーンキューを止めないようアクティベーションまで完了させ、ゲームの稼働は SceneEntry で制御する。</summary>
        private static async Task<ILocatedScene> LoadAsync(string guid)
        {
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

        /// <summary>ロードハンドルを Addressables に渡し、アンロード操作のハンドルを自分で解放する。</summary>
        public async Task UnloadAsync()
        {
            if (!_load.IsValid()) throw new InvalidOperationException("Addressables lost the handle for " + Scene.path);
            var unload = AddressableAPI.UnloadSceneAsync(_load, autoReleaseHandle: false);
            try { await Observe(unload); }
            finally { if (unload.IsValid()) AddressableAPI.Release(unload); }
        }

        /// <summary>完了済みと実行中の操作を同じタスクで扱い、配信元の失敗を呼び出し側へ伝える。</summary>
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
