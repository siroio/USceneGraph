using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace USceneGraph
{
    public sealed partial class SceneRuntime
    {
        /// <summary>実体の消失や隔離後も後処理が終わるまで新しい取得を止める対象。</summary>
        private readonly HashSet<Node> _blocked = new();

        /// <summary>要求元とその必須依存先から、新しい取得を妨げているノードを探す。</summary>
        private Node? FindBlocker(Node node)
        {
            if (_blocked.Count == 0) return null;
            var seen = new HashSet<Node>();
            var pending = new Stack<Node>();
            pending.Push(node);
            while (pending.Count != 0)
            {
                var current = pending.Pop();
                if (!seen.Add(current)) continue;
                if (_blocked.Contains(current)) return current;
                foreach (var child in current.Dependencies) pending.Push(child);
            }
            return null;
        }

        /// <summary>ホストが検出した予期しない物理シーンの消失を通知する。</summary>
        /// <param name="id">消失を検出した時点で記録した物理 ID。</param>
        /// <returns>該当世代の外部消失を受理した場合は true。古い世代や予定どおりの解放は false。</returns>
        public Task<bool> ReportUnloadedAsync(SceneInstanceId id) =>
            ReportLossAsync(id, new InvalidOperationException("Physical instance was lost."), missing: true);

        /// <summary>ロード済みの実体で回復不能な障害が起きたことを通知し、依存元を失効させて回収する。</summary>
        /// <param name="id">障害が発生した物理シーンの ID。</param>
        /// <param name="cause">ホスト側で検出した例外。</param>
        /// <returns>新しい障害を受理した場合は true。重複や古い世代の報告は false。</returns>
        public Task<bool> ReportFaultAsync(SceneInstanceId id, Exception cause) =>
            ReportLossAsync(id, cause ?? throw new ArgumentNullException(nameof(cause)), missing: false);

        /// <summary>物理世代を照合してから外部アンロードまたは障害を反映し、以前の世代からの通知を除外する。</summary>
        private Task<bool> ReportLossAsync(SceneInstanceId id, Exception cause, bool missing)
        {
            var accepted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Post(() =>
            {
                if (id.RuntimeId != RuntimeId || !_nodes.TryGetValue(id.Key, out var node) ||
                    node.Id != id || node.Missing || node.Phase is ScenePhase.Absent or ScenePhase.Unloading ||
                    (!missing && (node.Instance == null || _blocked.Contains(node))))
                {
                    Trace(SceneEventKind.Ignored, id, ScenePhase.Absent);
                    accepted.TrySetResult(false);
                    return;
                }

                Trace(missing ? SceneEventKind.ExternalLoss : SceneEventKind.InstanceFault,
                    id, node.Phase, error: missing ? null : cause);
                node.Missing = missing;
                Invalidate(node, node.Phase, cause);
                if (missing && node.Work == null) ForgetMissing(node);
                CompleteAfterUnlock(accepted);
            });
            return accepted.Task;
        }

        /// <summary>隔離した世代の停止または解放を再試行する。</summary>
        /// <param name="id">ホスト側でも回収の安全性を確認した物理 ID。</param>
        /// <returns>指定した世代の再試行の成否を伝えるタスク。</returns>
        /// <exception cref="InvalidOperationException">世代が一致しない、または先行処理が残るなど安全に再試行できない場合。</exception>
        public Task RetryCleanupAsync(SceneInstanceId id)
        {
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Post(() =>
            {
                if (id.RuntimeId != RuntimeId || !_nodes.TryGetValue(id.Key, out var node) ||
                    node.Id != id || !node.CanRetryCleanup)
                {
                    done.TrySetException(new InvalidOperationException("No safe cleanup is available for " + id));
                    return;
                }
                Trace(SceneEventKind.Retry, id, node.RetryPhase);
                var cause = new CleanupPath(new Cleanup(Root, done), id.Key);
                if (node.RetryPhase == ScenePhase.Stopping) node.StopOwner = cause.Retain();
                node.UnloadOwner = cause.Retain();
                Finish(cause);
                Begin(node, node.RetryPhase);
            });
            return done.Task;
        }

        /// <summary>依存元の集合を変更する前に影響範囲を確定する。起動の失敗時は Run の転送経路に絞れる。</summary>
        private static List<Node> Dependents(Node root, bool runOnly = false)
        {
            var nodes = new List<Node> { root };
            var seen = new HashSet<Node> { root };
            for (int i = 0; i < nodes.Count; ++i)
            {
                var parents = nodes[i].Parents;
                if (parents == null) continue;
                foreach (var parent in parents)
                {
                    if (runOnly && parent.Forwarded != SceneMode.Run) continue;
                    if (seen.Add(parent)) nodes.Add(parent);
                }
            }
            return nodes;
        }

        /// <summary>失敗を利用者へ伝える時点でだけ、要求元から原因までの経路を復元する。</summary>
        private static SceneOperationException FailureFor(Node subject, Node root, ScenePhase phase, Exception cause,
            HashSet<Node>? participants = null)
        {
            var path = GraphPath.Find(subject, root, n => participants == null
                ? n.Dependencies : n.Dependencies.Where(participants.Contains))!;
            return new SceneOperationException(root.Id, phase, path.Select(n => n.Id.Key), cause);
        }

        /// <summary>失敗した処理に参加した予約を取り消す。起動だけの失敗では Hold を維持する。</summary>
        private void FailRequests(Node root, ScenePhase phase, Exception cause)
        {
            root.LastFailure = FailureFor(root, root, phase, cause);
            bool runOnly = phase == ScenePhase.Starting;
            var affected = Dependents(root, runOnly);
            var participants = runOnly ? new HashSet<Node>(affected) : null;
            foreach (var node in affected)
            {
                if (node.Pending == null) continue;
                foreach (var request in node.Pending.ToArray())
                {
                    if (runOnly && request.Mode == SceneMode.Hold) continue;
                    var error = FailureFor(node, root, phase, cause, participants);
                    node.LastFailure = error;
                    Cancel(request, error);
                }
            }
        }

        /// <summary>影響を受けた起動と取得を失効させ、既存の隔離原因を維持しながら後処理を進める。</summary>
        private void Invalidate(Node root, ScenePhase phase, Exception cause)
        {
            var affected = Dependents(root);
            var origin = FailureFor(root, root, phase, cause);
            foreach (var node in affected)
            {
                if (node.Activation != null) node.Activation.Loss ??= origin;
                if (node == root || !node.Isolated) node.LastFailure = origin;
                _blocked.Add(node);
                Unpublish(node);
                Mark(node);
                if (node.Work is { Phase: ScenePhase.Starting } op)
                    CancelAfterUnlock(op);
                else if (node.Phase == ScenePhase.Active && !node.Missing && node.Lifetime is { } lifetime)
                    Defer(() => SignalCancellation(lifetime, node.Id, ScenePhase.Active));
                if (!(node.Pending?.Count > 0 || node.Leases?.Count > 0)) continue;
                var error = node == root ? origin : FailureFor(node, root, phase, cause);
                node.LastFailure = error;
                if (node.Pending != null)
                    foreach (var request in node.Pending.ToArray()) Cancel(request, error);
                if (node.Leases == null) continue;
                foreach (var lease in node.Leases.ToArray())
                {
                    lease.Loss = error;
                    Return(lease);
                }
            }
        }

        /// <summary>外部で実体が消えた世代の公開物と操作状態を片付け、不要になった依存を返す。</summary>
        private void ForgetMissing(Node node)
        {
            EndActivation(node);
            var lifetime = node.Lifetime;
            if (lifetime != null)
            {
                node.Lifetime = null;
                Defer(() => CancelLifetime(lifetime, node.Id, node.Phase));
            }
            node.Instance = null;
            node.Phase = ScenePhase.Absent;
            EndUnload(node);
            Finish(node.StopOwner);
            node.StopOwner = null;
            Mark(node);
        }

        /// <summary>安全に終了できなかった実体を隔離し、失敗の通知と再試行の開始段階を記録する。</summary>
        private void Quarantine(Node node, Operation operation, Exception cause)
        {
            var phase = operation.Phase;
            Trace(SceneEventKind.Quarantined, node.Id, phase, operation, error: cause);
            node.Phase = ScenePhase.Quarantined;
            node.RetryPhase = phase is ScenePhase.Starting or ScenePhase.Stopping
                ? ScenePhase.Stopping : ScenePhase.Unloading;
            node.Isolated = true;
            Invalidate(node, phase, cause);
            var stop = node.StopOwner;
            var unload = node.UnloadOwner;
            stop?.Fail(node.Id, phase, cause);
            if (stop?.Batch != unload?.Batch) unload?.Fail(node.Id, phase, cause);
            Finish(stop);
            Finish(unload);
            node.StopOwner = node.UnloadOwner = null;
        }
    }
}
