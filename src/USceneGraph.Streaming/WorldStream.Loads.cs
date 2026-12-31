using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph.Streaming
{
    public sealed partial class WorldStream
    {
        /// <summary>計画の反映担当だけが参照する取得順のコピー。反映中も観測側は次の計画を作れる。</summary>
        private readonly List<Need> _desired = new();

        /// <summary>保持一覧の列挙を終えてから取り除き、ロック外で返す区画。</summary>
        private readonly List<Claim> _retiring = new();

        /// <summary>計画の反映担当が同時に待つ一組の取得または返却。</summary>
        private readonly List<Task> _batch = new();

        /// <summary>予算検査中に必須依存を展開するスタック。計画のロック下でのみ使用する。</summary>
        private readonly Stack<SceneKey> _budgetRoots = new();

        /// <summary>同じ必須依存を二重に数えないための予算検査用の集合。</summary>
        private readonly HashSet<SceneKey> _budgetKeys = new();

        /// <summary>足元と稼働対象を優先し、反映中に更新された場合は最新の計画を取り直す。</summary>
        private async Task PumpAsync()
        {
            while (true)
            {
                lock (_gate)
                {
                    _dirty = false;
                    _desired.Clear();
                    foreach (var need in _wanted.Values) _desired.Add(need);
                }
                try
                {
                    _desired.Sort();
                    await ReconcileAsync();
                }
                catch (Exception error)
                {
                    lock (_gate)
                    {
                        _lastError = error.Message;
                        _nextReview = Math.Min(_nextReview, _time + _options.RetrySeconds);
                    }
                }
                finally
                {
                    _retiring.Clear();
                    _batch.Clear();
                }
                lock (_gate)
                {
                    if (_dirty) continue;
                    _idle!.TrySetResult(true);
                    _idle = null;
                    return;
                }
            }
        }

        /// <summary>追加の区画、移動先、または現在必須の区画を、ロード中と常駐中のシーンに加えて予算を調べる。</summary>
        private bool Fits(SceneKey? candidate = null, WorldArea[]? destination = null)
        {
            if (_options.MaxResidentMiB == long.MaxValue) return true;
            _budgetKeys.Clear();
            _budgetRoots.Clear();
            if (candidate.HasValue)
                _budgetRoots.Push(candidate.Value);
            else if (destination != null)
            {
                foreach (var area in destination) _budgetRoots.Push(area.Key);
            }
            else
            {
                foreach (var need in _desired)
                    if (need.Required) _budgetRoots.Push(need.Key);
            }
            foreach (var key in _loading.Keys) _budgetRoots.Push(key);
            _runtime.Catalog.ExpandRequired(_budgetKeys, _budgetRoots);
            return _runtime.WithinResidentBudget(_options.MaxResidentMiB, _budgetKeys);
        }

        /// <summary>予算が不足する場合は、退出猶予中や先読みの区画を優先して返却対象にする。</summary>
        private void CollectReturns()
        {
            bool pressure = !Fits();
            foreach (var item in _claims)
            {
                if (_wanted.TryGetValue(item.Key, out var need) && item.Value.Lease.IsValid)
                {
                    if (!pressure || need.Required) continue;
                    if (need.Until.HasValue)
                    {
                        _wanted.Remove(item.Key);
                        _errors.Remove(item.Key);
                    }
                }
                _retiring.Add(item.Value);
            }
            foreach (var claim in _retiring) _claims.Remove(claim.Lease.InstanceId.Key);
        }

        /// <summary>空の組や一件だけの処理に追加の待機用タスクを作らない。</summary>
        private Task WaitForBatch()
        {
            var completion = _batch.Count switch
            {
                0 => Task.CompletedTask,
                1 => _batch[0],
                _ => Task.WhenAll(_batch)
            };
            _batch.Clear();
            return completion;
        }

        /// <summary>不要な取得を返し、同時要求数と容量の上限内で不足分を取得する。</summary>
        private async Task ReconcileAsync()
        {
            lock (_gate)
            {
                if (_dirty) return;
                CollectReturns();
            }
            foreach (var claim in _retiring) _batch.Add(ReleaseAsync(claim.Scope));
            _retiring.Clear();
            await WaitForBatch();

            foreach (var need in _desired)
            {
                CancellationTokenSource abort;
                lock (_gate)
                {
                    if (_dirty || _disposed) break;
                    if (!_wanted.ContainsKey(need.Key) || _errors.ContainsKey(need.Key)) continue;
                    if (_claims.TryGetValue(need.Key, out var claim) && claim.Lease.IsValid && claim.Lease.Mode == need.Mode)
                        continue;
                    if (!Fits(need.Key))
                    {
                        Block(need.Key, AreaState.BudgetExceeded, "Resident scene budget or size estimate");
                        continue;
                    }
                    abort = new CancellationTokenSource();
                    _loading.Add(need.Key, (need.Mode, abort));
                }
                _batch.Add(LoadAsync(need, abort));
                if (_batch.Count == _options.ConcurrentRequests) await WaitForBatch();
            }
            await WaitForBatch();
        }

        /// <summary>失敗した区画の再試行時刻を設定する。</summary>
        private void Block(SceneKey key, AreaState state, string reason)
        {
            var retry = _time + _options.RetrySeconds;
            _errors[key] = (state, reason, retry);
            _nextReview = Math.Min(_nextReview, retry);
        }

        /// <summary>代わりの取得を確保してから元の取得を返す。完了時に最新の計画と一致しない取得は引き継がない。</summary>
        private async Task LoadAsync(Need need, CancellationTokenSource abort)
        {
            SceneScope? candidate = null;
            SceneScope? previous = null;
            try
            {
                candidate = _scope.CreateChild(need.Key.Value.Replace('/', '_'));
                var lease = need.Mode == SceneMode.Run
                    ? await candidate.RunAsync(need.Key, "World observer", abort.Token)
                    : await candidate.HoldAsync(need.Key, "World preload", abort.Token);
                var claim = new Claim(candidate, lease);
                if (!abort.IsCancellationRequested) Ready(need.Area, claim);
                lock (_gate)
                {
                    if (_disposed || abort.IsCancellationRequested || !_wanted.TryGetValue(need.Key, out var current) ||
                        current.Mode != need.Mode) return;
                    if (!lease.IsValid) throw new InvalidOperationException("Area was lost during preparation.");
                    if (_claims.TryGetValue(need.Key, out var old)) previous = old.Scope;
                    _claims[need.Key] = claim;
                    _errors.Remove(need.Key);
                    candidate = null;
                }
            }
            catch (Exception error)
            {
                lock (_gate)
                    if (!_disposed && !abort.IsCancellationRequested && _wanted.TryGetValue(need.Key, out var current) &&
                        current.Mode == need.Mode)
                    {
                        _lastError = error.Message;
                        Block(need.Key, AreaState.Failed, error.Message);
                    }
            }
            finally
            {
                lock (_gate) _loading.Remove(need.Key);
                abort.Dispose();
                if (candidate != null) await ReleaseAsync(candidate);
                if (previous != null) await ReleaseAsync(previous);
            }
        }

        /// <summary>スコープを返却し、終了時の例外を診断に残す。</summary>
        private async Task ReleaseAsync(SceneScope owner)
        {
            try { await owner.DisposeAsync(); }
            catch (Exception error) { lock (_gate) _lastError = error.Message; }
        }

        /// <summary>未確定の移動やロードを止め、残っている要求の解放を開始する。</summary>
        private void Stop()
        {
            Task pump;
            Task transfers;
            List<CancellationTokenSource>? cancel;
            bool start;
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                _wanted.Clear();
                _observers = Array.Empty<WorldPoint>();
                _errors.Clear();
                cancel = Superseded();
                if (_transfer != null) (cancel ??= new()).Add(_transfer.Abort);
                _transfer = null;
                transfers = _transfersIdle?.Task ?? Task.CompletedTask;
                pump = Signal(out start);
            }
            CancelAll(cancel);
            if (start) _ = PumpAsync();
            _ = CloseAsync(pump, transfers);
        }

        /// <summary>計画と移動の後処理が終わった後にランタイムから登録を外す。</summary>
        private async Task CloseAsync(Task pump, Task transfers)
        {
            await Task.WhenAll(pump, transfers);
            _shutdown.Dispose();
            await ReleaseAsync(_scope);
            _runtime.Detach(this);
            _closed.TrySetResult(true);
        }

        /// <summary>観測と移動の要求を停止して後処理を待ち、ワールドの所有分を返す。</summary>
        /// <returns>ワールドが保持していたシーンの返却を待つタスク。</returns>
        public ValueTask DisposeAsync()
        {
            lock (_gate) CheckWait();
            Stop();
            return new ValueTask(_closed.Task);
        }
    }
}
