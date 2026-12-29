using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph.Navigation
{
    public sealed partial class NavigationHost
    {
        private sealed class BudgetFailure : Exception { }

        /// <summary>Call once per frame on the runtime's owning thread when using update hooks.</summary>
        public void Tick(float deltaTime)
        {
            NodeLife[] nodes;
            lock (_gate) nodes = _ticks;
            foreach (var node in nodes) node.Tick(deltaTime);
            var overlay = _overlay;
            if (overlay == null) return;
            try { overlay.Update(deltaTime); _overlayFailed = false; }
            catch (Exception error)
            {
                if (_overlayFailed) return;
                _overlayFailed = true;
                UpdateFailed(overlay.GetType().Name, error);
            }
        }

        private TransitionRecipe Resolve(NavigationIntent intent)
        {
            var recipe = _resolveTransition?.Invoke(intent);
            if (recipe != null) return recipe;
            var order = intent.Route?.Order ?? TransitionOrder.Default;
            if (order == TransitionOrder.Default) order = intent.EnteringSession?.Order ?? TransitionOrder.Default;
            if (order == TransitionOrder.Default) order = _order;
            switch (order)
            {
                case TransitionOrder.Cross: return TransitionRecipe.Cross;
                case TransitionOrder.OutIn: return TransitionRecipe.OutIn;
                default: return _mode == TransitionMode.Parallel ? TransitionRecipe.Parallel : TransitionRecipe.Sequential;
            }
        }

        private sealed class TransitionRun
        {
            private readonly NavigationHost _host;
            private readonly Change _op;
            private readonly Slot _candidate;
            private readonly bool _rebuild, _modal;
            private bool _suspended, _closed;
            private Slot? _released;
            private ITransitionEffect? _effect;
            internal Slot? Previous { get; private set; }

            internal TransitionRun(NavigationHost host, Change op, Slot candidate, Slot? old, bool rebuild)
            {
                _host = host;
                _op = op;
                _candidate = candidate;
                Previous = old;
                _rebuild = rebuild;
                _modal = candidate.Entry.Screen.IsModal;
            }

            internal NavigationIntent Prepare()
            {
                _host.ReserveSessions(_candidate, _rebuild ? null : _modal ? Previous : _host._current);
                var entry = _candidate.Entry;
                var session = _candidate.Path.Count > _candidate.Sessions.Count
                    ? _candidate.Path[_candidate.Sessions.Count].Definition : null;
                Route? route = null;
                if (Previous != null && (_op.Action == NavigationAction.Push || _op.Action == NavigationAction.Replace))
                    foreach (var link in _host.Map.Exits(Previous.Entry.Screen))
                        if (link.To == entry.Screen) { route = link; break; }
                return new NavigationIntent(_op.Action, Previous?.Entry.Screen, entry.Screen, entry.Args,
                    _op.Confirmation.HasValue, session, route);
            }

            internal async Task PlayAsync(NavigationIntent intent)
            {
                var recipe = _host.Resolve(intent);
                // Never dismantle an underlying page to present a dialog, or discard a modal ticket
                // before a reset has committed. Emergency reset uses its own singleton-safe path.
                if (_rebuild || recipe.ReleaseBeforeLoad && (_modal || _host._modals.Count != 0))
                    recipe = TransitionRecipe.Sequential;
                if (!recipe.ReleaseBeforeLoad && !await _host.FitsAsync(_op, intent.To))
                    throw new BudgetFailure();
                if (recipe.ReleaseBeforeLoad && !_host.CanFitAfterRelease(Previous, intent.To))
                    throw new BudgetFailure();
                _host.EnsureCommit(_op, _candidate, _rebuild ? null : Previous);
                if (_host._mode != TransitionMode.Immediate && !_rebuild)
                {
                    _host._overlayFailed = false;
                    _host._overlay = _effect = _host._createEffect?.Invoke(intent);
                    if (_effect != null) { Suspend(); _effect.Begin(intent); }
                }

                foreach (var group in recipe.Groups)
                {
                    _host.EnsureCommit(_op, _candidate, _rebuild ? null : Previous);
                    if (group == TransitionStep.Release)
                    {
                        await ReleasePreviousAsync();
                        if (!await _host.FitsAsync(_op, intent.To)) throw new BudgetFailure();
                        continue;
                    }

                    bool Has(TransitionStep step) => (group & step) != 0;
                    if (Has(TransitionStep.Open | TransitionStep.Close)) Suspend();
                    var tasks = new List<Task>(4);
                    Exception? failure = null;
                    async Task Run(Func<Task> action)
                    {
                        try { await action(); }
                        catch (Exception error)
                        {
                            Interlocked.CompareExchange(ref failure, error, null);
                            Cancel(_op.Abort);
                            throw;
                        }
                    }
                    if (Has(TransitionStep.Cover) && _effect != null) tasks.Add(Run(() => OverlayAsync(true)));
                    if (Has(TransitionStep.Load)) tasks.Add(Run(LoadAsync));
                    if (Has(TransitionStep.Close) && Previous != null && !_modal)
                    {
                        _closed = true;
                        tasks.Add(Run(() => _host.AnimateAsync(_op, Previous, null)));
                    }
                    if (Has(TransitionStep.Open)) tasks.Add(Run(() => _host.AnimateAsync(_op, null, _candidate)));
                    if (Has(TransitionStep.Reveal) && _effect != null) tasks.Add(Run(() => OverlayAsync(false)));
                    if (tasks.Count > 1) _host.Stage(_op, NavigationStage.Animating, group.ToString());
                    try { await Task.WhenAll(tasks); }
                    catch
                    {
                        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure!).Throw();
                        throw;
                    }
                }
            }

            private void Suspend()
            {
                if (_suspended) return;
                _suspended = true;
                _host.Suspend(_op, Previous, _candidate);
            }

            private async Task OverlayAsync(bool cover)
            {
                var task = _host.EffectAsync(_op, cover ? "Cover" : "Reveal", () =>
                    cover ? _effect!.CoverAsync(_op.Abort.Token) : _effect!.RevealAsync(_op.Abort.Token));
                if (!await _host.WithinDeadline(task))
                {
                    _ = ObserveAsync(task);
                    throw new TimeoutException("Transition overlay exceeded its deadline.");
                }
                await task;
            }

            private static async Task ObserveAsync(Task task)
            {
                try { await task; }
                catch (Exception) { /* Already reported by EffectAsync. */ }
            }

            internal void Finish()
            {
                if (_effect == null) return;
                _host._overlay = null;
                try { _effect.Finish(); }
                catch (Exception error) { _host.Log(_op, NavigationStatus.Failed, error); }
            }

            private async Task LoadAsync()
            {
                await _host.PrepareScopesAsync(_op, _candidate);
                if (_rebuild)
                {
                    _host.EnsureCommit(_op, _candidate, null);
                    await _host.ClearStackAsync(_op, ModalEnd.Dismissed);
                    Previous = null;
                    var screen = _candidate.Entry.Screen;
                    lock (_host._gate)
                        if (screen.SingleInstance && _host._quarantined.Any(s => s.Entry.Screen == screen))
                            throw new InvalidOperationException("Previous screen is still shutting down.");
                }
                _host.EnsureCommit(_op, _candidate, Previous);
                _host.CreateView(_op, _candidate);
            }

            private async Task ReleasePreviousAsync()
            {
                if (Previous == null) return;
                _released = Previous;
                Previous = null;
                lock (_host._gate)
                {
                    _released.Entry.State = new Dictionary<string, object?>(_released.State);
                    _host._current = null;
                }
                await _host.RetireAsync(_op, _released);
                if (_host._emergency) throw new InvalidOperationException("The previous view did not detach.");
            }

            internal async Task RollbackAsync()
            {
                if (_released == null || _host._stopping || _host._emergency)
                {
                    await _host.RetireAsync(_op, _candidate);
                    if (_suspended && !_host._emergency) await _host.RestoreAsync(_op, Previous, _closed);
                    return;
                }

                // The old view no longer exists. Recreate it from the unchanged entry on a fresh token,
                // keeping the common session leases but dropping failed candidate-only resources first.
                var recovery = new Change(NavigationAction.Recover, _host._scope.Lifetime) { Id = _op.Id };
                Slot? replacement = null;
                try
                {
                    var entry = _released.Entry;
                    replacement = new Slot(entry, _host._scope.CreateChild("Restore-" + entry.Id), null, null);
                    lock (_host._gate) _host._candidate = replacement;
                    _host.ReserveSessions(replacement, _candidate);
                    await _host.RetireAsync(_op, _candidate);
                    lock (_host._gate)
                        if (entry.Screen.SingleInstance && _host._quarantined.Contains(_released))
                            throw new InvalidOperationException("The previous singleton is still shutting down.");
                    if (!await _host.FitsAsync(recovery, entry.Screen)) throw new BudgetFailure();
                    await _host.PrepareScopesAsync(recovery, replacement);
                    _host.CreateView(recovery, replacement);
                    await _host.AnimateAsync(recovery, null, replacement);
                    _host.EnsureCommit(recovery, replacement, null);
                    Activate(recovery, replacement);
                    lock (_host._gate)
                    {
                        _host.EnsureCommit(recovery, replacement, null);
                        _host._input = _host._current = replacement;
                        _host._candidate = null;
                    }
                }
                catch (Exception error)
                {
                    lock (_host._gate) _host._candidate = null;
                    await _host.RetireAsync(_op, _candidate);
                    if (replacement != null) await _host.RetireAsync(recovery, replacement);
                    if (!_host._stopping) _host.Emergency(_op, error);
                }
                finally { recovery.Abort.Dispose(); }
            }
        }
    }
}
