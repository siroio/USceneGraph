using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph
{
    public sealed partial class SceneRuntime
    {
        private sealed class Hook
        {
            internal volatile bool Running = true;
        }

        // Scope the restriction to this async call chain, never to unrelated world/UI work.
        private readonly AsyncLocal<Hook?> _hook = new();

        internal void EnsureOutsideHook()
        {
            if (_hook.Value?.Running == true)
                throw new InvalidOperationException("USG004: A lifecycle hook cannot wait on the scene runtime.");
        }

        private sealed class Operation
        {
            internal readonly long Id;
            private readonly long _start = Stopwatch.GetTimestamp();
            internal TimeSpan Elapsed => TimeSpan.FromSeconds(
                (Stopwatch.GetTimestamp() - _start) / (double)Stopwatch.Frequency);
            internal readonly SceneInstanceId InstanceId;
            internal readonly ScenePhase Phase;
            internal readonly CancellationTokenSource Source = new();
            internal readonly SceneActivation? Activation;
            internal Timer? Timer;
            internal TimeoutException? Timeout;
            internal Exception? StagingFailure;

            internal Operation(SceneRuntime runtime, Node node, long id, ScenePhase phase)
            {
                Id = id;
                InstanceId = node.Id;
                Phase = phase;
                if (phase == ScenePhase.Starting)
                    node.Activation = Activation = new SceneActivation(runtime, node.Id, ++node.ActivationId);
                else if (phase == ScenePhase.Stopping)
                    Activation = node.Activation;
            }
        }

        private void Begin(Node node, ScenePhase phase)
        {
            node.Phase = phase;
            if (phase == ScenePhase.Stopping) Unpublish(node);
            var operation = node.Work = new Operation(this, node, ++_lastOperation, phase);
            Trace(SceneEventKind.Begin, node.Id, phase, operation);
            _operations++;
            _effects.Enqueue(() => _ = InvokeAsync(node, operation));
        }

        private async Task InvokeAsync(Node node, Operation operation)
        {
            Exception? failure = null;
            ISceneInstance? loaded = null;
            Watch(node, operation);
            var token = operation.Source.Token;
            var marker = _hook.Value = new Hook();
            try
            {
                switch (operation.Phase)
                {
                    case ScenePhase.Loading:
                        var request = new SceneLoadRequest(node.Definition, operation.InstanceId, operation.Id);
                        loaded = await _loader.LoadAsync(request, token)
                            ?? throw new InvalidOperationException("The loader returned no instance.");
                        break;
                    case ScenePhase.Starting:
                        await node.Instance!.ActivateAsync(operation.Activation!, token);
                        ValidateExports(operation.Activation!);
                        break;
                    case ScenePhase.Stopping:
                        if (node.Lifetime != null) SignalCancellation(node.Lifetime, operation.InstanceId, operation.Phase);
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
            finally
            {
                marker.Running = false;
                _hook.Value = null;
            }
            Post(() =>
            {
                if (loaded == null || node.Missing || operation.Timeout != null)
                    Complete(node, operation, loaded, failure);
                else
                    _effects.Enqueue(() => ValidateLoaded(node, operation, loaded));
            });
        }

        // Re-enter the coordinator after native I/O before touching local objects. A loss
        // event can have arrived while the host was awaiting the native handle.
        private void ValidateLoaded(Node node, Operation op, ISceneInstance loaded)
        {
            Exception? failure = null;
            var marker = _hook.Value = new Hook();
            try { loaded.Validate(); }
            catch (Exception error) { failure = error; }
            finally
            {
                marker.Running = false;
                _hook.Value = null;
            }
            Post(() => Complete(node, op, loaded, failure));
        }

        private void SignalCancellation(CancellationTokenSource source, SceneInstanceId id, ScenePhase phase)
        {
            try { source.Cancel(); }
            catch (AggregateException error) { Trace(SceneEventKind.CallbackFailed, id, phase, error: error); }
        }

        private void CancelLifetime(CancellationTokenSource source, SceneInstanceId id, ScenePhase phase)
        {
            SignalCancellation(source, id, phase);
            source.Dispose();
        }

        private void Complete(Node node, Operation op, ISceneInstance? loaded, Exception? failure)
        {
            if (node.Work != op || node.Id != op.InstanceId) return;
            // A destruction event can win the queue even after validation has returned.
            if (op.StagingFailure != null && (failure == null || failure is OperationCanceledException))
                failure = op.StagingFailure;
            Trace(SceneEventKind.End, node.Id, op.Phase, op, error: failure);
            op.Timer?.Dispose();
            node.Work = null;
            _operations--;
            bool late = node.Phase == ScenePhase.Quarantined;
            if (op.Phase == ScenePhase.Loading)
            {
                _loads--;
                if (late) _stalledLoads--;
                node.Instance = loaded;
            }
            if (op.Phase == ScenePhase.Starting) node.Lifetime = op.Source;
            else op.Source.Dispose();
            if (op.Phase == ScenePhase.Stopping && failure == null)
            {
                node.Lifetime?.Dispose();
                node.Lifetime = null;
                EndActivation(node);
            }

            if (node.Missing)
            {
                ForgetMissing(node);
                return;
            }

            if (late)
            {
                CompleteLate(node, op, failure);
                return;
            }
            if (op.Timeout != null && (failure != null || op.Phase is ScenePhase.Loading or ScenePhase.Starting))
                failure = op.Timeout;
            if (failure != null)
            {
                if (op.Phase is ScenePhase.Stopping or ScenePhase.Unloading)
                {
                    Quarantine(node, op, failure);
                    return;
                }
                FailRequests(node, op.Phase, failure);
            }

            switch (op.Phase)
            {
                case ScenePhase.Loading:
                    node.Phase = loaded == null ? ScenePhase.Absent : ScenePhase.Held;
                    if (loaded == null) EndUnload(node);
                    break;
                case ScenePhase.Starting:
                    node.Phase = ScenePhase.Active;
                    if (failure != null || node.Target != SceneMode.Run || _blocked.Contains(node))
                        Begin(node, ScenePhase.Stopping);
                    else Publish(node);
                    break;
                case ScenePhase.Stopping:
                    node.Phase = ScenePhase.Held;
                    Propagate(node, node.StopOwner);
                    Finish(node.StopOwner);
                    node.StopOwner = null;
                    break;
                case ScenePhase.Unloading:
                    node.Phase = ScenePhase.Absent;
                    node.Instance = null;
                    EndUnload(node);
                    break;
            }
            Mark(node);
            foreach (var parent in node.Parents)
            {
                RecordReady(parent, node);
                Mark(parent);
            }
        }

        private void EndUnload(Node node)
        {
            // External loss can sever a dependency while its own parents are still
            // running. No caller returned that edge, so the runtime owns its cleanup.
            var cause = node.UnloadOwner ?? new CleanupPath(new Cleanup(Root, null), node.Id.Key);
            node.UnloadOwner = null;
            Propagate(node, cause);
            Finish(cause);
        }
    }
}
