using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph.Navigation
{
    public sealed partial class NavigationHost
    {
        /// <summary>準備データを保持している理由。同じデータを異なる理由で同時に保持できる。</summary>
        private enum Interest
        {
            /// <summary>自動先読みの計画に含まれている。</summary>
            Auto,

            /// <summary>呼び出し元が明示的な先読みハンドルを保持している。</summary>
            Pin,

            /// <summary>準備中または表示中の画面が使用している。</summary>
            View
        }

        /// <summary>同じ画面に対する複数の準備要求が共有するデータ、完了通知、保持数。</summary>
        private sealed class Prepared
        {
            /// <summary>準備処理と推定サイズを提供する画面定義。</summary>
            internal readonly ScreenDefinition Screen;

            /// <summary>最後の保持がなくなるか、ホストが終了すると取り消される寿命。</summary>
            internal readonly CancellationTokenSource Lifetime;

            /// <summary>読み込みの完了または失敗をすべての待機元へ通知する。</summary>
            internal readonly TaskCompletionSource<bool> Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

            /// <summary>準備開始からの経過時間を計測する時計。</summary>
            internal readonly Stopwatch Watch = Stopwatch.StartNew();

            /// <summary>読み込みを開始した共有データ。シーンだけを先読みする場合は空。</summary>
            internal ScreenResource? Data;

            /// <summary>現在の自動先読み計画がこのデータを保持しているか。</summary>
            internal bool Auto;

            /// <summary>準備結果が実際の画面表示に使われたか。</summary>
            internal bool Consumed;

            /// <summary>最後の保持がなくなり、解放を開始したか。</summary>
            internal bool Retiring;

            /// <summary>有効な明示的先読みハンドルの数。</summary>
            internal int Pins;

            /// <summary>表示用にデータを確保した画面の数。</summary>
            internal int Users;

            /// <summary>現在の画面からの経路長。未計算のときは負の値。</summary>
            internal int Distance = -1;

            /// <summary>ホストの寿命に連動する準備処理を一件作る。</summary>
            internal Prepared(ScreenDefinition screen, CancellationToken lifetime)
            {
                Screen = screen;
                Lifetime = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            }

            /// <summary>準備状態と保持数、経過時間、失敗理由を診断用に写す。</summary>
            internal ScreenResourceInfo Info(Exception? error = null) => new(Screen,
                error != null ? ScreenResourceState.Failed : !Ready.Task.IsCompleted ? ScreenResourceState.Loading :
                Consumed ? ScreenResourceState.Consumed : ScreenResourceState.Ready,
                Pins, Distance, Auto, Watch.Elapsed, error?.GetType().Name);
        }

        /// <summary>準備処理同士の待機関係。並行して始まった二つの処理による相互待ちも検出する。</summary>
        private readonly OperationWaitGraph _preparationWaits = new();

        /// <summary>ほかの画面の先読みを呼び出している準備処理を非同期実行の流れごとに記録する。</summary>
        private readonly AsyncLocal<Prepared?> _preparing = new();

        /// <summary>データの破棄処理から自身の完了を待つ再入を識別する。</summary>
        private readonly AsyncLocal<Prepared?> _disposing = new();

        /// <summary>現在の呼び出しが未完了の準備処理に属しているか。</summary>
        private bool Preparing => _preparing.Value?.Ready.Task.IsCompleted == false;

        /// <summary>画面ごとに一件だけ共有する準備中または準備済みのデータ。</summary>
        private readonly Dictionary<ScreenDefinition, Prepared> _resources = new();

        /// <summary>再試行まで診断に残す、画面ごとの直近の準備・破棄エラー。</summary>
        private readonly Dictionary<ScreenDefinition, ScreenResourceInfo> _resourceErrors = new();

        /// <summary>ホストの停止時にまとめて閉じる明示的な先読みハンドル。</summary>
        private readonly HashSet<NavigationPin> _pins = new();

        /// <summary>保持がなくなった後も読み込みまたは破棄の完了を待っているデータ。</summary>
        private readonly HashSet<Prepared> _draining = new();

        /// <summary>回収待ちのデータがなくなったことを待機元に伝える。</summary>
        private TaskCompletionSource<bool>? _drained;

        /// <summary>使用済みの先読みを現在地から何段先まで残すかを示す距離。</summary>
        private readonly int _adjacentDepth;

        /// <summary>データの読み込みを新たに開始した回数。</summary>
        private int _resourceStarts;

        /// <summary>先読みしたデータが実際の表示に初めて使われた回数。</summary>
        private int _resourceHits;

        /// <summary>現在の保持情報と失敗した準備の記録を一覧にまとめる。</summary>
        private ScreenResourceInfo[] ResourceSnapshot() =>
            _resources.Values.Select(item => item.Info()).Concat(_resourceErrors.Values)
                .OrderBy(item => item.Screen, StringComparer.Ordinal).ToArray();

        /// <summary>回収待ちも含むデータの常駐量を見積もり、必要なら新しい画面の増分を加える。</summary>
        private long DataSize(ScreenDefinition? extra = null)
        {
            lock (_gate)
            {
                long size = 0;
                foreach (var item in _resources.Values) size += item.Screen.Preparation?.EstimatedMiB ?? 0;
                foreach (var item in _draining) size += item.Screen.Preparation?.EstimatedMiB ?? 0;
                if (extra != null && !_resources.ContainsKey(extra)) size += extra.Preparation?.EstimatedMiB ?? 0;
                return size;
            }
        }

        /// <summary>読み込み済みシーンと準備データを合わせた推定常駐量を MiB で返す。</summary>
        private long ResidentSize()
        {
            long scenes = _runtime.ResidentMiB();
            return scenes == long.MaxValue ? scenes : scenes + DataSize();
        }

        /// <summary>保持理由を追加し、最初の利用者だけが準備を開始する。</summary>
        private Prepared? Retain(ScreenDefinition screen, Interest why)
        {
            if (screen.Preparation == null && why != Interest.Pin) return null;
            Prepared item;
            bool create;
            lock (_gate)
            {
                if (_stopping) throw new OperationCanceledException();
                _idleSnapshot = null;
                create = !_resources.TryGetValue(screen, out item!);
                if (create)
                {
                    item = new Prepared(screen, _scope.Lifetime);
                    _resources.Add(screen, item);
                    _resourceErrors.Remove(screen);
                    if (screen.Preparation != null) _resourceStarts++;
                }
                if (why == Interest.Pin) item.Pins++;
                if (why == Interest.Auto) item.Auto = true;
                if (why == Interest.View) item.Users++;
            }
            if (create) _ = PrepareResourceAsync(item);
            return item;
        }

        /// <summary>データを生成して読み込み、結果を共有する。失敗した項目は再試行できるよう索引から外す。</summary>
        private async Task PrepareResourceAsync(Prepared item)
        {
            var caller = _preparing.Value;
            _preparing.Value = item;
            try
            {
                if (item.Screen.Preparation != null)
                {
                    using var priority = item.Auto || item.Pins > 0 ? _beginLoading?.Invoke(NavigationLoad.Speculative) : null;
                    item.Data = item.Screen.Preparation.Create() ?? throw new InvalidOperationException("Null screen resource.");
                    await item.Data.LoadAsync(item.Lifetime.Token);
                }
                item.Watch.Stop();
                item.Ready.TrySetResult(true);
            }
            catch (Exception error)
            {
                item.Watch.Stop();
                lock (_gate)
                {
                    if (!item.Retiring)
                    {
                        _resourceErrors[item.Screen] = item.Info(error);
                        _resources.Remove(item.Screen);
                    }
                }
                item.Ready.TrySetException(error);
                _ = item.Ready.Task.Exception;
                await RelinquishAsync(item, Interest.Auto);
            }
            finally { _preparing.Value = caller; }
        }

        /// <summary>呼び出し元の期限や取り消しを、ほかの利用者が待っている共有読み込みから分離する。</summary>
        private async Task AwaitReadyAsync(Prepared item, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var ready = item.Ready.Task;
            if (!ready.IsCompleted)
            {
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, item.Lifetime.Token);
                var timer = Task.Delay(_timeout, stop.Token);
                await Task.WhenAny(ready, timer);
                token.ThrowIfCancellationRequested();
                if (!ready.IsCompleted)
                {
                    stop.Token.ThrowIfCancellationRequested();
                    throw new TimeoutException("Preparation timed out: " + item.Screen.Id);
                }
                Cancel(stop);
            }
            await ready;
        }

        /// <summary>指定した理由の保持を一つ手放し、ほかに保持がなければ回収に移す。</summary>
        private async Task RelinquishAsync(Prepared item, Interest why)
        {
            lock (_gate)
            {
                _idleSnapshot = null;
                if (why == Interest.Auto) item.Auto = false;
                if (why == Interest.View) item.Users--;
                if (why == Interest.Pin) item.Pins--;
                if (item.Auto || item.Users > 0 || item.Pins > 0 || item.Retiring) return;
                item.Retiring = true;
                if (_resources.TryGetValue(item.Screen, out var current) && current == item) _resources.Remove(item.Screen);
                _draining.Add(item);
                _drained ??= new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            Cancel(item.Lifetime);
            var cleanup = DisposeResourceAsync(item);
            if (item.Ready.Task.IsCompleted && await WithinDeadline(cleanup)) await cleanup;
        }

        /// <summary>取り消し後も動作するローダーが戻るまで待ってからデータを破棄する。</summary>
        /// <remarks>準備の失敗は利用者と診断に通知済みのため、破棄中の例外だけを新しい障害として扱う。</remarks>
        private async Task DisposeResourceAsync(Prepared item)
        {
            var caller = _disposing.Value;
            _disposing.Value = item;
            try
            {
                try { await item.Ready.Task; }
                catch (Exception) { }
                if (item.Data != null) await item.Data.DisposeAsync();
            }
            catch (Exception error)
            {
                lock (_gate)
                    if (!_resources.ContainsKey(item.Screen)) _resourceErrors[item.Screen] = item.Info(error);
            }
            finally
            {
                _disposing.Value = caller;
                item.Lifetime.Dispose();
                lock (_gate)
                {
                    _draining.Remove(item);
                    if (_draining.Count == 0)
                    {
                        _drained?.TrySetResult(true);
                        _drained = null;
                    }
                }
            }
        }

        /// <inheritdoc/>
        public async Task<NavigationPin> PreloadAsync(ScreenDefinition screen, CancellationToken token = default)
        {
            _runtime.EnsureOutsideHook();
            if (!Map.Contains(screen)) throw new ArgumentException("Unknown screen.", nameof(screen));
            token.ThrowIfCancellationRequested();
            if (_budget != long.MaxValue && !Fits(screen))
                throw new InvalidOperationException("The explicit preload exceeds MaxResidentMiB.");
            using var dependency = Preparing
                ? _preparationWaits.Enter("Prepare/" + _preparing.Value!.Screen.Id, "Prepare/" + screen.Id) : null;
            var item = Retain(screen, Interest.Pin)!;
            NavigationPin? pin = null;
            try
            {
                lock (_gate)
                {
                    if (_stopping) throw new ObjectDisposedException(nameof(NavigationHost));
                    pin = new NavigationPin(_scope.CreateChild("Pinned-" + screen.Id), p => ClosePinAsync(p, item));
                    _pins.Add(pin);
                }
                using var priority = _beginLoading?.Invoke(NavigationLoad.Speculative);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, pin.Scope.Lifetime);
                foreach (var key in screen.Required)
                    pin.Leases.Add(await pin.Scope.AcquireAsync(key, SceneMode.Hold, "Pinned UI " + screen.Id, linked.Token));
                await AwaitReadyAsync(item, linked.Token);
                foreach (var lease in pin.Leases) pin.Observe(lease);
                if (!pin.IsValid) throw new OperationCanceledException();
                return pin;
            }
            catch
            {
                if (pin == null) await RelinquishAsync(item, Interest.Pin);
                else await pin.DisposeAsync();
                throw;
            }
        }

        /// <summary>シーンを保持するスコープの終了に続いて、準備データの保持も手放す。</summary>
        private async Task ClosePinAsync(NavigationPin pin, Prepared item)
        {
            lock (_gate) _pins.Remove(pin);
            try { await pin.Scope.DisposeAsync(); }
            finally { await RelinquishAsync(item, Interest.Pin); }
        }

        /// <summary>停止時に残っている明示的な先読みをすべて解除する。</summary>
        private async Task ClosePinsAsync()
        {
            NavigationPin[] pins;
            lock (_gate) pins = _pins.ToArray();
            foreach (var pin in pins) await pin.DisposeAsync();
        }

        /// <summary>計画の更新中にも列挙できるよう、現在の準備項目を配列に写す。</summary>
        private Prepared[] PreparedItems()
        {
            lock (_gate) return _resources.Values.ToArray();
        }

        /// <summary>表示が確定したデータを使用済みにし、先読みの命中を重複なく数える。</summary>
        private void MarkConsumed(Slot slot)
        {
            var item = slot.Resource;
            if (item == null) return;
            if (!item.Consumed && (item.Auto || item.Pins > 0)) _resourceHits++;
            item.Consumed = true;
        }
    }
}
