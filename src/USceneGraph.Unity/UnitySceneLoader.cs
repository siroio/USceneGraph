using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace USceneGraph.Unity
{
    /// <summary>配信元が物理シーンのアンロードまで操作ハンドルを管理するための契約。</summary>
    internal interface ILocatedScene
    {
        /// <summary>実際にロードされた Unity のシーン。</summary>
        Scene Scene { get; }

        /// <summary>配信元の手順でこの実体をアンロードする。</summary>
        Task UnloadAsync();
    }

    /// <summary>Unity の共有イベントを、要求元のランタイムと物理シーンの世代に対応付ける。取得と解放の判断は Core が行う。</summary>
    internal sealed class UnitySceneLoader : ISceneLoader
    {
        /// <summary>Additive ロードの完了通知をパスで要求元へ振り分ける索引。</summary>
        private static readonly Dictionary<string, UnitySceneInstance> Loading = new(StringComparer.Ordinal);

        /// <summary>アンロード通知を Unity のシーン実体から所有者へ振り分ける索引。</summary>
        private static readonly Dictionary<Scene, UnitySceneInstance> Loaded = new();

        /// <summary>再生を終了したホストを延命せずに診断や終了通知を届けるための弱参照。</summary>
        private static readonly List<WeakReference<UnitySceneHost>> Hosts = new();

        /// <summary>配信キーに対応するシーンをロードするオプションの実装。</summary>
        internal static Func<string, Task<ILocatedScene>>? LoadLocation { get; set; }

        /// <summary>現在の再生セッションのメインスレッド ID。</summary>
        private static int _mainThread;

        /// <summary>再生開始ごとに進み、以前の再生セッションの通知を区別する番号。</summary>
        private static int _session;

        /// <summary>このローダーを作成した再生セッションの番号。</summary>
        private readonly int _createdIn = _session;

        /// <summary>シーンカタログと障害通知を受け持つホスト。</summary>
        private readonly UnitySceneHost _host;

        /// <summary>このホストに属する各世代の Unity シーン。</summary>
        private readonly Dictionary<SceneInstanceId, Scene> _instances = new();

        /// <summary>前回の登録を解除してから Unity のシーン通知を購読する。</summary>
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

        /// <summary>ドメインを維持した再生でも以前の所有範囲を閉じる。終了時の物理的な破棄は Unity に任せる。</summary>
        private static void EndSession()
        {
            SceneManager.sceneLoaded -= SceneLoaded;
            SceneManager.sceneUnloaded -= SceneUnloaded;
            Application.quitting -= EndSession;
            Loading.Clear();
            Loaded.Clear();
            _mainThread = 0;

            foreach (var weak in Hosts)
                if (weak.TryGetTarget(out var host) && host.Runtime.Root.IsOpen)
                    Retire(host.Runtime);
            Hosts.Clear();
        }

        /// <summary>古い弱参照を整理して新しいホストを登録する。</summary>
        internal static void Track(UnitySceneHost host)
        {
            Hosts.RemoveAll(weak => !weak.TryGetTarget(out var target) || target.Runtime.IsRetired);
            Hosts.Add(new WeakReference<UnitySceneHost>(host));
        }

#if UNITY_EDITOR
        /// <summary>Editor が今回の診断取得だけに使うホスト一覧を収集する。</summary>
        internal static void CollectHosts(List<UnitySceneHost> hosts)
        {
            if (_mainThread == 0 || !Application.isPlaying) return;
            CheckThread();
            foreach (var weak in Hosts)
                if (weak.TryGetTarget(out var host) && !host.Runtime.IsRetired) hosts.Add(host);
        }
#endif

        /// <summary>セッション終了時に残ったランタイムの所有権を無効化する。</summary>
        private static async void Retire(SceneRuntime runtime)
        {
            try { await runtime.DisposeAsync(); }
            catch (Exception error) { Debug.LogException(error); }
        }

        /// <summary>キーに対応するカタログ上のシーンパスを返す。</summary>
        internal string AssetPath(SceneKey key) => _host.Runtime.Catalog[key].AssetId;

        /// <summary>このローダーが属する再生セッションが終了したか。</summary>
        internal bool SessionEnded => _mainThread == 0 || _createdIn != _session;

        /// <summary>シーン操作を依頼したホストを記録する。</summary>
        internal UnitySceneLoader(UnitySceneHost host) => _host = host;

        /// <summary>Unity のメインスレッドかつ再生中であることを確認する。</summary>
        internal static void CheckThread()
        {
            if (_mainThread != Thread.CurrentThread.ManagedThreadId || !Application.isPlaying)
                throw new InvalidOperationException("Use the Unity main thread in Play Mode.");
        }

        /// <summary>現在のセッションで指定した世代の実体を探す。</summary>
        internal bool TryGetScene(SceneInstanceId id, out Scene scene)
        {
            CheckThread();
            if (_createdIn == _session && _instances.TryGetValue(id, out scene) && scene.isLoaded) return true;
            scene = default;
            return false;
        }

#if UNITY_EDITOR
        /// <summary>エディター専用のパスが実際のシーンアセットと一致するか調べる。</summary>
        internal static bool IsEditorScene(string path)
        {
            if (string.IsNullOrEmpty(path) || !path.EndsWith(".unity", StringComparison.Ordinal)) return false;
            var scene = UnityEditor.AssetDatabase.LoadAssetAtPath<UnityEditor.SceneAsset>(path);
            return scene && UnityEditor.AssetDatabase.GetAssetPath(scene) == path;
        }
#endif

        /// <summary>通常のシーンと配信キーのあるシーンを振り分ける。Unity に渡した操作は待機側が中止されても完了まで追跡する。</summary>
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
                if (location == null)
                    await LoadStandardAsync(path, request.InstanceId);
                else
                    await LoadLocatedAsync(path, location, instance);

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

        /// <summary>配信元が返した実体を直接登録する。共通の sceneLoaded イベントからは対応付けない。</summary>
        private async Task LoadLocatedAsync(string path, string location, UnitySceneInstance instance)
        {
            if (SceneUtility.GetBuildIndexByScenePath(path) >= 0)
                throw new ArgumentException("A scene cannot be in both the Scene List and Addressables: " + path);

            var load = LoadLocation ?? throw new InvalidOperationException(
                "Install the compatible Addressables package before loading " + path);
            var delivery = await load(location);
            if (SessionEnded) throw new InvalidOperationException("The play session ended.");
            Bind(delivery.Scene, instance, delivery);
        }

        /// <summary>ビルド一覧のシーン、または許可されたデバッグ用シーンを加算ロードする。</summary>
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

        /// <summary>通常の加算ロード通知をパスが一致する処理に届ける。</summary>
        private static void SceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (mode != LoadSceneMode.Additive || !Loading.TryGetValue(scene.path, out var instance) ||
                instance.Located || instance.WasBound) return;
            Bind(scene, instance, null);
        }

        /// <summary>ロード済みの実体を通知用とホスト内の両方の索引に登録する。</summary>
        private static void Bind(Scene scene, UnitySceneInstance instance, ILocatedScene? delivery)
        {
            if (!scene.IsValid() || !scene.isLoaded)
                throw new InvalidOperationException("The scene disappeared before binding " + instance.Id);
            instance.Bind(scene, delivery);
            Loaded.Add(scene, instance);
            instance.Loader._instances.Add(instance.Id, scene);
        }

        /// <summary>実体の登録を外し、予定外のアンロードはランタイムへ報告する。</summary>
        private static void SceneUnloaded(Scene scene)
        {
            if (!Loaded.TryGetValue(scene, out var instance)) return;
            Forget(instance);
            if (!instance.Releasing)
                _ = instance.Loader._host.Runtime.ReportUnloadedAsync(instance.Id);
        }

        /// <summary>同じ所有者の登録だけを取り除き、再取得した別世代を保護する。</summary>
        internal static void Forget(UnitySceneInstance instance)
        {
            if (Loaded.TryGetValue(instance.Scene, out var owner) && owner == instance)
                Loaded.Remove(instance.Scene);
            instance.Loader._instances.Remove(instance.Id);
        }

        /// <summary>稼働中のシーンの異常を該当世代のランタイムに通知する。</summary>
        internal void ReportFault(SceneInstanceId id, Exception cause) =>
            _ = _host.Runtime.ReportFaultAsync(id, cause);

        /// <summary>現在も指定の実体が Unity シーンの登録を所有しているか。</summary>
        internal static bool Owns(UnitySceneInstance instance) =>
            Loaded.TryGetValue(instance.Scene, out var current) && current == instance;

        /// <summary>Unity の非同期操作を完了済みの場合も含めてタスクに変換する。</summary>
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
