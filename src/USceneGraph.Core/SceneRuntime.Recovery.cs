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
        public Task<bool> ReportUnloadedAsync(SceneInstanceId id)
        {
            var accepted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Post(() =>
            {
                if (id.RuntimeId != RuntimeId || !_nodes.TryGetValue(id.Key, out var node) ||
                    node.Id != id || node.Missing || node.Phase is ScenePhase.Absent or ScenePhase.Unloading)
                {
                    Trace(SceneEventKind.Ignored, id, ScenePhase.Absent);
                    accepted.TrySetResult(false);
                    return;
                }

                Trace(SceneEventKind.ExternalLoss, id, node.Phase);
                node.Missing = true;
                Invalidate(node, node.Phase, new InvalidOperationException("Physical instance was lost."));
                if (node.Work == null) ForgetMissing(node);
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

        private static List<Node> Dependents(Node root)
        {
            // Snapshot first. Cancelling a pending parent can remove an edge during traversal.
            var nodes = new List<Node> { root };
            var seen = new HashSet<Node> { root };
            for (int i = 0; i < nodes.Count; ++i)
                foreach (var parent in nodes[i].Parents)
                    if (seen.Add(parent)) nodes.Add(parent);
            return nodes;
        }

        private static SceneOperationException FailureFor(Node subject, Node root, ScenePhase phase, Exception cause)
        {
            var path = GraphPath.Find(subject, root, n => n.Dependencies)!;
            return new SceneOperationException(root.Id, phase, path.Select(n => n.Id.Key), cause);
        }

        private void FailRequests(Node root, ScenePhase phase, Exception cause)
        {
            root.LastFailure = FailureFor(root, root, phase, cause);
            foreach (var node in Dependents(root))
            {
                foreach (var request in node.Pending.ToArray())
                {
                    if (phase == ScenePhase.Starting && request.Mode == SceneMode.Hold) continue;
                    var error = FailureFor(node, root, phase, cause);
                    node.LastFailure = error;
                    Cancel(request, error);
                }
            }
        }

        private void Invalidate(Node root, ScenePhase phase, Exception cause)
        {
            var affected = Dependents(root);
            foreach (var node in affected)
            {
                _blocked.Add(node);
                Unpublish(node);
                Mark(node);
                if (node.Work is { Phase: ScenePhase.Starting } op)
                    _effects.Enqueue(() => SignalCancellation(op.Source, op.InstanceId, op.Phase));
                // A slow parent still owns the right to finish cleanup first. Gameplay on
                // an invalid dependency must stop immediately, even while that right is held.
                else if (node.Phase == ScenePhase.Active && !node.Missing && node.Lifetime is { } lifetime)
                    _effects.Enqueue(() => SignalCancellation(lifetime, node.Id, ScenePhase.Active));
                if (node != root && node.Pending.Count == 0 && node.Leases.Count == 0) continue;
                var error = FailureFor(node, root, phase, cause);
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
