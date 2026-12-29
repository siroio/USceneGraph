using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph.Streaming
{
    public sealed partial class WorldStream
    {
        private async Task PumpAsync()
        {
            while (true)
            {
                Need[] desired;
                lock (_gate)
                {
                    _dirty = false;
                    desired = _wanted.Values.OrderByDescending(n => n.Underfoot)
                        .ThenByDescending(n => n.Mode == SceneMode.Run && !n.Until.HasValue)
                        .ThenByDescending(n => n.Area.Priority).ThenBy(n => n.Distance).ThenBy(n => n.Key).ToArray();
                }
                try { await ReconcileAsync(desired); }
                catch (Exception error)
                {
                    lock (_gate)
                    {
                        _lastError = error.Message;
                        _nextReview = Math.Min(_nextReview, _time + _options.RetrySeconds);
                    }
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

        private bool Fits(IEnumerable<SceneKey> targets)
        {
            if (_options.MaxResidentMiB == long.MaxValue) return true;
            var keys = new HashSet<SceneKey>();
            _runtime.Catalog.AddRequired(keys, targets.Concat(_loading.Keys));
            keys.UnionWith(_runtime.ResidentKeys());
            return _runtime.Catalog.EstimatedSize(keys) <= _options.MaxResidentMiB;
        }

        private async Task ReconcileAsync(Need[] desired)
        {
            var returns = new List<Claim>();
            lock (_gate)
            {
                if (_dirty) return;
                bool pressure = !Fits(desired.Where(n => n.Mode == SceneMode.Run && !n.Until.HasValue).Select(n => n.Key));
                foreach (var item in _claims.ToArray())
                {
                    if (_wanted.TryGetValue(item.Key, out var need) && item.Value.Lease.IsValid)
                    {
                        if (!pressure || (need.Mode == SceneMode.Run && !need.Until.HasValue)) continue;
                        if (need.Until.HasValue)
                        {
                            _wanted.Remove(item.Key);
                            _errors.Remove(item.Key);
                        }
                    }
                    returns.Add(item.Value);
                    _claims.Remove(item.Key);
                }
            }
            await Task.WhenAll(returns.Select(c => ReleaseAsync(c.Scope)));

            var tasks = new List<Task>();
            foreach (var need in desired)
            {
                CancellationTokenSource abort;
                lock (_gate)
                {
                    if (_dirty || _disposed) break;
                    if (!_wanted.ContainsKey(need.Key) || _errors.ContainsKey(need.Key)) continue;
                    if (_claims.TryGetValue(need.Key, out var claim) && claim.Lease.IsValid && claim.Lease.Mode == need.Mode)
                        continue;
                    if (!Fits(new[] { need.Key }))
                    {
                        Block(need.Key, AreaState.BudgetExceeded, "Resident scene budget or size estimate");
                        continue;
                    }
                    abort = new CancellationTokenSource();
                    _loading.Add(need.Key, (need.Mode, abort));
                }
                tasks.Add(LoadAsync(need, abort));
                if (tasks.Count == _options.ConcurrentRequests)
                {
                    await Task.WhenAll(tasks);
                    tasks.Clear();
                }
            }
            await Task.WhenAll(tasks);
        }

        private void Block(SceneKey key, AreaState state, string reason)
        {
            var retry = _time + _options.RetrySeconds;
            _errors[key] = (state, reason, retry);
            _nextReview = Math.Min(_nextReview, retry);
        }

        private async Task LoadAsync(Need need, CancellationTokenSource abort)
        {
            SceneScope? candidate = null;
            SceneScope? previous = null;
            try
            {
                candidate = _scope.CreateChild(need.Key.Value.Replace('/', '_'));
                var lease = await candidate.AcquireAsync(need.Key, need.Mode,
                    need.Mode == SceneMode.Run ? "World observer" : "World preload", abort.Token);
                var claim = new Claim(candidate, lease);
                if (!abort.IsCancellationRequested) Ready(need.Area, claim);
                lock (_gate)
                {
                    // A slower load may still satisfy the new plan. Never transfer a stale owner.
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
                // Acquire the replacement before returning the old Hold or Run.
                if (previous != null) await ReleaseAsync(previous);
            }
        }

        private async Task ReleaseAsync(SceneScope owner)
        {
            try { await owner.DisposeAsync(); }
            catch (Exception error) { lock (_gate) _lastError = error.Message; }
        }

        private void Stop()
        {
            Task pump;
            Task transfers;
            List<CancellationTokenSource> cancel;
            bool start;
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                _wanted.Clear();
                _observers = Array.Empty<WorldPoint>();
                _errors.Clear();
                cancel = Superseded();
                if (_transfer != null) cancel.Add(_transfer.Abort);
                _transfer = null;
                transfers = _transfersIdle?.Task ?? Task.CompletedTask;
                pump = Signal(out start);
            }
            foreach (var source in cancel) Cancel(source);
            if (start) _ = PumpAsync();
            _ = CloseAsync(pump, transfers);
        }

        private async Task CloseAsync(Task pump, Task transfers)
        {
            await Task.WhenAll(pump, transfers);
            _shutdown.Dispose();
            await ReleaseAsync(_scope);
            _runtime.Detach(this);
            _closed.TrySetResult(true);
        }

        public ValueTask DisposeAsync()
        {
            lock (_gate) CheckWait();
            Stop();
            return new ValueTask(_closed.Task);
        }
    }
}
