using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph.Navigation
{
    /// <summary>同じ画面定義の利用者で共有する準備データ。ビューの実体や利用者ごとの選択状態は含めない。</summary>
    public abstract class ScreenResource : IAsyncDisposable
    {
        /// <summary>最初の利用者のためにデータを非同期で準備する。</summary>
        /// <param name="lifetime">準備データの利用が終了したことを知らせるトークン。</param>
        /// <returns>共有するデータの準備完了をすべての利用者に伝えるタスク。</returns>
        public abstract Task LoadAsync(CancellationToken lifetime);

        /// <summary>最後の利用者が離れたときにデータを解放する。</summary>
        /// <returns>読み込み済みのデータの後処理を待つタスク。</returns>
        public abstract ValueTask DisposeAsync();
    }

    /// <summary>画面データの生成方法と予算の計算に使う推定容量。</summary>
    public sealed class ScreenPreparation
    {
        /// <summary>一つの共有データが占める推定容量。単位は MiB。</summary>
        public int EstimatedMiB { get; }

        /// <summary>新しい準備データを生成する関数。</summary>
        public Func<ScreenResource> Create { get; }

        /// <summary>共有データの生成方法と正の推定容量を指定する。</summary>
        /// <param name="estimatedMiB">推定容量。単位は MiB。</param>
        /// <param name="create">準備データの生成関数。</param>
        public ScreenPreparation(int estimatedMiB, Func<ScreenResource> create)
        {
            if (estimatedMiB <= 0) throw new ArgumentOutOfRangeException(nameof(estimatedMiB));
            EstimatedMiB = estimatedMiB;
            Create = create ?? throw new ArgumentNullException(nameof(create));
        }
    }

    /// <summary>画面ごとに共有されるデータの準備状態。</summary>
    public enum ScreenResourceState
    {
        /// <summary>データを準備している。</summary>
        Loading,

        /// <summary>準備済みで最初の表示を待っている。</summary>
        Ready,

        /// <summary>表示に一度以上使用された。</summary>
        Consumed,

        /// <summary>データの準備に失敗した。</summary>
        Failed
    }

    /// <summary>画面の準備データについて、容量と保持条件を調べるための情報。</summary>
    public readonly struct ScreenResourceInfo
    {
        /// <summary>このデータを共有する画面 ID。</summary>
        public string Screen { get; }

        /// <summary>準備と利用の進行状態。</summary>
        public ScreenResourceState State { get; }

        /// <summary>明示的に保持しているハンドルの数。</summary>
        public int Pins { get; }

        /// <summary>現在の画面からの遷移数。到達距離が未確定の場合は -1。</summary>
        public int Distance { get; }

        /// <summary>自動先読みの対象になっているか。</summary>
        public bool Automatic { get; }

        /// <summary>準備データの推定容量。単位は MiB。</summary>
        public int EstimatedMiB { get; }

        /// <summary>準備の開始から計測した経過時間。</summary>
        public TimeSpan Duration { get; }

        /// <summary>失敗時の例外の種類。</summary>
        public string? Error { get; }

        /// <summary>一つの準備データについて保持理由と進捗を診断用に写す。</summary>
        internal ScreenResourceInfo(ScreenDefinition screen, ScreenResourceState state, int pins, int distance,
            bool automatic, TimeSpan duration, string? error = null)
        {
            Screen = screen.Id;
            State = state;
            Pins = pins;
            Distance = distance;
            Automatic = automatic;
            EstimatedMiB = screen.Preparation?.EstimatedMiB ?? 0;
            Duration = duration;
            Error = error;
        }
    }

    /// <summary>明示的な先読みで対象シーンと画面データを保持する。自動先読みの設定を変更しても保持は続く。</summary>
    public sealed class NavigationPin : IAsyncDisposable
    {
        /// <summary>自身のスコープと準備データの保持をホストに返す処理。</summary>
        private readonly Func<NavigationPin, Task> _release;

        /// <summary>どの呼び出し元も同じ解放処理の完了を待つための通知先。</summary>
        private readonly TaskCompletionSource<bool> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>複数の終了要求から、解放を実行する一件だけを選ぶフラグ。</summary>
        private int _closing;

        /// <summary>明示的な先読みをほかの保持から独立して解除するスコープ。</summary>
        internal readonly SceneScope Scope;

        /// <summary>このハンドルで保持した画面とセッションのシーン参照。</summary>
        internal readonly List<SceneLease> Leases = new();

        /// <summary>一つでもシーンが失効したら保持を解除するための登録。</summary>
        private readonly List<CancellationTokenRegistration> _listeners = new();

        /// <summary>保持したシーンの寿命にハンドルの解放を連動させる。</summary>
        internal void Observe(SceneLease lease)
        {
            var registration = lease.Lifetime.Register(() => { _ = ReleaseLostAsync(); });
            lock (_listeners)
            {
                if (_closing == 0) _listeners.Add(registration);
                else registration.Dispose();
            }
        }

        /// <summary>所有者の終了処理から呼ばれる失効通知を抜けてから、ハンドルを解放する。</summary>
        private async Task ReleaseLostAsync()
        {
            await Task.Yield();
            await DisposeAsync();
        }

        /// <summary>取得したスコープをホストに返す処理と結び付ける。</summary>
        internal NavigationPin(SceneScope scope, Func<NavigationPin, Task> release)
        {
            Scope = scope;
            _release = release;
        }

        /// <summary>保持中で、対象シーンの取得がすべて有効か。</summary>
        public bool IsValid
        {
            get
            {
                if (Volatile.Read(ref _closing) != 0 || !Scope.IsOpen) return false;
                foreach (var lease in Leases) if (!lease.IsValid) return false;
                return true;
            }
        }

        /// <summary>このハンドルの保持分を返す。繰り返し呼び出しても同じ終了処理を待つ。</summary>
        /// <returns>このハンドルのシーンとデータの保持を手放す処理を待つタスク。</returns>
        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _closing, 1) == 0) _ = CloseAsync();
            return new ValueTask(_done.Task);
        }

        /// <summary>失効通知を解除して保持を手放し、結果を全待機元に返す。</summary>
        private async Task CloseAsync()
        {
            lock (_listeners)
                foreach (var registration in _listeners) registration.Dispose();
            try
            {
                await _release(this);
                _done.TrySetResult(true);
            }
            catch (Exception error) { _done.TrySetException(error); }
        }
    }
}
