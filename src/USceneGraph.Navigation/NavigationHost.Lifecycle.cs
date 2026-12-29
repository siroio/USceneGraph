using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph.Navigation
{
    public sealed partial class NavigationHost
    {
        public event Action<NavigationEvent>? Transition;
        public event Action<NodeEvent>? Lifecycle;
        private NodeLife[] _ticks = Array.Empty<NodeLife>();

        private static void Publish<T>(Action<T>? handlers, T item)
        {
            if (handlers == null) return;
            foreach (Action<T> callback in handlers.GetInvocationList())
            {
                try { callback(item); }
                catch (Exception) { /* Diagnostics must not affect control flow or other observers. */ }
            }
        }

        private void Notify(Change op, NavigationEventKind kind, NavigationStatus? status = null) =>
            Publish(Transition, new NavigationEvent(kind, op.Id, op.Action, op.Stage, op.Destination, status,
                op.Watch.Elapsed, op.Error?.GetType().Name));

        private sealed class NodeLife
        {
            private readonly NavigationHost _host;
            internal readonly NodeContext Context;
            private NavigationNode Node => Context.Node;
            private CancellationTokenSource? _standby, _load, _init, _active;
            private bool _ticking, _updateFailed;

            internal NodeLife(NavigationHost host, NodeContext context)
            {
                _host = host;
                Context = context;
            }

            private void Begin(Change op, NodePhase phase) =>
                Publish(_host.Lifecycle, new NodeEvent(op.Id, Context, phase, true, null, TimeSpan.Zero));

            private void End(Change op, NodePhase phase, Exception? failure, TimeSpan time)
            {
                var outcome = failure == null ? NavigationStatus.Success :
                    failure is OperationCanceledException ? NavigationStatus.Cancelled : NavigationStatus.Failed;
                Publish(_host.Lifecycle, new NodeEvent(op.Id, Context, phase, false, outcome, time));
            }

            private void Invoke(Change op, NodePhase phase, Action action, bool cleanup = false)
            {
                var watch = Stopwatch.StartNew();
                Begin(op, phase);
                Exception? failure = null;
                try { action(); }
                catch (Exception error)
                {
                    failure = error;
                    if (!cleanup) throw;
                    _host.Log(op, NavigationStatus.Failed, error);
                }
                finally { End(op, phase, failure, watch.Elapsed); }
            }

            private async Task InvokeAsync(Change op, NodePhase phase, Func<Task> action)
            {
                var watch = Stopwatch.StartNew();
                Begin(op, phase);
                Exception? failure = null;
                try { await action(); }
                catch (Exception error)
                {
                    failure = error;
                    if (phase != NodePhase.Unload) throw;
                    _host.Log(op, NavigationStatus.Failed, error);
                }
                finally { End(op, phase, failure, watch.Elapsed); }
            }

            private CancellationTokenSource NewLifetime() =>
                CancellationTokenSource.CreateLinkedTokenSource(Context.Scope.Lifetime);

            private static bool Stop(ref CancellationTokenSource? field)
            {
                var current = field;
                if (current == null) return false;
                field = null;
                Cancel(current);
                current.Dispose();
                return true;
            }

            internal async Task StartAsync(Change op)
            {
                op.Abort.Token.ThrowIfCancellationRequested();
                _standby = NewLifetime();
                Invoke(op, NodePhase.Standby, () => Node.Standby(Context, _standby.Token));
                op.Abort.Token.ThrowIfCancellationRequested();
                _load = NewLifetime();
                using (op.Abort.Token.Register(() => Cancel(_load)))
                    await InvokeAsync(op, NodePhase.Load, () => Node.LoadAsync(_load.Token));
                op.Abort.Token.ThrowIfCancellationRequested();
                _init = NewLifetime();
                using (op.Abort.Token.Register(() => Cancel(_init)))
                    await InvokeAsync(op, NodePhase.Initialize, () => Node.InitializeAsync(_init.Token));
                op.Abort.Token.ThrowIfCancellationRequested();
                lock (_host._gate)
                {
                    _host._ticks = _host._ticks.Append(this).ToArray();
                    _ticking = true;
                }
            }

            internal void Activate(Change op)
            {
                if (_active != null) return;
                _active = NewLifetime();
                Invoke(op, NodePhase.Activate, () => Node.Activate(_active.Token));
            }

            internal void Tick(float deltaTime)
            {
                if (!_ticking || !Context.Scope.IsOpen) return;
                try
                {
                    Node.UpdateAlways(deltaTime);
                    if (_ticking && _active?.IsCancellationRequested == false) Node.Update(deltaTime);
                    _updateFailed = false;
                }
                catch (Exception error)
                {
                    // Report once per continuous failure without flooding history every frame.
                    if (_updateFailed) return;
                    _updateFailed = true;
                    _host.UpdateFailed(Context.Id, error);
                }
            }

            internal void Deactivate(Change op)
            {
                if (Stop(ref _active)) Invoke(op, NodePhase.Deactivate, Node.Deactivate, true);
            }

            internal void StopTicking()
            {
                lock (_host._gate)
                {
                    if (_ticking) _host._ticks = _host._ticks.Where(node => node != this).ToArray();
                    _ticking = false;
                }
            }

            internal async Task ReleaseAsync(Change op)
            {
                StopTicking();
                Deactivate(op);
                if (Stop(ref _init)) Invoke(op, NodePhase.Terminate, Node.Terminate, true);
                if (Stop(ref _load)) await InvokeAsync(op, NodePhase.Unload, Node.UnloadAsync);
                if (Stop(ref _standby)) Invoke(op, NodePhase.Release, Node.Release, true);
            }
        }

        private NodeLife CreateLife(Change op, Slot slot, SharedSession? session, Func<NavigationNode> factory)
        {
            var definition = session?.Definition;
            var node = factory() ?? throw new InvalidOperationException("Null lifecycle node.");
            var parent = slot.Sessions.LastOrDefault(s => s.Life != null)?.Life?.Context;
            var args = definition == null ? slot.Entry.Args : definition.Argument(slot.Entry.Values, slot.Entry.Args);
            var context = new NodeContext(definition?.Id ?? slot.Entry.Screen.Id, session != null, this,
                session?.Scope ?? slot.Scope, (session?.Leases ?? slot.Leases).AsReadOnly(), parent, node, args,
                op.Action == NavigationAction.Back ? op.Value : null);
            if (session == null) context.Resource = slot.Resource?.Data;
            return new NodeLife(this, context);
        }

        private async Task StartLifeAsync(Change op, Slot slot, NodeLife life)
        {
            Stage(op, NavigationStage.Preparing, life.Context.Id);
            slot.Effect = life.StartAsync(op);
            if (!await WithinDeadline(slot.Effect))
            {
                Cancel(op.Abort);
                throw new TimeoutException("Lifecycle hook exceeded its deadline: " + life.Context.Id);
            }
            await slot.Effect;
        }

        private static void Activate(Change op, Slot? slot)
        {
            if (slot == null) return;
            foreach (var section in slot.Sessions) section.Life?.Activate(op);
            if (slot.InputLifetime == null)
            {
                slot.InputLifetime = CancellationTokenSource.CreateLinkedTokenSource(slot.Scope.Lifetime);
                slot.Context!.ActiveToken = slot.InputLifetime.Token;
            }
            slot.Life?.Activate(op);
            slot.View!.SetInput(true);
        }

        private static void Deactivate(Change op, Slot slot, Slot? retain)
        {
            var input = slot.InputLifetime;
            slot.InputLifetime = null;
            Cancel(input);
            input?.Dispose();
            slot.Life?.Deactivate(op);
            for (int i = slot.Sessions.Count - 1; i >= 0; i--)
            {
                var session = slot.Sessions[i];
                if (retain != null && i < retain.Sessions.Count && retain.Sessions[i] == session) break;
                session.Life?.Deactivate(op);
            }
        }
    }
}
