using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph
{
    public sealed partial class SceneRuntime
    {
        private sealed class Operation
        {
            internal readonly long Id;
            internal readonly SceneInstanceId InstanceId;
            internal readonly ScenePhase Phase;
            internal readonly CancellationTokenSource Source = new();
            internal readonly SceneActivation? Activation;

            internal Operation(Node node, long id, ScenePhase phase)
            {
                Id = id;
                InstanceId = node.Id;
                Phase = phase;
                if (phase == ScenePhase.Starting)
                    Activation = new SceneActivation(node.Id, ++node.ActivationId);
            }
        }

        private void Begin(Node node, ScenePhase phase)
        {
            node.Phase = phase;
            var operation = node.Work = new Operation(node, ++_lastOperation, phase);
            _operations++;
            _effects.Enqueue(() => _ = InvokeAsync(node, operation));
        }

        private async Task InvokeAsync(Node node, Operation operation)
        {
            Exception? failure = null;
            ISceneInstance? loaded = null;
            var token = operation.Source.Token;
            try
            {
                switch (operation.Phase)
                {
                    case ScenePhase.Loading:
                        var request = new SceneLoadRequest(node.Definition, operation.InstanceId, operation.Id);
                        loaded = await _loader.LoadAsync(request, token)
                            ?? throw new InvalidOperationException("The loader returned no instance.");
                        loaded.Validate();
                        break;
                    case ScenePhase.Starting:
                        await node.Instance!.ActivateAsync(operation.Activation!, token);
                        break;
                    case ScenePhase.Stopping:
                        if (node.Lifetime != null) CancelLifetime(node.Lifetime);
                        await node.Instance!.DeactivateAsync(token);
                        break;
                    case ScenePhase.Unloading:
                        await node.Instance!.UnloadAsync(token);
                        break;
                }
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            Post(() => Complete(node, operation, loaded, failure));
        }

        private static void CancelLifetime(CancellationTokenSource source)
        {
            try { source.Cancel(); }
            catch (AggregateException) { /* Cancellation callbacks cannot stop retirement. */ }
            finally { source.Dispose(); }
        }

        private void Complete(Node node, Operation op, ISceneInstance? loaded, Exception? failure)
        {
            if (node.Work != op || node.Id != op.InstanceId) return;
            node.Work = null;
            _operations--;
            if (op.Phase == ScenePhase.Loading)
            {
                _loads--;
                node.Instance = loaded;
            }
            if (op.Phase == ScenePhase.Starting) node.Lifetime = op.Source;
            else op.Source.Dispose();
            if (op.Phase == ScenePhase.Stopping) node.Lifetime = null;

            if (failure != null)
            {
                foreach (var request in DependentRequests(node))
                    if (op.Phase != ScenePhase.Starting || request.Mode == SceneMode.Run)
                        Cancel(request, failure);
            }

            switch (op.Phase)
            {
                case ScenePhase.Loading:
                    node.Phase = loaded == null ? ScenePhase.Absent : ScenePhase.Held;
                    if (loaded == null) EndUnload(node);
                    break;
                case ScenePhase.Starting:
                    node.Phase = ScenePhase.Active;
                    if (failure != null || node.Target != SceneMode.Run) Begin(node, ScenePhase.Stopping);
                    break;
                case ScenePhase.Stopping:
                    node.Phase = failure == null ? ScenePhase.Held : ScenePhase.Quarantined;
                    Propagate(node, node.StopOwner);
                    Finish(node.StopOwner);
                    node.StopOwner = null;
                    break;
                case ScenePhase.Unloading:
                    node.Phase = failure == null ? ScenePhase.Absent : ScenePhase.Quarantined;
                    if (failure == null) node.Instance = null;
                    EndUnload(node);
                    break;
            }
            Mark(node);
            foreach (var parent in node.Parents) Mark(parent);
        }

        private void EndUnload(Node node)
        {
            Propagate(node, node.UnloadOwner);
            Finish(node.UnloadOwner);
            node.UnloadOwner = null;
        }

        private static IEnumerable<Request> DependentRequests(Node root)
        {
            var pending = new List<Request>();
            var seen = new HashSet<Node>();
            var stack = new Stack<Node>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                var node = stack.Pop();
                if (!seen.Add(node)) continue;
                pending.AddRange(node.Pending);
                foreach (var parent in node.Parents) stack.Push(parent);
            }
            return pending;
        }
    }
}
