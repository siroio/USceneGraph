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
    /// <summary>Unity の加算ロードとシーンランタイムを結ぶ、ゲームセッションごとの窓口。再生中にメインスレッドで生成する。</summary>
    public sealed class UnitySceneHost : IAsyncDisposable
    {
        /// <summary>このセッションのシーン取得と Unity の実体を対応付けるローダー。</summary>
        private readonly UnitySceneLoader _loader;

        /// <summary>UI、ワールド、ゲーム固有の利用者で共有するシーンランタイム。</summary>
        public SceneRuntime Runtime { get; }

        /// <summary>セッション全体の所有者。画面や地図など個別に閉じる利用者には子スコープを渡す。</summary>
        public SceneScope Root => Runtime.Root;

        /// <summary>このランタイムに登録されたナビゲーション。未開始または終了済みなら null。</summary>
        public NavigationHost? Navigation => NavigationHost.Find(Runtime);

        /// <summary>このランタイムに登録されたワールド。未開始または終了済みなら null。</summary>
        public WorldStream? World => WorldStream.Find(Runtime);

        /// <summary>マップを使って画面の履歴管理と毎フレームの更新を開始する。</summary>
        /// <param name="map">画面と経路の定義。</param>
        /// <param name="options">演出、入力、先読みなどの設定。</param>
        /// <param name="backRoot">UI Toolkit の戻る入力を受けるルート。独自の入力プロバイダーがあればそちらを使う。</param>
        /// <returns>生成して登録したホスト。</returns>
        public NavigationHost StartNavigation(NavigationMap map, NavigationOptions? options = null,
            VisualElement? backRoot = null)
        {
            UnitySceneLoader.CheckThread();
            var host = new NavigationHost(Runtime, map, options);
            _ = UpdateNavigationAsync(host, options?.BackKeyProvider == null ? backRoot : null);
            return host;
        }

        /// <summary>構築済みのプログラムから履歴管理と更新を開始する。</summary>
        /// <param name="program">マップと設定を組み合わせた実行用の定義。</param>
        /// <param name="backRoot">コントロールが消費しなかった戻る入力を受けるルート。</param>
        /// <returns>生成して登録したホスト。</returns>
        public NavigationHost StartNavigation(NavigationProgram program, VisualElement? backRoot = null) =>
            StartNavigation(program.Map, program.Options, backRoot);

        /// <summary>Profiler で一フレームのナビゲーション更新時間を計測するマーカー。</summary>
        private static readonly global::Unity.Profiling.ProfilerMarker NavigationUpdate = new("USceneGraph.Navigation.Update");

        /// <summary>ホストが有効な間だけ非スケール時間で更新し、終了時に戻る入力の登録を解除する。</summary>
        private async Awaitable UpdateNavigationAsync(NavigationHost host, VisualElement? backRoot)
        {
            void Cancel(NavigationCancelEvent evt)
            {
                if (host.Lifetime.IsCancellationRequested || Navigation != host) return;
                var task = host.BackAsync();
                if (task.IsCompletedSuccessfully && task.Result.Status == NavigationStatus.Unhandled) return;
                evt.StopImmediatePropagation();
            }

            void Unbind()
            {
                backRoot?.UnregisterCallback<NavigationCancelEvent>(Cancel);
                backRoot = null;
            }

            var exit = Application.exitCancellationToken;
            try
            {
                backRoot?.RegisterCallback<NavigationCancelEvent>(Cancel);
                using var onExit = backRoot == null ? default : exit.Register(Unbind);
                while (!exit.IsCancellationRequested && Runtime.Root.IsOpen)
                {
                    await Awaitable.NextFrameAsync();
                    if (exit.IsCancellationRequested || !Runtime.Root.IsOpen || Navigation != host) break;
                    using (NavigationUpdate.Auto()) host.Tick(Time.unscaledDeltaTime);
                }
            }
            catch (OperationCanceledException) when (exit.IsCancellationRequested) { }
            catch (Exception error) { Debug.LogException(error); }
            finally { Unbind(); }
        }

        /// <summary>同じシーンランタイム上でワールドのストリーミングを開始する。</summary>
        /// <param name="index">区画の空間索引。</param>
        /// <param name="options">稼働距離や予算の設定。</param>
        /// <returns>位置の更新と移動要求を受け付けるワールド。</returns>
        public WorldStream StartWorld(WorldIndex index, WorldOptions? options = null)
        {
            UnitySceneLoader.CheckThread();
            return new WorldStream(Runtime, index, options);
        }

        /// <summary>Unity のメインスレッドの同期コンテキストでシーンランタイムを生成する。</summary>
        /// <param name="catalog">ゲームセッションで使うカタログ。</param>
        /// <param name="options">ロード数や監視時間などの設定。</param>
        /// <remarks>Editor では Enter Play Mode Settings の Reload Scene を有効にする。依存先の読み取りは Editor で自動記録される。</remarks>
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

        /// <summary>メインスレッドで、指定した世代に対応する Unity の実体を調べる。</summary>
        /// <param name="id">取得ハンドルなどから得たシーンの実体 ID。</param>
        /// <param name="scene">見つかったシーン。</param>
        /// <returns>同じ再生セッションでその世代がロード済みなら true。保持数は増えない。</returns>
        public bool TryGetScene(SceneInstanceId id, out Scene scene) => _loader.TryGetScene(id, out scene);

        /// <summary>ナビゲーションとワールドの停止を待ってから共有ランタイムを終了する。</summary>
        /// <returns>このホストが管理する実行環境の終了を待つタスク。</returns>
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
