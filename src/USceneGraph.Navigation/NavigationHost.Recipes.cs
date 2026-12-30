using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph.Navigation
{
    public sealed partial class NavigationHost
    {
        /// <summary>先読みを手放しても遷移先のための予算が足りないことを表す。</summary>
        private sealed class BudgetFailure : Exception { }

        /// <summary>戻る入力を読み取り、画面、セッションと演出を更新する。ランタイムの所有スレッドから毎フレーム一度呼ぶ。</summary>
        /// <param name="deltaTime">前フレームからの経過秒数。</param>
        public void Tick(float deltaTime)
        {
            if (_backKey != null && !Lifetime.IsCancellationRequested)
            {
                try
                {
                    if (_backKey.WasPressed()) _ = BackAsync();
                    _backKeyFailed = false;
                }
                catch (Exception error)
                {
                    if (!_backKeyFailed) UpdateFailed(_backKey.GetType().Name, error);
                    _backKeyFailed = true;
                }
            }
            NodeLife[] nodes;
            lock (_gate) nodes = _ticks;
            foreach (var node in nodes) node.Tick(deltaTime);
            var overlay = _overlay;
            if (overlay == null) return;
            try
            {
                overlay.Update(deltaTime);
                _overlayFailed = false;
            }
            catch (Exception error)
            {
                if (_overlayFailed) return;
                _overlayFailed = true;
                UpdateFailed(overlay.GetType().Name, error);
            }
        }

        /// <summary>要求ごとの指定とホストの既定値から、実行する遷移手順を決める。</summary>
        private TransitionRecipe Resolve(Change op, NavigationIntent intent)
        {
            var transition = op.Transition?.Transition ?? _resolveTransition?.Invoke(intent);
            if (transition != null) return transition.Plan(intent) ??
                throw new InvalidOperationException("A transition must return a plan.");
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

        /// <summary>一回の演出の進捗と旧画面の状態を記憶し、途中で失敗した場合の復旧方法を決める。</summary>
        private sealed class TransitionRun
        {
            /// <summary>画面の所有権と履歴を管理する実行元。</summary>
            private readonly NavigationHost _host;

            /// <summary>実行中の遷移要求。</summary>
            private readonly Change _op;

            /// <summary>表示の確定または復旧まで保持する遷移先。</summary>
            private readonly Slot _candidate;

            /// <summary>緊急状態をリセットして画面を作り直す遷移か。</summary>
            private readonly bool _rebuild;

            /// <summary>遷移先が背後の画面を残すモーダルか。</summary>
            private readonly bool _modal;

            /// <summary>旧画面から入力権を取り上げたか。</summary>
            private bool _suspended;

            /// <summary>旧画面を再表示する際に開く演出が必要か。</summary>
            private bool _closed;

            /// <summary>並行処理の中止に伴う例外で、先に発生した失敗を上書きしないための記録。</summary>
            private Exception? _firstFailure;

            /// <summary>先に解放した旧画面。復旧時はその履歴から作り直す。</summary>
            private Slot? _released;

            /// <summary>今回の演出で画面全体を覆う処理。</summary>
            private ITransitionEffect? _effect;

            /// <summary>退場や復元の対象となる旧画面。</summary>
            internal Slot? Previous { get; private set; }

            /// <summary>遷移元、候補、再構築の有無を一回の実行に紐付ける。</summary>
            internal TransitionRun(NavigationHost host, Change op, Slot candidate, Slot? old, bool rebuild)
            {
                _host = host;
                _op = op;
                _candidate = candidate;
                Previous = old;
                _rebuild = rebuild;
                _modal = candidate.Entry.Screen.IsModal;
            }

            /// <summary>引き継ぐセッションを確保し、ガードと演出に渡す遷移情報を作る。</summary>
            internal NavigationIntent Prepare()
            {
                _host.ReserveSessions(_candidate, _rebuild ? null : _modal ? Previous : _host._current);
                var entry = _candidate.Entry;
                var session = _candidate.Path.Count > _candidate.Sessions.Count
                    ? _candidate.Path[_candidate.Sessions.Count].Definition : null;
                Route? route = null;
                if (Previous != null && (_op.Action == NavigationAction.Push || _op.Action == NavigationAction.Replace))
                    foreach (var link in _host.Map.Exits(Previous.Entry.Screen))
                        if (link.To == entry.Screen)
                        {
                            route = link;
                            break;
                        }
                return new NavigationIntent(_op.Action, Previous?.Entry.Screen, entry.Screen, entry.Args,
                    _op.Confirmation.HasValue, session, route, _op.BackSteps);
            }

            /// <summary>予算と手順を確認して表示を切り替える。モーダルの背後や未確定の回答先は先に解放しない。</summary>
            internal async Task PlayAsync(NavigationIntent intent)
            {
                var recipe = _host.Resolve(_op, intent);
                if (_rebuild) recipe = TransitionRecipe.Sequential;
                else if (recipe.ReleaseBeforeLoad && (_modal || _host._modals.Count != 0))
                    recipe = recipe.KeepPrevious();
                if (!recipe.ReleaseBeforeLoad && !await _host.FitsAsync(_op, intent.To))
                    throw new BudgetFailure();
                if (recipe.ReleaseBeforeLoad && !_host.CanFitAfterRelease(Previous, intent.To))
                    throw new BudgetFailure();
                _host.EnsureCommit(_op, _candidate, _rebuild ? null : Previous);
                if (!_host.Immediate(_op) && !_rebuild)
                {
                    _host._overlayFailed = false;
                    _host._overlay = _effect = _op.Transition?.Effect ?? _host._createEffect?.Invoke(intent);
                    if (_effect != null)
                    {
                        Suspend();
                        _effect.Begin(intent);
                    }
                }

                await PlayGroupsAsync(recipe, intent, false);
            }

            /// <summary>下の画面は読み込み済みのため、モーダルを閉じる際にはその画面の読み込みや解放を繰り返さない。</summary>
            internal async Task DismissAsync(Slot? next)
            {
                _suspended = true;
                _host.Suspend(_op, Previous, next);
                if (_op.Transition == null)
                {
                    await _host.AnimateAsync(_op, Previous, null);
                    return;
                }
                var intent = new NavigationIntent(_op.Action, Previous!.Entry.Screen, _candidate.Entry.Screen,
                    next?.Entry.Args, _op.Confirmation.HasValue, backSteps: _op.BackSteps);
                var recipe = _op.Transition.Transition == null ? TransitionRecipe.Sequential : _host.Resolve(_op, intent);
                if (!_host.Immediate(_op) && _op.Transition.Effect != null)
                {
                    _host._overlayFailed = false;
                    _host._overlay = _effect = _op.Transition.Effect;
                    _effect.Begin(intent);
                }
                await PlayGroupsAsync(recipe, intent, true);
            }

            /// <summary>同一グループの手順を並行実行し、全処理を待ってから次のグループへ進む。</summary>
            private async Task PlayGroupsAsync(TransitionRecipe recipe, NavigationIntent intent, bool dismiss)
            {
                for (int i = 0; i < recipe.Groups.Count; i++)
                {
                    var declared = recipe.Groups[i];
                    var group = dismiss ? declared & (TransitionStep.Cover | TransitionStep.Close | TransitionStep.Reveal)
                        : declared;
                    if (group == 0) continue;
                    _host.EnsureCommit(_op, _candidate, _rebuild ? null : Previous);
                    if (recipe.Hooks.Length != 0) await HooksAsync(recipe, intent, group, false);
                    if (group == TransitionStep.Release)
                    {
                        await ReleasePreviousAsync();
                        if (!await _host.FitsAsync(_op, intent.To)) throw new BudgetFailure();
                        if (recipe.Hooks.Length != 0) await HooksAsync(recipe, intent, group, true);
                        continue;
                    }

                    bool Has(TransitionStep step) => (group & step) != 0;
                    if (Has(TransitionStep.Open | TransitionStep.Close)) Suspend();
                    Task? first = null;
                    List<Task>? parallel = null;
                    void Schedule(Task step)
                    {
                        var task = step.IsCompletedSuccessfully ? step : ObserveStepAsync(step);
                        if (first == null) first = task;
                        else (parallel ??= new List<Task>(4) { first }).Add(task);
                    }

                    if (Has(TransitionStep.Cover) && _effect != null) Schedule(OverlayAsync(true));
                    if (Has(TransitionStep.Load)) Schedule(LoadAsync());
                    if (Has(TransitionStep.Close) && Previous != null && (dismiss || !_modal))
                    {
                        _closed = true;
                        Schedule(_host.AnimateAsync(_op, Previous, null));
                    }
                    if (Has(TransitionStep.Open)) Schedule(_host.AnimateAsync(_op, null, _candidate));
                    if (Has(TransitionStep.Reveal) && _effect != null) Schedule(OverlayAsync(false));
                    if (parallel != null)
                    {
                        _host.Stage(_op, NavigationStage.Animating, group.ToString());
                        try { await Task.WhenAll(parallel); }
                        catch
                        {
                            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(_firstFailure!).Throw();
                            throw;
                        }
                    }
                    else if (first != null) await first;
                    if (recipe.Hooks.Length != 0) await HooksAsync(recipe, intent, group, true);
                }
            }

            /// <summary>手順の失敗を先着順で記録し、同時に開始した他の手順にも中止を伝える。</summary>
            private async Task ObserveStepAsync(Task step)
            {
                try { await step; }
                catch (Exception error)
                {
                    Interlocked.CompareExchange(ref _firstFailure, error, null);
                    Cancel(_op.Abort);
                    throw;
                }
            }

            /// <summary>対象の手順に登録された開始前または完了後の処理を順番に呼ぶ。</summary>
            private async Task HooksAsync(TransitionRecipe recipe, NavigationIntent intent, TransitionStep group, bool after)
            {
                foreach (var hook in recipe.Hooks)
                {
                    if (hook.After != after || (hook.Step & group) == 0) continue;
                    _host.EnsureCommit(_op, _candidate, _rebuild ? null : Previous);
                    var label = (after ? "After " : "Before ") + hook.Step;
                    _host.Stage(_op, NavigationStage.Animating, label);
                    var task = _host.EffectAsync(_op, label, () => hook.Run(intent, _op.Abort.Token));
                    if (!await _host.WithinDeadline(task))
                    {
                        Cancel(_op.Abort);
                        _ = ObserveAsync(task);
                        throw new TimeoutException(label + " exceeded its deadline.");
                    }
                    await task;
                    _host.EnsureCommit(_op, _candidate, _rebuild ? null : Previous);
                }
            }

            /// <summary>初めて表示を切り替える時点で一度だけ旧画面の入力を止める。</summary>
            private void Suspend()
            {
                if (_suspended) return;
                _suspended = true;
                _host.Suspend(_op, Previous, _candidate);
            }

            /// <summary>画面を覆う演出または再び見せる演出を期限付きで行う。</summary>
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

            /// <summary>期限を超えた演出の例外を回収する。EffectAsync で報告した失敗は重複して記録しない。</summary>
            private static async Task ObserveAsync(Task task)
            {
                try { await task; }
                catch (Exception) { }
            }

            /// <summary>実行中の演出をホストのフレーム更新から外す。</summary>
            internal void Finish()
            {
                if (_effect == null) return;
                _host._overlay = null;
                try { _effect.Finish(); }
                catch (Exception error) { _host.Log(_op, NavigationStatus.Failed, error); }
            }

            /// <summary>候補のスコープと表示に必要なデータを準備する。</summary>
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

            /// <summary>確定前に旧画面を解放するため、再構築に使う状態を先に保存する。</summary>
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

            /// <summary>候補を破棄し、旧画面が解放済みなら保存した履歴と新しいキャンセル元で再生成する。</summary>
            internal async Task RollbackAsync()
            {
                if (_released == null || _host._stopping || _host._emergency)
                {
                    await _host.RetireAsync(_op, _candidate);
                    if (_suspended && !_host._emergency) await _host.RestoreAsync(_op, Previous, _closed);
                    return;
                }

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
