using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph.Streaming
{
    public sealed partial class WorldStream
    {
        /// <summary>移動を確定するまでの一時的な取得と、取り消しの単位。</summary>
        private sealed class Transfer
        {
            /// <summary>後から届いた移動要求と区別する連番。</summary>
            internal readonly long Id;

            /// <summary>切り替える観測者の添字。</summary>
            internal readonly int Observer;

            /// <summary>呼び出し元のキャンセルと、新しい要求による中止を受け付ける。</summary>
            internal readonly CancellationTokenSource Abort;

            /// <summary>移動の確定まで通常の保持とは別に確保する移動先の参照。</summary>
            internal readonly Dictionary<SceneKey, Claim> Staged = new();

            /// <summary>移動の成否が決まった時点で不要になったスコープの解放先一覧。</summary>
            internal readonly List<SceneScope> ToRelease = new();

            /// <summary>移動先を実行する前に必要なシーンを保持する一時スコープ。</summary>
            internal SceneScope? Holds;

            /// <summary>呼び出し元のキャンセルに連動する移動要求を作る。</summary>
            internal Transfer(long id, int observer, CancellationToken token)
            {
                Id = id;
                Observer = observer;
                Abort = token.CanBeCanceled ? CancellationTokenSource.CreateLinkedTokenSource(token) : new CancellationTokenSource();
            }
        }

        /// <summary>移動を確定する権利がある最新の要求。</summary>
        private Transfer? _transfer;

        /// <summary>次の要求を識別するための採番元。</summary>
        private long _nextTransfer;

        /// <summary>後処理中のものも含めた移動要求数。</summary>
        private int _transfers;

        /// <summary>すべての移動要求の後処理が完了したことを知らせる通知。</summary>
        private TaskCompletionSource<bool>? _transfersIdle;

        /// <summary>移動の同期処理中に限り準備確認から見える移動先の取得。</summary>
        private Dictionary<SceneKey, Claim>? _committingClaims;

        /// <summary>移動先を含む区画を先に置き、同順位は区画の優先度とキーで決める。</summary>
        private static void SortDestination(WorldArea[] targets, WorldPoint destination)
        {
            Array.Sort(targets, (left, right) =>
            {
                int order = right.Contains(destination).CompareTo(left.Contains(destination));
                if (order == 0) order = right.Priority.CompareTo(left.Priority);
                return order != 0 ? order : left.Key.CompareTo(right.Key);
            });
        }

        /// <summary>移動元を維持したまま移動先を準備し、検証に成功した場合だけ観測位置を切り替える。</summary>
        /// <param name="observer">直近の観測位置一覧における対象の添字。</param>
        /// <param name="destination">新しい観測位置。</param>
        /// <param name="safetyRadius">移動前に起動しておく範囲の半径。</param>
        /// <param name="tryMove">一度だけ同期的に移動して true を返す。移動しない場合は false を返す。処理中にワールドを変更しない。</param>
        /// <param name="validate">移動直前に行う任意の非同期検証。</param>
        /// <param name="token">確定前のキャンセル要求。</param>
        /// <returns>移動の成否と中止理由。</returns>
        /// <remarks>新しい移動要求が来ると先行する要求は中止される。移動先が必要とする観測半径も移動前に検査する。</remarks>
        public async Task<TransferResult> TransferAsync(int observer, WorldPoint destination, double safetyRadius,
            Func<WorldPoint, bool> tryMove, Func<WorldPoint, CancellationToken, Task<bool>>? validate = null,
            CancellationToken token = default)
        {
            _runtime.EnsureOutsideHook();
            if (tryMove == null) throw new ArgumentNullException(nameof(tryMove));
            WorldArea[] targets;
            lock (_gate)
            {
                Index.Query(destination, safetyRadius, _near, _seen);
                Index.QueryBounds(destination, Math.Max(_options.ExitRadius, _options.PreloadRadius));
                targets = _near.ToArray();
            }
            if (targets.Length > 1) SortDestination(targets, destination);
            var request = BeginTransfer(observer, token);
            try
            {
                request.Abort.Token.ThrowIfCancellationRequested();
                if (targets.Length == 0 || !targets[0].Contains(destination))
                    return new TransferResult(request.Id, TransferStatus.NotReady);
                lock (_gate)
                    if (!Fits(destination: targets))
                        return new TransferResult(request.Id, TransferStatus.BudgetExceeded);

                await StageDestinationAsync(request, targets);
                var valid = await ValidateDestinationAsync(request, targets, destination, validate);
                return await CommitTransferAsync(request, destination, valid, tryMove, token);
            }
            catch (Exception error)
            {
                lock (_gate)
                {
                    if (_transfer != request || request.Abort.IsCancellationRequested || _disposed)
                        return Interrupted(request, token);
                    _lastError = error.Message;
                }
                return new TransferResult(request.Id, TransferStatus.Failed, error);
            }
            finally
            {
                await EndTransferAsync(request);
            }
        }

        /// <summary>新しい要求を登録してから、以前の要求をロックの外で中止する。</summary>
        private Transfer BeginTransfer(int observer, CancellationToken token)
        {
            Transfer request;
            Transfer? prior;
            lock (_gate)
            {
                CheckOpen();
                if (observer < 0 || observer >= _observers.Length)
                    throw new ArgumentOutOfRangeException(nameof(observer));

                request = new Transfer(++_nextTransfer, observer, token);
                prior = _transfer;
                _transfer = request;
                _transfers++;
                _transfersIdle ??= new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            if (prior != null) Cancel(prior.Abort);
            return request;
        }

        /// <summary>対象全体を先に Hold し、移動元の所有権を保ったまま区画ごとに Run を取得する。</summary>
        private async Task StageDestinationAsync(Transfer request, WorldArea[] targets)
        {
            var token = request.Abort.Token;
            request.Holds = _scope.CreateChild("Transfer-" + request.Id);
            foreach (var area in targets)
                await request.Holds.AcquireAsync(area.Key, SceneMode.Hold, "Transfer staging", token);

            foreach (var area in targets)
            {
                token.ThrowIfCancellationRequested();
                var scope = _scope.CreateChild("Destination-" + request.Id);
                request.ToRelease.Add(scope);
                var lease = await scope.AcquireAsync(area.Key, SceneMode.Run, "Transfer destination", token);
                request.Staged[area.Key] = new Claim(scope, lease);
            }
        }

        /// <summary>ゲーム側の検証が非同期に完了した後も、全区画が有効であることを確かめる。</summary>
        private async Task<bool> ValidateDestinationAsync(Transfer request, WorldArea[] targets,
            WorldPoint destination, Func<WorldPoint, CancellationToken, Task<bool>>? validate)
        {
            bool ReadyToMove()
            {
                foreach (var area in targets)
                    if (!Ready(area, request.Staged[area.Key])) return false;
                return true;
            }
            if (!ReadyToMove()) return false;
            if (validate == null) return true;

            var token = request.Abort.Token;
            token.ThrowIfCancellationRequested();
            var previous = _validating.Value;
            lock (_gate) _validating.Value = _transfersIdle!.Task;
            bool valid;
            try { valid = await ValidateAsync(validate(destination, token), token); }
            finally { _validating.Value = previous; }

            token.ThrowIfCancellationRequested();
            return valid && ReadyToMove();
        }

        /// <summary>最新の要求だけが移動を確定できる。ゲーム側の移動と所有権の引き継ぎを同じロック内で行う。</summary>
        private async Task<TransferResult> CommitTransferAsync(Transfer request, WorldPoint destination,
            bool valid, Func<WorldPoint, bool> tryMove, CancellationToken token)
        {
            bool start;
            Task settled;
            List<CancellationTokenSource>? cancel;
            lock (_gate)
            {
                if (_transfer != request || _disposed || request.Abort.IsCancellationRequested)
                    return Interrupted(request, token);
                if (!valid) return new TransferResult(request.Id, TransferStatus.NotReady);
                foreach (var claim in request.Staged.Values)
                    if (!claim.Lease.IsValid) return new TransferResult(request.Id, TransferStatus.NotReady);

                _committingClaims = request.Staged;
                try
                {
                    if (!tryMove(destination)) return new TransferResult(request.Id, TransferStatus.NotReady);
                }
                finally { _committingClaims = null; }

                AdoptDestination(request, destination);
                _transfer = null;
                cancel = Superseded();
                settled = Signal(out start);
            }

            CancelAll(cancel);
            if (start) _ = PumpAsync();
            await settled;
            return new TransferResult(request.Id, TransferStatus.Arrived);
        }

        /// <summary>移動先で引き続き必要な Run を観測者へ渡し、足場を再ロードせずに旧スコープを返却対象にする。</summary>
        private void AdoptDestination(Transfer request, WorldPoint destination)
        {
            var points = _buffer.Length == _observers.Length ? _buffer : new WorldPoint[_observers.Length];
            _observers.CopyTo(points, 0);
            points[request.Observer] = destination;
            Plan(points, true);
            foreach (var pair in request.Staged)
            {
                if (!_wanted.TryGetValue(pair.Key, out var need) || need.Mode != SceneMode.Run) continue;
                if (_claims.TryGetValue(pair.Key, out var existing)) request.ToRelease.Add(existing.Scope);
                _claims[pair.Key] = pair.Value;
                request.ToRelease.Remove(pair.Value.Scope);
                _errors.Remove(pair.Key);
            }
        }

        /// <summary>引き継がなかった資源を成功・中止・失敗のどの経路でも返し、最後の移動の終了を通知する。</summary>
        private async Task EndTransferAsync(Transfer request)
        {
            foreach (var scope in request.ToRelease) await ReleaseAsync(scope);
            if (request.Holds != null) await ReleaseAsync(request.Holds);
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

        /// <summary>中止が先に届いたときは検証結果を待たずに戻り、遅れて発生した例外だけを観測する。</summary>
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

        /// <summary>破棄、呼び出し元による中止、新しい要求による置き換えを区別する。</summary>
        private TransferResult Interrupted(Transfer request, CancellationToken token) =>
            new(request.Id, _disposed ? TransferStatus.Disposed :
                token.IsCancellationRequested ? TransferStatus.Cancelled : TransferStatus.Superseded);
    }
}
