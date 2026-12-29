using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph.Streaming
{
    public sealed partial class WorldStream
    {
        private sealed class Transfer
        {
            internal readonly long Id;
            internal readonly int Observer;
            internal readonly CancellationTokenSource Abort;

            internal Transfer(long id, int observer, CancellationToken token)
            {
                Id = id;
                Observer = observer;
                Abort = CancellationTokenSource.CreateLinkedTokenSource(token);
            }
        }

        private Transfer? _transfer;
        private long _nextTransfer;
        private int _transfers;
        private TaskCompletionSource<bool>? _transfersIdle;
        private Dictionary<SceneKey, Claim>? _committingClaims;

        /// <summary>
        /// Prepare the destination independently of the old observer. The synchronous commit callback
        /// moves the player exactly once or returns false without moving. Do not reenter the stream there.
        /// </summary>
        public async Task<TransferResult> TransferAsync(int observer, WorldPoint destination, double safetyRadius,
            Func<WorldPoint, bool> tryMove, Func<WorldPoint, CancellationToken, Task<bool>>? validate = null,
            CancellationToken token = default)
        {
            _runtime.EnsureOutsideHook();
            if (tryMove == null) throw new ArgumentNullException(nameof(tryMove));
            var targets = Index.Around(destination, safetyRadius).OrderByDescending(a => a.Contains(destination))
                .ThenByDescending(a => a.Priority).ThenBy(a => a.Key).ToArray();
            // Validate the observer lookup before handing movement to the game.
            Index.Query(destination, Math.Max(_options.ExitRadius, _options.PreloadRadius), out _);
            Transfer request;
            Transfer? prior;
            lock (_gate)
            {
                CheckOpen();
                if (observer < 0 || observer >= _observers.Length) throw new ArgumentOutOfRangeException(nameof(observer));
                request = new Transfer(++_nextTransfer, observer, token);
                prior = _transfer;
                _transfer = request;
                _transfers++;
                _transfersIdle ??= new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            if (prior != null) Cancel(prior.Abort);

            var staged = new Dictionary<SceneKey, Claim>();
            var returns = new List<SceneScope>();
            SceneScope? holds = null;
            var cancellation = request.Abort.Token;
            try
            {
                cancellation.ThrowIfCancellationRequested();
                if (!targets.Any(a => a.Contains(destination))) return new TransferResult(request.Id, TransferStatus.NotReady);
                lock (_gate)
                    if (!Fits(targets.Select(a => a.Key))) return new TransferResult(request.Id, TransferStatus.BudgetExceeded);
                holds = _scope.CreateChild("Transfer-" + request.Id);
                foreach (var area in targets)
                    await holds.AcquireAsync(area.Key, SceneMode.Hold, "Transfer staging", cancellation);
                foreach (var area in targets)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var scope = _scope.CreateChild("Destination-" + request.Id);
                    returns.Add(scope);
                    var lease = await scope.AcquireAsync(area.Key, SceneMode.Run, "Transfer destination", cancellation);
                    staged[area.Key] = new Claim(scope, lease);
                }
                bool valid = targets.All(a => Ready(a, staged[a.Key]));
                if (valid && validate != null)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var previous = _validating.Value;
                    lock (_gate) _validating.Value = _transfersIdle!.Task;
                    try { valid = await ValidateAsync(validate(destination, cancellation), cancellation); }
                    finally { _validating.Value = previous; }
                    cancellation.ThrowIfCancellationRequested();
                    if (valid) valid = targets.All(a => Ready(a, staged[a.Key]));
                }

                bool start;
                Task settled;
                List<CancellationTokenSource> cancel;
                lock (_gate)
                {
                    if (_transfer != request || _disposed || cancellation.IsCancellationRequested)
                        return Interrupted(request, token);
                    if (!valid || staged.Values.Any(c => !c.Lease.IsValid))
                        return new TransferResult(request.Id, TransferStatus.NotReady);

                    // Staged Run leases keep the floor alive until the new observer owns the same generation.
                    _committingClaims = staged;
                    try
                    {
                        if (!tryMove(destination)) return new TransferResult(request.Id, TransferStatus.NotReady);
                    }
                    finally { _committingClaims = null; }
                    var points = (WorldPoint[])_observers.Clone();
                    points[observer] = destination;
                    Plan(points, true);
                    foreach (var pair in staged)
                    {
                        if (!_wanted.TryGetValue(pair.Key, out var need) || need.Mode != SceneMode.Run) continue;
                        if (_claims.TryGetValue(pair.Key, out var existing)) returns.Add(existing.Scope);
                        _claims[pair.Key] = pair.Value;
                        returns.Remove(pair.Value.Scope);
                        _errors.Remove(pair.Key);
                    }
                    _transfer = null;
                    cancel = Superseded();
                    settled = Signal(out start);
                }
                foreach (var source in cancel) Cancel(source);
                if (start) _ = PumpAsync();
                await settled;
                return new TransferResult(request.Id, TransferStatus.Arrived);
            }
            catch (Exception error)
            {
                lock (_gate)
                {
                    if (_transfer != request || cancellation.IsCancellationRequested || _disposed) return Interrupted(request, token);
                    _lastError = error.Message;
                }
                return new TransferResult(request.Id, TransferStatus.Failed, error);
            }
            finally
            {
                foreach (var scope in returns) await ReleaseAsync(scope);
                if (holds != null) await ReleaseAsync(holds);
                lock (_gate)
                {
                    if (_transfer == request) _transfer = null;
                    request.Abort.Dispose();
                    if (--_transfers == 0)
                    {
                        _transfersIdle!.TrySetResult(true);
                        _transfersIdle = null;
                    }
                }
            }
        }

        // The validator can be a remote check. Its late answer must never retain scenes or commit a move.
        private static async Task<bool> ValidateAsync(Task<bool> check, CancellationToken token)
        {
            if (check.IsCompleted) return await check;
            var stop = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = token.Register(() => stop.TrySetResult(false));
            if (await Task.WhenAny(check, stop.Task) == check) return await check;
            _ = check.ContinueWith(t => { _ = t.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            return false;
        }

        private TransferResult Interrupted(Transfer request, CancellationToken token) =>
            new(request.Id, _disposed ? TransferStatus.Disposed :
                token.IsCancellationRequested ? TransferStatus.Cancelled : TransferStatus.Superseded);
    }
}
