using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph.Navigation
{
    public sealed partial class NavigationHost
    {
        private sealed class SharedSession
        {
            internal readonly Session Definition;
            internal readonly SceneScope Scope;
            internal readonly object Key;
            internal readonly List<SceneLease> Leases = new();
            internal int References = 1;
            internal NodeLife? Life;
            internal bool Ready;
            internal SharedSession(Session definition, SceneScope scope, object key)
            {
                Definition = definition;
                Scope = scope;
                Key = key;
            }
        }

        private sealed class Slot
        {
            internal readonly Entry Entry;
            internal readonly SceneScope Scope;
            internal readonly SceneScope? Owner;
            internal readonly IReply? Reply;
            internal readonly List<SceneLease> Leases = new();
            internal readonly List<SharedSession> Sessions = new();
            internal readonly List<(Session Definition, object Key)> Path = new();
            internal readonly List<CancellationTokenRegistration> Listeners = new();
            internal readonly Dictionary<string, object?> State;
            internal Prepared? Resource;
            internal NavigationView? View;
            internal ScreenContext? Context;
            internal CancellationTokenSource? InputLifetime;
            internal NodeLife? Life;
            internal Task Effect = Task.CompletedTask;
            internal ModalEnd? Invalid;
            internal bool Retired;
            internal Slot(Entry entry, SceneScope scope, SceneScope? owner, IReply? reply)
            {
                Entry = entry;
                Scope = scope;
                Owner = owner;
                Reply = reply;
                State = new Dictionary<string, object?>(entry.State);
            }
            internal bool Valid => Invalid == null && Scope.IsOpen && Owner?.IsOpen != false &&
                Leases.All(l => l.IsValid);
        }

        private readonly HashSet<Slot> _quarantined = new();
        private TaskCompletionSource<bool>? _reclaimed;
        private readonly TaskCompletionSource<bool> _detached = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Wait for isolated hooks to finish. This does not block ordinary navigation.</summary>
        public Task WhenReclaimedAsync()
        {
            CheckWait();
            lock (_gate)
                if (_closed) return _detached.Task;
            return AwaitReclamationAsync();
        }

        private async Task AwaitReclamationAsync()
        {
            while (true)
            {
                Task slots;
                Task data;
                lock (_gate)
                {
                    slots = _reclaimed?.Task ?? Task.CompletedTask;
                    data = _drained?.Task ?? Task.CompletedTask;
                }
                if (slots.IsCompleted && data.IsCompleted) return;
                await Task.WhenAll(slots, data);
            }
        }

        private void Invalidate(Slot slot, ModalEnd cause)
        {
            Change? cleanup = null;
            CancellationTokenSource? cancel = null;
            lock (_gate)
            {
                if (slot.Retired || slot.Invalid.HasValue || _closed) return;
                int index = slot == _current ? 0 : _modals.IndexOf(slot);
                if (index < 0 && slot != _candidate) return;
                slot.Invalid = cause;
                if (index >= 0)
                    for (var i = index; i < _modals.Count; i++) _modals[i].Invalid ??= cause;
                if (_active == null) Enter(cleanup = new Change(NavigationAction.Recover, default));
                else if (!_active.Committed)
                {
                    _active.Invalid ??= cause;
                    cancel = _active.Abort;
                }
            }
            Cancel(cancel);
            if (cleanup != null) Dispatch(cleanup, true);
        }

        private void Listen(Slot slot, CancellationToken token, ModalEnd cause) =>
            slot.Listeners.Add(token.Register(() => Invalidate(slot, cause)));

        private async Task AcquireAsync(Slot slot, SceneScope scope, IEnumerable<SceneKey> scenes,
            List<SceneLease>? shared, Change op)
        {
            foreach (var key in scenes)
            {
                Stage(op, NavigationStage.Acquiring, key.Value);
                var lease = await scope.AcquireAsync(key, SceneMode.Run, "UI " + slot.Entry.Screen.Id, op.Abort.Token);
                slot.Leases.Add(lease);
                shared?.Add(lease);
                Listen(slot, lease.Lifetime, ModalEnd.DependencyLost);
            }
        }

        private void ReserveSessions(Slot slot, Slot? previous)
        {
            if (slot.Owner != null) Listen(slot, slot.Owner.Lifetime, ModalEnd.OwnerEnded);
            Listen(slot, slot.Scope.Lifetime, ModalEnd.DependencyLost);
            foreach (var session in slot.Entry.Screen.Ancestors())
            {
                var key = session.Key(session.Argument(slot.Entry.Values, slot.Entry.Args));
                int index = slot.Path.Count;
                slot.Path.Add((session, key));
                if (previous == null || index >= previous.Sessions.Count || index != slot.Sessions.Count) continue;
                var existing = previous.Sessions[index];
                if (!existing.Ready || existing.Definition != session || !Equals(existing.Key, key) ||
                    !existing.Scope.IsOpen || existing.Leases.Any(lease => !lease.IsValid)) continue;
                Interlocked.Increment(ref existing.References);
                slot.Sessions.Add(existing);
                foreach (var lease in existing.Leases)
                {
                    slot.Leases.Add(lease);
                    Listen(slot, lease.Lifetime, ModalEnd.DependencyLost);
                }
            }
        }

        private async Task PrepareScopesAsync(Change op, Slot slot)
        {
            using var priority = _beginLoading?.Invoke(NavigationLoad.Foreground);
            for (int i = slot.Sessions.Count; i < slot.Path.Count; i++)
            {
                op.Abort.Token.ThrowIfCancellationRequested();
                var (session, key) = slot.Path[i];
                var section = new SharedSession(session, _scope.CreateChild("Session-" + session.Id), key);
                slot.Sessions.Add(section);
                await AcquireAsync(slot, section.Scope, session.Scenes, section.Leases, op);
                if (session.Lifecycle != null)
                {
                    section.Life = CreateLife(op, slot, section, session.Lifecycle);
                    await StartLifeAsync(op, slot, section.Life);
                }
                section.Ready = true;
            }
            slot.Resource = Retain(slot.Entry.Screen, Interest.View);
            await AcquireAsync(slot, slot.Scope, slot.Entry.Screen.Scenes, null, op);
            if (slot.Resource != null)
            {
                Stage(op, NavigationStage.Preparing, slot.Entry.Screen.Id);
                await AwaitReadyAsync(slot.Resource, op.Abort.Token);
            }
            if (slot.Entry.Screen.Lifecycle != null)
            {
                slot.Life = CreateLife(op, slot, null, slot.Entry.Screen.Lifecycle);
                await StartLifeAsync(op, slot, slot.Life);
            }
            op.Abort.Token.ThrowIfCancellationRequested();
        }

        private void CreateView(Change op, Slot slot)
        {
            var screen = slot.Entry.Screen;
            Stage(op, NavigationStage.Preparing, screen.Id);
            var context = new ScreenContext(this, slot.Entry.Id, slot.Scope, slot.Leases.AsReadOnly(), slot.State,
                () => Invalidate(slot, ModalEnd.DependencyLost), op.Action == NavigationAction.Back ? op.Value : null)
                { Reply = slot.Reply, Resource = slot.Resource?.Data, Node = slot.Life?.Context ?? slot.Sessions.LastOrDefault(s => s.Life != null)?.Life?.Context };
            slot.Context = context;
            slot.View = screen.Create(context, slot.Entry.Args) ?? throw new InvalidOperationException("Null view.");
            slot.View.SetInput(false);
            slot.View.SetVisible(false);
        }

        private async Task<bool> WithinDeadline(Task work)
        {
            if (work.IsCompleted) return true;
            using var timer = new CancellationTokenSource();
            var delay = Task.Delay(_timeout, timer.Token);
            await Task.WhenAny(work, delay);
            timer.Cancel();
            return work.IsCompleted;
        }

        private async Task ReleaseAsync(Change op, Slot slot)
        {
            // An overdue effect may still be writing its detached view.
            try { await slot.Effect; }
            catch (Exception) { /* The effect outcome was reported by the transition. */ }
            if (slot.Life != null) await slot.Life.ReleaseAsync(op);
            try
            {
                if (slot.View != null) await slot.View.DisposeAsync();
            }
            catch (Exception error) { Log(op, NavigationStatus.Failed, error); }
            if (slot.Resource != null) await RelinquishAsync(slot.Resource, Interest.View);
            await ReleaseScopeAsync(op, slot.Scope);
            for (var index = slot.Sessions.Count - 1; index >= 0; index--)
            {
                var session = slot.Sessions[index];
                if (Interlocked.Decrement(ref session.References) == 0)
                {
                    if (session.Life != null) await session.Life.ReleaseAsync(op);
                    await ReleaseScopeAsync(op, session.Scope);
                }
            }
        }

        private async Task ReleaseScopeAsync(Change op, SceneScope scope)
        {
            try { await scope.DisposeAsync(); }
            catch (Exception error) { Log(op, NavigationStatus.Failed, error); }
        }

        private async Task RetireAsync(Change op, Slot slot)
        {
            lock (_gate)
            {
                if (slot.Retired) return;
                slot.Retired = true;
                if (_input == slot) _input = null;
            }
            foreach (var listener in slot.Listeners) listener.Dispose();
            Deactivate(op, slot, slot);
            slot.Life?.StopTicking();
            foreach (var session in slot.Sessions)
                if (Volatile.Read(ref session.References) == 1) session.Life?.StopTicking();
            Stage(op, NavigationStage.Releasing, slot.Entry.Screen.Id);
            if (slot.View != null)
            {
                try { slot.View.SetInput(false); }
                catch (Exception error) { Log(op, NavigationStatus.Failed, error); }
                try { slot.View.Detach(); }
                catch (Exception error) { Emergency(op, error); }
            }
            var release = ReleaseAsync(op, slot);
            if (slot.Effect.IsCompleted && await WithinDeadline(release))
            {
                await release;
                return;
            }
            lock (_gate)
            {
                _quarantined.Add(slot);
                _reclaimed ??= new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            Stage(op, NavigationStage.Quarantined, slot.Entry.Screen.Id);
            Log(op, NavigationStatus.Timeout);
            _ = FinishReleaseAsync(op, slot, release);
        }

        private async Task FinishReleaseAsync(Change op, Slot slot, Task release)
        {
            try { await release; }
            catch (Exception error) { Log(op, NavigationStatus.Failed, error); }
            TaskCompletionSource<bool>? signal;
            lock (_gate)
            {
                _quarantined.Remove(slot);
                if (_quarantined.Count != 0) return;
                signal = _reclaimed;
                _reclaimed = null;
            }
            signal?.TrySetResult(true);
        }

        private void Emergency(Change op, Exception error)
        {
            Slot? previous;
            lock (_gate)
            {
                previous = _input;
                _input = null;
                _emergency = true;
            }
            Log(op, NavigationStatus.Emergency, error);
            if (previous != null) Deactivate(op, previous, null);
            try { previous?.View?.SetInput(false); }
            catch (Exception secondary) { Log(op, NavigationStatus.Failed, secondary); }
            try { _emergencyDisplay?.Invoke(true); }
            catch (Exception secondary) { Log(op, NavigationStatus.Failed, secondary); }
        }
    }
}
