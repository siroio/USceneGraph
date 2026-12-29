using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph.Navigation
{
    public sealed partial class NavigationHost
    {
        private async Task DriveAsync(Change first)
        {
            var completed = new List<(Change Op, NavigationResult Result)>();
            var op = first;
            while (true)
            {
                NavigationStatus outcome;
                var outer = _running.Value;
                _running.Value = op.Id;
                Notify(op, NavigationEventKind.Begin);
                try { outcome = await ExecuteAsync(op); }
                catch (Exception error)
                {
                    op.Error = error;
                    outcome = op.Committed ? NavigationStatus.Success : Failure(op, error);
                    if (op.Action == NavigationAction.Recover) Emergency(op, error);
                }
                try
                {
                    if (!op.Committed && op.Invalid.HasValue) outcome = Cause(op.Invalid.Value);
                    Notify(op, NavigationEventKind.End, outcome);
                }
                finally { _running.Value = outer; }
                lock (_gate)
                {
                    if (!op.Committed && op.Invalid.HasValue) outcome = Cause(op.Invalid.Value);
                    Log(op, outcome, op.Error, NavigationEventKind.End);
                    completed.Add((op, new NavigationResult(outcome, op.Id, Stamp, op.Error)));
                    if (_stopping && !_closed) Enter(op = new Change(NavigationAction.Shutdown, default));
                    else if (!_closed && (Top?.Invalid != null || _current?.Invalid != null))
                        Enter(op = new Change(NavigationAction.Recover, default));
                    else
                    {
                        _active = null;
                        break;
                    }
                }
            }
            // Publish outside the gate. A modal result continuation may start a new transition immediately.
            foreach (var item in completed)
            {
                item.Op.Abort.Dispose();
                foreach (var reply in item.Op.Replies) reply();
                item.Op.Done.TrySetResult(item.Result);
            }
            if (_closed) _retired.TrySetResult(true);
        }

        private static NavigationStatus Cause(ModalEnd cause) =>
            cause == ModalEnd.OwnerEnded ? NavigationStatus.OwnerEnded : NavigationStatus.DependencyLost;

        private NavigationStatus Failure(Change op, Exception error)
        {
            lock (_gate)
            {
                if (_emergency) return NavigationStatus.Emergency;
                if (op.Invalid.HasValue) return Cause(op.Invalid.Value);
            }
            return error is TimeoutException ? NavigationStatus.Timeout :
                error is OperationCanceledException ? NavigationStatus.Cancelled : NavigationStatus.Failed;
        }

        private async Task<NavigationStatus> ExecuteAsync(Change op)
        {
            if (op.Action == NavigationAction.Shutdown) return await ShutdownAsync(op);
            if (op.Action == NavigationAction.Recover) return await RecoverAsync(op);
            op.Abort.Token.ThrowIfCancellationRequested();
            if (op.Action == NavigationAction.Replan)
            {
                var limits = op.Value as ScenePreloadLimits ?? _limits;
                var strategy = op.Value is ScenePreloadLimits ? _strategy : (IPreloadStrategy?)op.Value;
                await ReplanAsync(op, limits, strategy);
                return NavigationStatus.Success;
            }
            if (_emergency && op.Action != NavigationAction.Reset) return NavigationStatus.Emergency;
            if (op.Confirmation.HasValue && !op.Confirmation.Value.Equals(Stamp)) return NavigationStatus.Stale;
            if (op.Source != null && (_modals.Count > 0 || _current?.Context != op.Source || _current.Entry.Screen != op.Target))
                return NavigationStatus.Stale;
            if (op.BackSteps > 1 && _modals.Count != 0) return NavigationStatus.Blocked;
            if (op.Action == NavigationAction.Resolve || (op.Action == NavigationAction.Back && _modals.Count > 0))
                return await CloseModalAsync(op);
            if (_modals.Count > 0 && op.Action != NavigationAction.Reset && op.Action != NavigationAction.Present)
                return NavigationStatus.Blocked;

            Entry? entry = null;
            switch (op.Action)
            {
                case NavigationAction.Reset:
                case NavigationAction.SelectTab:
                    if (string.IsNullOrWhiteSpace(op.Tab) || op.Target?.IsRoot != true || !Map.Contains(op.Target))
                        return NavigationStatus.InvalidRoute;
                    if (op.Action == NavigationAction.SelectTab && _tabs.TryGetValue(op.Tab!, out var previous))
                    {
                        if (_tab == op.Tab) return NavigationStatus.Success;
                        entry = previous[previous.Count - 1];
                    }
                    break;
                case NavigationAction.Back:
                    if (_current?.Entry.Screen.Accepts(op.Value) == false) return NavigationStatus.InvalidRoute;
                    if (!_tabs.TryGetValue(_tab, out var items) || items.Count < 2)
                        return NavigationStatus.Unhandled;
                    var index = _router.BackIndex(Array.AsReadOnly(items.Select(x => x.Screen).ToArray()), op.BackSteps);
                    if (index == -1) return NavigationStatus.Unhandled;
                    if (index < 0 || index >= items.Count - 1 || !Map.IsBackTarget(items[index].Screen))
                        return NavigationStatus.InvalidRoute;
                    entry = items[index];
                    break;
                case NavigationAction.Present:
                    if (op.Target?.IsModal != true || op.Owner == null || op.Owner.RuntimeId != _runtime.RuntimeId)
                        return NavigationStatus.InvalidRoute;
                    if (!op.Owner.IsOpen) return NavigationStatus.OwnerEnded;
                    break;
                default:
                    if (_current == null || op.Target == null || !Map.Contains(op.Target) || op.Target.IsModal ||
                        !_router.Allows(_current.Entry.Screen, op.Target))
                        return NavigationStatus.InvalidRoute;
                    break;
            }
            if (entry == null)
            {
                if (op.Target == null || !Map.Contains(op.Target)) return NavigationStatus.InvalidRoute;
                var inherited = op.Action == NavigationAction.Reset || op.Action == NavigationAction.SelectTab
                    ? null : Top?.Entry.Values;
                entry = new Entry(++_nextEntry, op.Target, op.Value, SessionValues.Select(op.Target, op.Sessions, inherited));
            }
            return await ShowAsync(op, entry);
        }

        private async Task<NavigationStatus> ShowAsync(Change op, Entry entry)
        {
            var screen = entry.Screen;
            op.Destination = screen.Id;
            var old = Top;
            bool modal = screen.IsModal;
            bool rebuild = _emergency && op.Action == NavigationAction.Reset;
            lock (_gate)
                if (screen.SingleInstance && (_quarantined.Any(s => s.Entry.Screen == screen) ||
                    !rebuild && (_current?.Entry.Screen == screen || _modals.Any(m => m.Entry.Screen == screen))))
                    return NavigationStatus.Blocked;

            var candidate = new Slot(entry, _scope.CreateChild(screen.Id + "-" + entry.Id), op.Owner, op.Reply);
            if (op.Reply != null) op.Reply.EntryId = entry.Id;
            lock (_gate) _candidate = candidate;
            var run = new TransitionRun(this, op, candidate, old, rebuild);
            var departed = new List<Slot>();
            try
            {
                var intent = run.Prepare();
                var decision = _guard?.Invoke(intent) ?? NavigationStatus.Success;
                if (decision != NavigationStatus.Success)
                {
                    lock (_gate) _candidate = null;
                    await RetireAsync(op, candidate);
                    return decision;
                }
                var path = PlanTree(op, entry);
                await run.PlayAsync(intent);
                old = run.Previous;
                EnsureCommit(op, candidate, old);
                Activate(op, candidate);
                lock (_gate)
                {
                    EnsureCommit(op, candidate, old);
                    MarkConsumed(candidate);
                    entry.State = candidate.State;
                    if (modal) _modals.Add(candidate);
                    else
                    {
                        if (op.Action == NavigationAction.Reset)
                        {
                            for (int i = _modals.Count - 1; i >= 0; i--)
                            {
                                var closing = _modals[i];
                                departed.Add(closing);
                                FinishModal(op, closing, ModalEnd.Dismissed, null);
                            }
                            _modals.Clear();
                            _tabs.Clear();
                        }
                        if (_current != null)
                        {
                            // Only values saved before departure belong to this entry. Ignore writes
                            // from a stale context or a delayed DisposeAsync after it has left.
                            _current.Entry.State = new Dictionary<string, object?>(_current.State);
                            departed.Add(_current);
                        }
                        CommitPath(op, entry, path);
                        _current = candidate;
                        _revision++;
                    }
                    _candidate = null;
                    _input = candidate;
                    op.Committed = true;
                }
            }
            catch (Exception failure)
            {
                lock (_gate) _candidate = null;
                await run.RollbackAsync();
                if (failure is BudgetFailure && !_emergency) return NavigationStatus.BudgetExceeded;
                throw;
            }
            finally { run.Finish(); }

            if (_emergency)
            {
                lock (_gate) _emergency = false;
                try { _emergencyDisplay?.Invoke(false); }
                catch (Exception error) { Emergency(op, error); }
            }
            if (!modal && departed.Count != 0)
            {
                try { await RetainAdjacentAsync(op, screen); }
                catch (Exception error) { Log(op, NavigationStatus.Failed, error); }
            }
            foreach (var slot in departed) await RetireAsync(op, slot);
            if (!modal)
            {
                try { await ReplanAsync(op, _limits, _strategy); }
                catch (Exception error)
                {
                    // The screen is already committed. A policy failure must never keep stale speculation.
                    Log(op, NavigationStatus.Failed, error, NavigationEventKind.Diagnostic, "Preload");
                    await DropPreloadsAsync(op);
                }
            }
            return NavigationStatus.Success;
        }

        private void EnsureCommit(Change op, Slot? next, Slot? old)
        {
            op.Abort.Token.ThrowIfCancellationRequested();
            if (next?.Valid == false || old?.Valid == false || !_scope.IsOpen)
            {
                var cause = next?.Owner?.IsOpen == false || old?.Owner?.IsOpen == false
                    ? ModalEnd.OwnerEnded : ModalEnd.DependencyLost;
                if (next?.Valid == false) Invalidate(next, cause);
                if (old?.Valid == false) Invalidate(old, cause);
                throw new OperationCanceledException();
            }
        }

        private void Suspend(Change op, Slot? old, Slot? next)
        {
            lock (_gate) _input = null;
            if (old != null) Deactivate(op, old, next);
            old?.View?.SetInput(false);
        }

        private async Task EffectAsync(Change op, string description, Func<Task> run)
        {
            Log(op, kind: NavigationEventKind.EffectBegin, target: description);
            try
            {
                await run();
                Log(op, NavigationStatus.Success, kind: NavigationEventKind.EffectEnd, target: description);
            }
            catch (Exception error)
            {
                Log(op, error is OperationCanceledException ? NavigationStatus.Cancelled : NavigationStatus.Failed,
                    error, NavigationEventKind.EffectEnd, description);
                throw;
            }
        }

        private async Task AnimateAsync(Change op, Slot? closing, Slot? opening)
        {
            var slot = opening ?? closing!;
            bool enter = opening != null;
            Stage(op, enter ? NavigationStage.Opening : NavigationStage.Closing, slot.Entry.Screen.Id);
            async Task Play()
            {
                var request = op.Abort.Token;
                request.ThrowIfCancellationRequested();
                if (enter) { slot.View!.BeforeOpen(); slot.View.SetVisible(true); }
                else slot.View!.BeforeClose();
                using var animation = Immediate(op) ? null :
                    CancellationTokenSource.CreateLinkedTokenSource(request);
                try
                {
                    if (animation != null)
                        await EffectAsync(op, (enter ? "Open " : "Close ") + slot.Entry.Screen.Id,
                            () => enter ? slot.View!.OpenAsync(animation.Token) : slot.View!.CloseAsync(animation.Token));
                    request.ThrowIfCancellationRequested();
                    if (enter) slot.View!.AfterOpen();
                    else { slot.View!.SetVisible(false); slot.View.AfterClose(); }
                }
                finally { Cancel(animation); }
            }
            slot.Effect = Play();
            if (!await WithinDeadline(slot.Effect))
            {
                Cancel(op.Abort);
                throw new TimeoutException("UI effect exceeded its deadline.");
            }
            await slot.Effect;
        }

        private async Task RestoreAsync(Change op, Slot? slot, bool reOpen)
        {
            if (slot == null || !slot.Valid || _stopping) return;
            try
            {
                if (reOpen)
                {
                    if (!slot.Effect.IsCompleted)
                    {
                        Invalidate(slot, ModalEnd.DependencyLost);
                        return;
                    }
                    Stage(op, NavigationStage.Restoring, slot.Entry.Screen.Id);
                    slot.View!.SetVisible(true);
                    using var stop = CancellationTokenSource.CreateLinkedTokenSource(slot.Scope.Lifetime);
                    try
                    {
                        slot.Effect = EffectAsync(op, "Restore " + slot.Entry.Screen.Id, () => slot.View.RestoreAsync(stop.Token));
                        if (!await WithinDeadline(slot.Effect))
                        {
                            Invalidate(slot, ModalEnd.DependencyLost);
                            return;
                        }
                        await slot.Effect;
                    }
                    finally { Cancel(stop); }
                }
                if (!slot.Valid) return;
                Activate(op, slot);
                lock (_gate) _input = slot;
            }
            catch (Exception error)
            {
                Deactivate(op, slot, null);
                try { slot.View?.SetInput(false); }
                catch (Exception secondary) { Log(op, NavigationStatus.Failed, secondary); }
                Emergency(op, error);
            }
        }

        private async Task<NavigationStatus> CloseModalAsync(Change op)
        {
            if (_modals.Count == 0) return NavigationStatus.Stale;
            var top = _modals[_modals.Count - 1];
            op.Destination = top.Entry.Screen.Id;
            var next = _modals.Count > 1 ? _modals[_modals.Count - 2] : _current;
            bool answered = op.Action == NavigationAction.Resolve;
            if (answered && (top.Reply != op.Reply || top.Entry.Id != op.Reply!.EntryId)) return NavigationStatus.Stale;
            if (!answered && !top.Entry.Screen.DismissOnBack) return NavigationStatus.Blocked;
            EnsureCommit(op, next, top);
            var run = new TransitionRun(this, op, next ?? top, top, false);
            try
            {
                await run.DismissAsync(next);
                EnsureCommit(op, next, top);
                Activate(op, next);
                lock (_gate)
                {
                    EnsureCommit(op, next, top);
                    _modals.RemoveAt(_modals.Count - 1);
                    _input = next;
                    op.Committed = true;
                    FinishModal(op, top, answered ? ModalEnd.Answered : ModalEnd.Dismissed, op.Value);
                }
            }
            catch
            {
                if (next != null) Deactivate(op, next, top);
                try { next?.View?.SetInput(false); }
                catch (Exception error) { Emergency(op, error); }
                if (!_emergency) await RestoreAsync(op, top, true);
                throw;
            }
            finally { run.Finish(); }
            await RetireAsync(op, top);
            return NavigationStatus.Success;
        }

        private static void FinishModal(Change op, Slot slot, ModalEnd end, object? answer)
        {
            var terminal = slot.Invalid ?? end;
            op.Replies.Add(() => slot.Reply!.Complete(terminal, answer));
        }
    }
}
