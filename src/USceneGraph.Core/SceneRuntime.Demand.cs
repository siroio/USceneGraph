using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace USceneGraph
{
    public sealed partial class SceneRuntime
    {
        // A release only waits for the work that its own reduction in demand triggered.
        // One batch can fan out across a diamond and can finish before a sibling releases.
        private sealed class Cleanup
        {
            internal readonly SceneScope Scope;
            internal readonly TaskCompletionSource<bool>? Completion;
            internal readonly List<SceneOperationException> Failures = new();
            internal int Outstanding = 1;

            internal Cleanup(SceneScope scope, TaskCompletionSource<bool>? completion)
            {
                Scope = scope;
                Completion = completion;
                scope.Returning++;
            }
        }

        private sealed class CleanupPath
        {
            internal readonly Cleanup Batch;
            internal readonly SceneKey Key;
            internal readonly CleanupPath? Parent;

            internal CleanupPath(Cleanup batch, SceneKey key, CleanupPath? parent = null)
            {
                Batch = batch;
                Key = key;
                Parent = parent;
            }

            internal void Fail(SceneInstanceId id, ScenePhase phase, Exception cause)
            {
                var path = new Stack<SceneKey>();
                for (CleanupPath? step = this; step != null; step = step.Parent) path.Push(step.Key);
                Batch.Failures.Add(new SceneOperationException(id, phase, path, cause));
            }

            internal CleanupPath Retain()
            {
                Batch.Outstanding++;
                return this;
            }
        }

        private void Drop(Node node, SceneMode mode, SceneScope scope, TaskCompletionSource<bool>? completion)
        {
            var cause = new CleanupPath(new Cleanup(scope, completion), node.Id.Key);
            ChangeDemand(node, mode, SceneMode.None, cause);
            Finish(cause);
        }

        private void Finish(CleanupPath? cause)
        {
            if (cause == null || --cause.Batch.Outstanding > 0) return;
            var batch = cause.Batch;
            batch.Scope.Returning--;
            if (batch.Completion != null)
                _effects.Enqueue(() => CompleteCleanup(batch.Completion, batch.Failures));
            if (batch.Scope.Closing && !batch.Scope.Closed)
            {
                batch.Scope.Failures.AddRange(batch.Failures);
                _closing.Enqueue(batch.Scope);
            }
        }

        private static void CompleteCleanup(TaskCompletionSource<bool> completion, List<SceneOperationException> failures)
        {
            if (failures.Count == 0) completion.TrySetResult(true);
            else completion.TrySetException(new SceneCleanupException(failures));
        }

        private void ChangeDemand(Node node, SceneMode from, SceneMode to, CleanupPath? cause)
        {
            ApplyDemand(node, from, to, cause);
            Propagate(node, cause);
        }

        private void ApplyDemand(Node node, SceneMode from, SceneMode to, CleanupPath? cause)
        {
            var old = node.Target;
            if (from == SceneMode.Run) node.Runs--;
            if (from == SceneMode.Hold) node.Holds--;
            if (to == SceneMode.Run) node.Runs++;
            if (to == SceneMode.Hold) node.Holds++;
            Mark(node);

            var next = node.Target;
            if (next < old)
            {
                if (old == SceneMode.Run && node.Phase is ScenePhase.Starting or ScenePhase.Active)
                    node.StopOwner ??= cause?.Retain();
                if (next == SceneMode.None && node.Phase is ScenePhase.Loading or ScenePhase.Held
                        or ScenePhase.Starting or ScenePhase.Active or ScenePhase.Stopping)
                    node.UnloadOwner ??= cause?.Retain();
            }
            else if (next > old)
            {
                // A new claim can prevent planned cleanup, but cannot interrupt an issued operation.
                if (node.Phase != ScenePhase.Unloading)
                {
                    Finish(node.UnloadOwner);
                    node.UnloadOwner = null;
                }
                if (next == SceneMode.Run && node.Phase != ScenePhase.Stopping)
                {
                    Finish(node.StopOwner);
                    node.StopOwner = null;
                }
            }
        }

        private static SceneMode RequiredBy(Node node) => node.Phase switch
        {
            ScenePhase.Absent when node.Missing => SceneMode.None,
            ScenePhase.Quarantined when node.RetryPhase == ScenePhase.Stopping => SceneMode.Run,
            ScenePhase.Starting or ScenePhase.Active or ScenePhase.Stopping => SceneMode.Run,
            ScenePhase.Unloading or ScenePhase.Quarantined => SceneMode.Hold,
            ScenePhase.Held or ScenePhase.Loading when node.Target == SceneMode.None => SceneMode.Hold,
            _ => node.Target
        };

        // Independent loads may finish in either order. Remember direct grants at each
        // level so rollback can unwind completed work before cancelling reservations.
        private sealed class DependencyOrder
        {
            private readonly HashSet<Node> _pending;
            private readonly List<Node> _ready;

            internal DependencyOrder(Node[] dependencies)
            {
                _pending = new HashSet<Node>(dependencies);
                _ready = new List<Node>(dependencies.Length);
            }

            internal void Grant(Node child)
            {
                if (_pending.Remove(child)) _ready.Add(child);
            }

            internal IEnumerable<Node> Reverse(Node[] dependencies)
            {
                for (int i = _ready.Count - 1; i >= 0; --i) yield return _ready[i];
                if (_pending.Count == 0) yield break;
                foreach (var child in dependencies)
                    if (_pending.Contains(child)) yield return child;
            }
        }

        private static void RecordReady(Node parent, Node child)
        {
            if (child.Ready(SceneMode.Hold)) parent.HoldOrder?.Grant(child);
            if (child.Ready(SceneMode.Run)) parent.RunOrder?.Grant(child);
        }

        private static IEnumerable<Node> OrderDependencies(Node parent, SceneMode previous, SceneMode next)
        {
            var children = parent.Dependencies;
            if (children.Length < 2) return children;
            if (next > previous)
            {
                if (previous == SceneMode.None) parent.HoldOrder = new DependencyOrder(children);
                if (next == SceneMode.Run) parent.RunOrder = new DependencyOrder(children);
                foreach (var child in children) RecordReady(parent, child);
                return children;
            }

            var order = previous == SceneMode.Run ? parent.RunOrder : parent.HoldOrder;
            parent.RunOrder = null;
            if (next == SceneMode.None) parent.HoldOrder = null;
            return order!.Reverse(children);
        }

        // Visit only changed edges. A physical parent contributes exactly once, independent
        // of the number of external leases and of the number of paths to this parent.
        private readonly Queue<(Node Node, CleanupPath? Cause)> _propagation = new();

        private void Propagate(Node root, CleanupPath? cause)
        {
            _propagation.Enqueue((root, cause));
            while (_propagation.Count > 0)
            {
                var (parent, path) = _propagation.Dequeue();
                var next = RequiredBy(parent);
                var previous = parent.Forwarded;
                if (next == previous) continue;
                parent.Forwarded = next;
                foreach (var child in OrderDependencies(parent, previous, next))
                {
                    if (next == SceneMode.None) child.Parents.Remove(parent);
                    else if (previous == SceneMode.None) child.Parents.Add(parent);
                    var step = path == null ? null : new CleanupPath(path.Batch, child.Id.Key, path);
                    ApplyDemand(child, previous, next, step);
                    _propagation.Enqueue((child, step));
                }
            }
        }
    }
}
