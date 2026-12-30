using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using USceneGraph.Streaming;

namespace USceneGraph.Unity
{
    /// <summary>常駐シーンに置き、複数の Transform を観測位置としてワールドに反映する。無効化時は観測による要求を取り下げる。</summary>
    [DisallowMultipleComponent]
    public sealed class WorldObservers : MonoBehaviour
    {
        /// <summary>接続時に空間索引の生成に使うマップ。</summary>
        [SerializeField] private WorldMapAsset? map;

        /// <summary>位置を読み取る Transform を添字順に保持する。</summary>
        [SerializeField] private Transform[] observers = Array.Empty<Transform>();

        /// <summary>各フレームの位置を集めるため再利用する一覧。</summary>
        private readonly List<WorldPoint> _points = new();

        /// <summary>接続中のワールド。接続前と切断後は null。</summary>
        public WorldStream? Stream { get; private set; }

        /// <summary>マップを使ってワールドを開始し、このコンポーネントの位置更新に接続する。</summary>
        /// <param name="host">使用するシーンホスト。</param>
        /// <param name="ready">区画の起動後にゲーム側の準備完了を調べる関数。</param>
        /// <returns>接続したワールド。</returns>
        public WorldStream Bind(UnitySceneHost host, Func<WorldArea, SceneLease, bool>? ready = null)
        {
            if (!map) throw new InvalidOperationException("Assign a world map.");
            if (Stream != null) throw new InvalidOperationException("Unbind the previous world first.");
            var options = map!.Options();
            options.Ready = ready;
            return Stream = host.StartWorld(map.Build(), options);
        }

        /// <summary>接続前に使用するマップと観測対象を設定する。</summary>
        /// <param name="world">区画を定義したマップ。</param>
        /// <param name="points">添字で識別する観測対象。配列を複製して保持する。</param>
        public void Configure(WorldMapAsset world, params Transform[] points)
        {
            if (Stream != null) throw new InvalidOperationException("Unbind the previous world first.");
            map = world;
            observers = (Transform[])points.Clone();
        }

        /// <summary>全観測対象の XZ 座標と非スケール時刻をワールドに反映する。</summary>
        /// <returns>観測結果の反映を待つタスク。</returns>
        public Task SampleAsync()
        {
            if (Stream == null) throw new InvalidOperationException("Bind a scene host first.");
            _points.Clear();
            foreach (var observer in observers)
            {
                if (observer) _points.Add(WorldMapAsset.Point(observer.position));
                else throw new InvalidOperationException("Missing observer. Rebind the observer list before streaming.");
            }
            return Stream.UpdateAsync(_points, Time.unscaledTimeAsDouble);
        }

        /// <summary>移動先の区画を準備し、検証に成功して接続が有効なら Transform の位置を変更する。</summary>
        /// <param name="index">移動する観測対象の添字。</param>
        /// <param name="destination">高さを含む移動先の座標。</param>
        /// <param name="safetyRadius">移動前に起動する区画の範囲。</param>
        /// <param name="check">移動確定前の追加検証。</param>
        /// <param name="token">移動のキャンセル要求。</param>
        /// <returns>移動結果と、移動できなかった場合の理由。</returns>
        public async Task<TransferResult> TransferAsync(int index, Vector3 destination, float safetyRadius,
            Func<Vector3, CancellationToken, Task<bool>>? check = null, CancellationToken token = default)
        {
            if (Stream == null) throw new InvalidOperationException("Bind a scene host first.");
            var observer = observers[index];
            var stream = Stream;
            return await stream.TransferAsync(index, WorldMapAsset.Point(destination), safetyRadius,
                _ =>
                {
                    if (!observer || !this || !isActiveAndEnabled || Stream != stream) return false;
                    observer.position = destination;
                    return true;
                }, check == null ? null : (_, ct) => check(destination, ct), token);
        }

        /// <summary>現在の接続を外し、ワールドの停止と解放を待つ。</summary>
        /// <returns>監視対象のワールドの終了を待つタスク。</returns>
        public async Task UnbindAsync()
        {
            var stream = Stream;
            Stream = null;
            if (stream != null) await stream.DisposeAsync();
        }

        /// <summary>フレーム内の移動を反映した位置をサンプリングする。</summary>
        private void LateUpdate()
        {
            if (Stream == null) return;
            try { _ = SampleAsync(); }
            catch (ObjectDisposedException) { Stream = null; }
            catch (Exception error)
            {
                Debug.LogException(error, this);
                enabled = false;
            }
        }

        /// <summary>他の利用者の所有権を維持したまま観測者の要求を取り下げる。</summary>
        private void OnDisable()
        {
            try { _ = Stream?.UpdateAsync(Array.Empty<WorldPoint>(), Time.unscaledTimeAsDouble); }
            catch (ObjectDisposedException) { Stream = null; }
        }

        /// <summary>コンポーネントの破棄に合わせてワールドを終了する。</summary>
        private void OnDestroy() => _ = UnbindAsync();
    }
}
