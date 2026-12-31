using System;
using System.Threading.Tasks;
using UnityEngine;
using USceneGraph;
using USceneGraph.Streaming;
using USceneGraph.Unity;

namespace SharedHarbor
{
    /// <summary>1 回のプレイで使うシーンの所有者とワールドをまとめる。</summary>
    /// <remarks>開始後の操作は一つずつ待機し、プレイ終了時に DisposeAsync でホストごと閉じる。</remarks>
    public sealed class HarborSession : IAsyncDisposable
    {
        /// <summary>画面とワールドが共有するホスト。物理シーンのロードはこのホストに集約される。</summary>
        public UnitySceneHost Host { get; }

        /// <summary>起動時に検証したシーン、依存関係、サービスの定義。</summary>
        public SceneCatalog Catalog { get; }

        /// <summary>帰還地点の保持と出撃確認ダイアログの寿命を決めるスコープ。</summary>
        public SceneScope Quest { get; }

        /// <summary>移動が確定した現在地が東港なら true。転送先の準備中は前の値を保つ。</summary>
        public bool InEast { get; private set; } = true;

        /// <summary>地図が西港を Run で取得しているかどうか。現在地や出撃による取得は含まない。</summary>
        public bool ShowingWest => _mapLease?.IsValid == true;

        /// <summary>クエストが帰還用に東港を Hold で取得しているかどうか。</summary>
        public bool KeepingEast => _returnLease?.IsValid == true;

        /// <summary>東港の観測点。カメラの地名表示にも同じ X 座標を使う。</summary>
        internal static readonly WorldPoint East = new(6, 0);

        /// <summary>西港の観測点。出撃画面の表示とは独立して移動できる。</summary>
        internal static readonly WorldPoint West = new(-6, 0);

        /// <summary>地図だけを閉じたときに返却できるよう、現在地と分けた所有者。</summary>
        private readonly SceneScope _map;

        /// <summary>音声シーンのロードを伴わずに参照できる鐘の公開先。</summary>
        private readonly SceneRef<IHarborBell> _bell;

        /// <summary>セッション全体で共有する音声。終了時にルートと一緒に返却する。</summary>
        private SceneLease _audio;

        /// <summary>地図が西港の表示に使う取得。閉じている間は null。</summary>
        private SceneLease _mapLease;

        /// <summary>帰還のために東港をメモリに残す取得。表示は要求しない。</summary>
        private SceneLease _returnLease;

        /// <summary>カタログを検証し、未起動のワールドと所有スコープを用意する。</summary>
        /// <param name="asset">Harbor.asset。World と Bell の参照先を含むシーン定義。</param>
        public HarborSession(SceneCatalogAsset asset)
        {
            Catalog = asset.Build();
            _bell = Catalog.Service("Bell").Reference<IHarborBell>();
            Host = new UnitySceneHost(Catalog);
            Host.StartWorld(asset.world.Build(), asset.world.Options());
            Quest = Host.Root.CreateChild("Quest");
            _map = Host.Root.CreateChild("Map");
        }

        /// <summary>共通音を取得し、東港が起動した後に地図と帰還地点を有効にする。</summary>
        /// <returns>東港と共有シーンを含む初期状態の準備を待つタスク。</returns>
        /// <remarks>一つのセッションにつき一度呼び出す。音声はルートが保持するため Lobby 終了後も利用できる。</remarks>
        /// <exception cref="InvalidOperationException">開始地点の東港が使用可能にならなかった場合。</exception>
        public async Task StartAsync()
        {
            _audio = await Host.Root.RunAsync("Audio", "港の共通音");
            await Host.World.UpdateAsync(East, Time.unscaledTimeAsDouble);
            if (!Host.World.IsAreaReady(East))
                throw new InvalidOperationException("東港の準備に失敗しました。");

            await SetMapAsync(true);
            await SetReturnPointAsync(true);
        }

        /// <summary>地図による西港の Run 取得だけを切り替える。</summary>
        /// <param name="open">true で取得、false で返却。同じ状態なら何もしない。</param>
        /// <returns>地図の取得または返却を待つタスク。現在地の保持は変えない。</returns>
        public async Task SetMapAsync(bool open)
        {
            if (ShowingWest == open) return;

            if (!open)
            {
                await _mapLease.DisposeAsync();
                _mapLease = null;
                return;
            }

            _mapLease = await Host.World.PinAsync(_map, "West", SceneMode.Run, "地図で西港を表示");
        }

        /// <summary>クエストが東港を帰還地点として保持するかを変更する。</summary>
        /// <param name="keep">true で Hold を追加し、false でその取得だけを返却する。</param>
        /// <returns>クエストによる保持の切り替えを待つタスク。</returns>
        public async Task SetReturnPointAsync(bool keep)
        {
            if (KeepingEast == keep) return;

            if (!keep)
            {
                await _returnLease.DisposeAsync();
                _returnLease = null;
                return;
            }

            _returnLease = await Host.World.PinAsync(Quest, "East", SceneMode.Hold, "クエストの帰還地点");
        }

        /// <summary>反対側の港を起動してから現在地を変更する。</summary>
        /// <returns>移動先の取得と移動元の返却を待つタスク。</returns>
        /// <exception cref="InvalidOperationException">転送が成立しなかった場合。メッセージに転送結果を含む。</exception>
        public async Task MoveAsync()
        {
            var destination = InEast ? West : East;
            var result = await Host.World.TransferAsync(0, destination, 0, point =>
            {
                InEast = point.X > 0;
                return true;
            });
            if (!result.Arrived)
                throw new InvalidOperationException($"移動できませんでした ({result.Status})");
        }

        /// <summary>使用直前に共有サービスの有効性を確認し、追加の取得なしで鐘を鳴らす。</summary>
        /// <returns>サービスを呼び出せた場合は true。音声シーンが利用できなければ false。</returns>
        public bool Ring()
        {
            if (_audio?.IsValid != true || !Host.Root.TryResolve(_bell, out var handle) || !handle.TryGet(out var bell))
                return false;

            bell.Ring();
            return true;
        }

        /// <summary>画面とワールドを止め、子スコープとルート所有の音声をまとめて返却する。</summary>
        /// <returns>サンプルで取得したシーンの返却を待つタスク。</returns>
        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }
}
