using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace USceneGraph
{
    public sealed partial class SceneRuntime
    {
        // A native loss may have already removed the physical node, while its old parents
        // still have to finish stopping. Do not let new acquisitions enter the old graph.
        private readonly HashSet<Node> _blocked = new();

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

        /// <summary>Report an unexpected loss of this exact native instance. False means stale or expected.</summary>
        public Task<bool> ReportUnloadedAsync(SceneInstanceId id) =>
            ReportLossAsync(id, new InvalidOperationException("Physical instance was lost."), missing: true);

        /// <summary>
        /// Report a fatal host-side fault in a still-loaded instance. Revoke dependents and
        /// run normal cleanup, including physical unload. Stale or repeated faults return false.
        /// </summary>
        public Task<bool> ReportFaultAsync(SceneInstanceId id, Exception cause) =>
            ReportLossAsync(id, cause ?? throw new ArgumentNullException(nameof(cause)), missing: false);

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
                _effects.Enqueue(() => accepted.TrySetResult(true));
            });
            return accepted.Task;
        }

        /// <summary>Retry only after the host confirms that cleanup of this exact instance is safe.</summary>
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

        private static List<Node> Dependents(Node root, bool runOnly = false)
        {
            // Snapshot first. Cancelling a pending parent can remove an edge during traversal.
            var nodes = new List<Node> { root };
            var seen = new HashSet<Node> { root };
            for (int i = 0; i < nodes.Count; ++i)
                foreach (var parent in nodes[i].Parents)
                {
                    if (runOnly && parent.Forwarded != SceneMode.Run) continue;
                    if (seen.Add(parent)) nodes.Add(parent);
                }
            return nodes;
        }

        private static SceneOperationException FailureFor(Node subject, Node root, ScenePhase phase, Exception cause,
            HashSet<Node>? participants = null)
        {
            var path = GraphPath.Find(subject, root, n => participants == null
                ? n.Dependencies : n.Dependencies.Where(participants.Contains))!;
            return new SceneOperationException(root.Id, phase, path.Select(n => n.Id.Key), cause);
        }

        private void FailRequests(Node root, ScenePhase phase, Exception cause)
        {
            root.LastFailure = FailureFor(root, root, phase, cause);
            // A queued next generation may want Run while its unloading predecessor
            // forwards only Hold. It has not joined an independent activation attempt.
            bool runOnly = phase == ScenePhase.Starting;
            var affected = Dependents(root, runOnly);
            var participants = runOnly ? new HashSet<Node>(affected) : null;
            foreach (var node in affected)
            {
                foreach (var request in node.Pending.ToArray())
                {
                    if (runOnly && request.Mode == SceneMode.Hold) continue;
                    var error = FailureFor(node, root, phase, cause, participants);
                    node.LastFailure = error;
                    Cancel(request, error);
                }
            }
        }

        private void Invalidate(Node root, ScenePhase phase, Exception cause)
        {
            var affected = Dependents(root);
            var origin = FailureFor(root, root, phase, cause);
            foreach (var node in affected)
            {
                // Share the source across the chain. Materialize full paths only at
                // acquisition boundaries to avoid quadratic storage on deep graphs.
                if (node.Activation != null) node.Activation.Loss ??= origin;
                // A later dependency loss must not replace the retry identity of a
                // scene that is already isolated for its own incomplete cleanup.
                if (node == root || !node.Isolated) node.LastFailure = origin;
                _blocked.Add(node);
                Unpublish(node);
                Mark(node);
                if (node.Work is { Phase: ScenePhase.Starting } op)
                    _effects.Enqueue(() => SignalCancellation(op.Source, op.InstanceId, op.Phase));
                // A slow parent still owns the right to finish cleanup first. Gameplay on
                // an invalid dependency must stop immediately, even while that right is held.
                else if (node.Phase == ScenePhase.Active && !node.Missing && node.Lifetime is { } lifetime)
                    _effects.Enqueue(() => SignalCancellation(lifetime, node.Id, ScenePhase.Active));
                if (node.Pending.Count == 0 && node.Leases.Count == 0) continue;
                var error = node == root ? origin : FailureFor(node, root, phase, cause);
                node.LastFailure = error;
                foreach (var request in node.Pending.ToArray()) Cancel(request, error);
                foreach (var lease in node.Leases.ToArray())
                {
                    lease.Loss = error;
                    Return(lease);
                }
            }
        }

        private void ForgetMissing(Node node)
        {
            EndActivation(node);
            var lifetime = node.Lifetime;
            if (lifetime != null)
            {
                node.Lifetime = null;
                _effects.Enqueue(() => CancelLifetime(lifetime, node.Id, node.Phase));
            }
            node.Instance = null;
            node.Phase = ScenePhase.Absent;
            EndUnload(node);
            Finish(node.StopOwner);
            node.StopOwner = null;
            Mark(node);
        }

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
