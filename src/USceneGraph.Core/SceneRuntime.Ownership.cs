using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph
{
    public sealed partial class SceneRuntime
    {
        /// <summary>個別の所有者が一回の取得を許可されるまで保持する予約。</summary>
        internal sealed class Request
        {
            /// <summary>要求が許可、取り消し、失敗のいずれかに確定したことを知らせる通知。</summary>
            internal readonly TaskCompletionSource<SceneLease> Completion =
                new(TaskCreationOptions.RunContinuationsAsynchronously);

            /// <summary>取得が成立したときに所有権を受け取るスコープ。</summary>
            internal readonly SceneScope Scope;

            /// <summary>要求したシーンのキー。</summary>
            internal readonly SceneKey Key;

            /// <summary>取得を許可するために必要なモード。</summary>
            internal readonly SceneMode Mode;

            /// <summary>利用者が指定した取得の目的。</summary>
            internal readonly string Reason;

            /// <summary>取得が成立するまでに受け付ける中止要求。</summary>
            internal readonly CancellationToken Token;

            /// <summary>待機終了時に解除するキャンセルの購読。</summary>
            internal CancellationTokenRegistration Registration;

            /// <summary>待機開始と取得成立を対応付ける要求番号。</summary>
            internal long Id;

            /// <summary>待機中に合流した先読みの理由。先読み元が先に閉じても利用実績を追跡できるよう残す。</summary>
            internal ScenePreload? JoinedPreload;

            /// <summary>許可前の取得条件と独立した中止手段を記録する。</summary>
            internal Request(SceneScope scope, SceneKey key, SceneMode mode, string reason, CancellationToken token)
            {
                Scope = scope;
                Key = key;
                Mode = mode;
                Reason = reason;
                Token = token;
            }

            /// <summary>中止通知をシーン操作と同じ順序で反映する。</summary>
            internal void Cancel() => Scope.Runtime.Post(this, static (runtime, request) => runtime.Cancel(request));
        }

        /// <summary>有効な親の下に、新しい名前と ID を持つ所有範囲を作る。</summary>
        internal SceneScope CreateChild(SceneScope parent, string name)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Contains("/"))
                throw new ArgumentException("A scope name must be a single path component.", nameof(name));
            lock (_gate)
            {
                if (!parent.IsOpen) throw new ObjectDisposedException(parent.Path);
                var child = new SceneScope(this, parent, name, ++_lastScope);
                (parent.Children ??= new()).Add(child);
                return child;
            }
        }

        /// <summary>キー、所有者、中止要求を確かめ、隔離された依存先のない取得だけを受け付ける。</summary>
        internal ValueTask<SceneLease> AcquireAsync(SceneScope owner, SceneKey key, SceneMode mode, string reason,
            CancellationToken token)
        {
            EnsureOutsideHook();
            if (!_nodes.TryGetValue(key, out var node)) throw new ArgumentException("Unknown scene " + key, nameof(key));
            if (mode != SceneMode.Hold && mode != SceneMode.Run) throw new ArgumentOutOfRangeException(nameof(mode));
            if (string.IsNullOrWhiteSpace(reason)) throw new ArgumentException("Supply an acquisition reason.", nameof(reason));
            if (token.IsCancellationRequested) return new ValueTask<SceneLease>(Task.FromCanceled<SceneLease>(token));
            var shared = TryShare(node, owner, mode, reason, token);
            if (shared != null) return new ValueTask<SceneLease>(shared);

            var request = new Request(owner, key, mode, reason, token);
            Post(request, static (runtime, pending) => runtime.ProcessRequest(pending));
            return new ValueTask<SceneLease>(request.Completion.Task);
        }

        /// <summary>進行中の操作を追い越さず、起動状態も先読み計画も変わらない取得だけをその場で許可する。</summary>
        private SceneLease? TryShare(Node node, SceneScope owner, SceneMode mode, string reason,
            CancellationToken token)
        {
            if (_context != null && SynchronizationContext.Current != _context) return null;
            lock (_gate)
            {
                if (_pumping || _blocked.Count != 0 || !node.Ready(mode) || node.Target < mode ||
                    !owner.IsOpen || token.IsCancellationRequested) return null;
                if (mode == SceneMode.Run && _preloads != null && !_preloads.Roots.Contains(node.Id.Key))
                    return null;

                long requestId = BeginRequest(node, owner, mode, reason);
                if (mode == SceneMode.Run) node.Runs++;
                else node.Holds++;
                var lease = AttachLease(node, owner, requestId, mode, reason);
                DiagnosticsChanged();
                return lease;
            }
        }

        /// <summary>所有権や物理状態が変わり得る要求を、先行する変更と同じキューで処理する。</summary>
        private void ProcessRequest(Request request)
        {
            var node = _nodes[request.Key];
            if (!request.Scope.IsOpen)
                request.Completion.TrySetException(new ObjectDisposedException(request.Scope.Path));
            else if (request.Token.IsCancellationRequested)
                request.Completion.TrySetCanceled(request.Token);
            else if (FindBlocker(node) is Node blocker)
                request.Completion.TrySetException(new SceneUnavailableException(request.Key, blocker.Id));
            else
                Accept(node, request);
        }

        /// <summary>待機の有無にかかわらず同じ採番と診断履歴を使う。</summary>
        private long BeginRequest(Node node, SceneScope owner, SceneMode mode, string reason)
        {
            long id = ++_lastRequest;
            Trace(SceneEventKind.Requested, node.Id, node.Phase, request: (owner, id, mode, reason));
            return id;
        }

        /// <summary>先読みへの合流を記録し、予約として要求を加え、取り消しの通知を登録する。</summary>
        private void Accept(Node node, Request request)
        {
            if (request.Mode == SceneMode.Run && node.Phase is ScenePhase.Loading or ScenePhase.Held or ScenePhase.Starting)
            {
                var item = _preloads?.Describe(request.Key);
                if (item?.State is ScenePreloadState.Loading or ScenePreloadState.Held) request.JoinedPreload = item;
            }
            request.Id = BeginRequest(node, request.Scope, request.Mode, request.Reason);
            (request.Scope.Waiting ??= new()).Add(request);
            (node.Pending ??= new()).Add(request);
            if (request.Token.CanBeCanceled)
                request.Registration = request.Token.Register(static state => ((Request)state!).Cancel(), request);
            ChangeDemand(node, SceneMode.None, request.Mode, null);
        }

        /// <summary>予約を対象と所有者の待機集合から外す。要求件数の変更は呼び出し側で行う。</summary>
        private static void Detach(Node node, Request request)
        {
            node.Pending!.Remove(request);
            request.Scope.Waiting!.Remove(request);
        }

        /// <summary>一意な取得を発行し、対象シーンと所有者の両方へ登録する。</summary>
        private SceneLease AttachLease(Node node, SceneScope owner, long requestId, SceneMode mode, string reason)
        {
            var lease = new SceneLease(owner, node.Id, requestId, ++_lastLease,
                mode == SceneMode.Run ? node.ActivationId : 0, mode, reason);
            Trace(SceneEventKind.Granted, node.Id, node.Phase, lease: lease);
            (node.Leases ??= new()).Add(lease);
            (owner.Leases ??= new()).Add(lease);
            return lease;
        }

        /// <summary>要求件数を減らさずに予約を取得へ移し、所有者へハンドルを渡す。</summary>
        private void Grant(Node node, Request request)
        {
            if (!request.Scope.IsOpen)
            {
                Cancel(request);
                return;
            }
            Detach(node, request);
            var lease = AttachLease(node, request.Scope, request.Id, request.Mode, request.Reason);
            if (_preloads != null)
            {
                if (lease.Mode == SceneMode.Run) _preloads.Enter(node.Id.Key, request.JoinedPreload);
                if (request.Scope == _preloads.Owner)
                {
                    _preloads.SetState(request.Key, ScenePreloadState.Held);
                    return;
                }
            }
            Defer(() =>
            {
                request.Registration.Dispose();
                request.Completion.TrySetResult(lease);
            });
        }

        /// <summary>未成立の予約だけを取り消し、取り消した一件分の要求を返す。</summary>
        private void Cancel(Request request, Exception? failure = null)
        {
            var node = _nodes[request.Key];
            if (node.Pending?.Contains(request) != true) return;
            Detach(node, request);
            Trace(failure == null ? SceneEventKind.Cancelled : SceneEventKind.Rejected, node.Id, node.Phase,
                request: (request.Scope, request.Id, request.Mode, request.Reason), error: failure);
            if (request.Scope == _preloads?.Owner)
            {
                if (failure != null) _preloads.SetState(request.Key, ScenePreloadState.Failed);
                Drop(node, request.Mode, request.Scope, null);
                return;
            }
            Defer(() =>
            {
                request.Registration.Dispose();
                if (failure != null) request.Completion.TrySetException(failure);
                else request.Completion.TrySetCanceled(request.Token.IsCancellationRequested
                    ? request.Token : new CancellationToken(true));
            });
            Drop(node, request.Mode, request.Scope, null);
        }

        /// <summary>一件の取得を返却する処理を状態変更キューに登録する。</summary>
        internal void Release(SceneLease lease) => Post(lease, static (runtime, item) => runtime.Return(item));

        /// <summary>所有者とシーンから同じ取得を一度だけ取り除き、それによって必要になった後処理を追跡する。</summary>
        private void Return(SceneLease lease)
        {
            if (lease.Owner.Leases?.Remove(lease) != true) return;
            lease.Invalidate();
            var node = _nodes[lease.InstanceId.Key];
            node.Leases!.Remove(lease);
            Trace(lease.Loss == null ? SceneEventKind.Released : SceneEventKind.Lost, lease.InstanceId,
                node.Phase, lease: lease, error: lease.Loss);
            Defer(lease, static (runtime, returned) => runtime.EndLeaseLifetime(returned));
            if (lease.Mode == SceneMode.Run && _preloads != null && !HasRunLease(node))
                _preloads.Leave(node.Id.Key);
            bool automatic = lease.Owner == _preloads?.Owner;
            if (automatic && lease.Loss != null) _preloads!.SetState(node.Id.Key, ScenePreloadState.Failed);
            Drop(node, lease.Mode, lease.Owner, automatic ? null : lease);
        }

        /// <summary>寿命を使う取得だけにトークンを割り当てる。返却後の初回参照では失効済みの状態で渡す。</summary>
        internal CancellationToken LeaseLifetime(SceneLease lease)
        {
            lock (_gate)
            {
                if (lease.Source != null) return lease.Token;
                var source = new CancellationTokenSource();
                lease.Source = source;
                lease.Token = source.Token;
                if (lease.LifetimeEnded)
                {
                    source.Cancel();
                    source.Dispose();
                }
                return lease.Token;
            }
        }

        /// <summary>トークンの有無にかかわらず失効を確定し、登録済みのコールバックをロック外で実行する。</summary>
        private void EndLeaseLifetime(SceneLease lease)
        {
            CancellationTokenSource? source;
            lock (_gate)
            {
                lease.LifetimeEnded = true;
                source = lease.Source;
            }
            if (source != null) CancelLifetime(source, lease.InstanceId, _nodes[lease.InstanceId.Key].Phase);
        }

        /// <summary>先読みの起点を維持する直接の Run 取得が残っているかを調べる。</summary>
        private static bool HasRunLease(Node node)
        {
            if (node.Leases == null) return false;
            foreach (var lease in node.Leases)
                if (lease.Mode == SceneMode.Run) return true;
            return false;
        }

        /// <summary>閉じる対象の子孫を処理順にたどるための作業領域。</summary>
        private readonly Stack<SceneScope> _descendants = new();

        /// <summary>スコープの取得を列挙し終えてから返却するための作業領域。</summary>
        private readonly List<SceneLease> _releases = new();

        /// <summary>子を含む所有範囲の監視と予約を停止し、子から順に取得を回収できるよう登録する。</summary>
        internal void Close(SceneScope scope) => Post(scope, static (runtime, owner) => runtime.BeginClose(owner));

        /// <summary>子孫を順に失効させ、通知と返却を予約する。</summary>
        private void BeginClose(SceneScope scope)
        {
            _descendants.Push(scope);
            while (_descendants.Count > 0)
            {
                var current = _descendants.Pop();
                if (current.Closing) continue;
                current.Invalidate();
                current.Closing = true;
                Defer(current, static (runtime, owner) =>
                    runtime.CancelLifetime(owner.End, default, ScenePhase.Absent));
                if (current.Children != null)
                    foreach (var child in current.Children) _descendants.Push(child);
                if (current.Observers != null)
                    foreach (var observer in current.Observers.ToArray()) DetachObserver(observer);
                if (current.Waiting != null)
                    foreach (var request in current.Waiting.ToArray()) Cancel(request);
                _closing.Enqueue(current);
            }
        }

        /// <summary>子の終了、自分の取得、派生した後処理を順に待って、失敗を親へ引き継ぐ。</summary>
        private void ContinueClose(SceneScope scope)
        {
            if (scope.Children?.Count > 0 || scope.Closed) return;
            if (!scope.Releasing)
            {
                scope.Releasing = true;
                if (scope.Leases != null)
                {
                    _releases.AddRange(scope.Leases);
                    foreach (var lease in _releases) Return(lease);
                    _releases.Clear();
                }
            }
            if (scope.Returning > 0) return;
            if (scope.Parent != null)
            {
                scope.Parent.Children!.Remove(scope);
                if (scope.Parent.Closing)
                {
                    if (scope.Failures != null) (scope.Parent.Failures ??= new()).AddRange(scope.Failures);
                    _closing.Enqueue(scope.Parent);
                }
            }
            if (scope == Root)
            {
                foreach (var blocked in _blocked)
                    if (blocked.Phase == ScenePhase.Quarantined && blocked.LastFailure != null &&
                        scope.Failures?.Exists(f => f.InstanceId == blocked.Id) != true)
                        (scope.Failures ??= new()).Add(blocked.LastFailure);
            }
            scope.Closed = true;
            Defer(scope, static (_, closed) => CompleteCleanup(closed.Completion, closed.Failures));
        }
    }
}
