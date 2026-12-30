using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph.Navigation
{
    public sealed partial class NavigationHost
    {
        /// <summary>遷移の結果を確定し、必要な復旧や停止を次の操作として直列に処理する。</summary>
        private async Task DriveAsync(Change first)
        {
            List<(Change Op, NavigationResult Result)>? prior = null;
            NavigationResult result;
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
                    result = new NavigationResult(outcome, op.Id, Stamp, op.Error);
                    if (_closed || (!_stopping && Top?.Invalid == null && _current?.Invalid == null))
                    {
                        _active = null;
                        break;
                    }

                    (prior ??= new()).Add((op, result));
                    var action = _stopping ? NavigationAction.Shutdown : NavigationAction.Recover;
                    Enter(op = new Change(action, default));
                }
            }
            if (prior != null)
                foreach (var item in prior) CompleteChange(item.Op, item.Result);
            CompleteChange(op, result);
            if (_closed) _retired.TrySetResult(true);
        }

        /// <summary>復旧や停止も終えてから、モーダルへの回答と遷移の結果を呼び出し側へ返す。</summary>
        private static void CompleteChange(Change op, NavigationResult result)
        {
            op.Abort.Dispose();
            if (op.Replies != null)
                foreach (var reply in op.Replies) reply.Ticket.Complete(reply.End, reply.Value);
            op.Done.TrySetResult(result);
        }

        /// <summary>モーダルが失効した理由を遷移の結果に変換する。</summary>
        private static NavigationStatus Cause(ModalEnd cause) =>
            cause == ModalEnd.OwnerEnded ? NavigationStatus.OwnerEnded : NavigationStatus.DependencyLost;

        /// <summary>中断、所有者の終了、依存の喪失などを区別して失敗理由を決める。</summary>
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

        /// <summary>要求の有効性を確認し、復旧、再計画、モーダルの終了、画面の表示に振り分ける。</summary>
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

            var (status, entry) = ResolveTarget(op);
            if (entry == null) return status;
            return await ShowAsync(op, entry);
        }

        /// <summary>要求に応じて履歴を復元するか、新しい項目を用意する。表示の変更が不要なときは結果だけを返す。</summary>
        private (NavigationStatus Status, Entry? Entry) ResolveTarget(Change op)
        {
            switch (op.Action)
            {
                case NavigationAction.Reset:
                case NavigationAction.SelectTab:
                    if (string.IsNullOrWhiteSpace(op.Tab) || op.Target?.IsRoot != true || !Map.Contains(op.Target))
                        return (NavigationStatus.InvalidRoute, null);
                    if (op.Action == NavigationAction.SelectTab && _tabs.TryGetValue(op.Tab!, out var previous))
                    {
                        if (_tab == op.Tab) return (NavigationStatus.Success, null);
                        return (NavigationStatus.Success, previous[previous.Count - 1]);
                    }
                    break;
                case NavigationAction.Back:
                    return ResolveBackTarget(op);
                case NavigationAction.Present:
                    if (op.Target?.IsModal != true || op.Owner == null || op.Owner.RuntimeId != _runtime.RuntimeId)
                        return (NavigationStatus.InvalidRoute, null);
                    if (!op.Owner.IsOpen) return (NavigationStatus.OwnerEnded, null);
                    break;
                default:
                    if (_current == null || op.Target == null || !Map.Contains(op.Target) || op.Target.IsModal ||
                        !_router.Allows(_current.Entry.Screen, op.Target))
                        return (NavigationStatus.InvalidRoute, null);
                    break;
            }

            if (op.Target == null || !Map.Contains(op.Target)) return (NavigationStatus.InvalidRoute, null);
            var inherited = op.Action == NavigationAction.Reset || op.Action == NavigationAction.SelectTab
                ? null : Top?.Entry.Values;
            var id = ++_nextEntry;
            var values = SessionValues.Select(op.Target, op.Sessions, inherited);
            return (NavigationStatus.Success, new Entry(id, op.Target, op.Value, values));
        }

        /// <summary>戻り値の契約を照合し、ルーターが選んだ添字が履歴内の有効な戻り先か確かめる。</summary>
        private (NavigationStatus Status, Entry? Entry) ResolveBackTarget(Change op)
        {
            if (_current?.Entry.Screen.Accepts(op.Value) == false) return (NavigationStatus.InvalidRoute, null);
            if (!_tabs.TryGetValue(_tab, out var items) || items.Count < 2)
                return (NavigationStatus.Unhandled, null);

            var history = Array.AsReadOnly(items.Select(entry => entry.Screen).ToArray());
            var index = _router.BackIndex(history, op.BackSteps);
            if (index == -1) return (NavigationStatus.Unhandled, null);
            if (index < 0 || index >= items.Count - 1 || !Map.IsBackTarget(items[index].Screen))
                return (NavigationStatus.InvalidRoute, null);
            return (NavigationStatus.Success, items[index]);
        }

        /// <summary>遷移先を準備し、ガードと演出を通過したら履歴を確定する。確定前の失敗時は以前の表示を復元する。</summary>
        private async Task<NavigationStatus> ShowAsync(Change op, Entry entry)
        {
            var screen = entry.Screen;
            op.Destination = screen.Id;
            var old = Top;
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
                CommitScreen(op, candidate, run.Previous, path, departed);
            }
            catch (Exception failure)
            {
                lock (_gate) _candidate = null;
                await run.RollbackAsync();
                if (failure is BudgetFailure && !_emergency) return NavigationStatus.BudgetExceeded;
                throw;
            }
            finally { run.Finish(); }

            await FinishScreenAsync(op, screen, departed);
            return NavigationStatus.Success;
        }

        /// <summary>アプリ側の有効化処理をロックの外で呼び、戻った時点で所有者の有効性を再確認して入力先を切り替える。</summary>
        private void CommitScreen(Change op, Slot candidate, Slot? previous, List<Entry>? path, List<Slot> departed)
        {
            EnsureCommit(op, candidate, previous);
            Activate(op, candidate);
            lock (_gate)
            {
                EnsureCommit(op, candidate, previous);
                MarkConsumed(candidate);
                candidate.Entry.State = candidate.State;
                if (candidate.Entry.Screen.IsModal)
                    _modals.Add(candidate);
                else
                    ReplaceScreen(op, candidate, path, departed);

                _candidate = null;
                _input = candidate;
                op.Committed = true;
            }
        }

        /// <summary>通常画面の履歴を確定する。離脱後の書き込みが履歴を変えないよう、現在の状態を複製する。</summary>
        private void ReplaceScreen(Change op, Slot candidate, List<Entry>? path, List<Slot> departed)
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
                _current.Entry.State = new Dictionary<string, object?>(_current.State);
                departed.Add(_current);
            }

            CommitPath(op, candidate.Entry, path);
            _current = candidate;
            _revision++;
        }

        /// <summary>確定後に旧画面を解放し、先読みを更新する。再計画の失敗時は新しい画面を残し、古い先読みを破棄する。</summary>
        private async Task FinishScreenAsync(Change op, ScreenDefinition screen, List<Slot> departed)
        {
            if (_emergency)
            {
                lock (_gate) _emergency = false;
                try { _emergencyDisplay?.Invoke(false); }
                catch (Exception error) { Emergency(op, error); }
            }
            if (!screen.IsModal && departed.Count != 0)
            {
                try { await RetainAdjacentAsync(op, screen); }
                catch (Exception error) { Log(op, NavigationStatus.Failed, error); }
            }
            foreach (var slot in departed) await RetireAsync(op, slot);
            if (screen.IsModal) return;

            try { await ReplanAsync(op, _limits, _strategy); }
            catch (Exception error)
            {
                Log(op, NavigationStatus.Failed, error, NavigationEventKind.Diagnostic, "Preload");
                await DropPreloadsAsync(op);
            }
        }

        /// <summary>確定前にキャンセルと新旧の画面の有効性を確認する。</summary>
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

        /// <summary>入力先を一時的に空にし、次の画面へ引き継げない処理を停止する。</summary>
        private void Suspend(Change op, Slot? old, Slot? next)
        {
            lock (_gate) _input = null;
            if (old != null) Deactivate(op, old, next);
            old?.View?.SetInput(false);
        }

        /// <summary>待機対象を記録しながら、アプリ側の演出を非同期で実行する。</summary>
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

        /// <summary>開閉する画面の演出を追跡し、期限を超えた処理が触れるビューを保護する。</summary>
        private async Task AnimateAsync(Change op, Slot? closing, Slot? opening)
        {
            var slot = opening ?? closing!;
            bool enter = opening != null;
            Stage(op, enter ? NavigationStage.Opening : NavigationStage.Closing, slot.Entry.Screen.Id);
            async Task Play()
            {
                var request = op.Abort.Token;
                request.ThrowIfCancellationRequested();
                if (enter)
                {
                    slot.View!.BeforeOpen();
                    slot.View.SetVisible(true);
                }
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
                    else
                    {
                        slot.View!.SetVisible(false);
                        slot.View.AfterClose();
                    }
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

        /// <summary>旧画面の入力を復元し、必要に応じて開く演出もやり直す。</summary>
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

        /// <summary>最前面のモーダルと回答先を照合し、閉じる演出を経て下の画面へ入力を戻す。</summary>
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

        /// <summary>遷移が終わってから呼び出し元へ返す回答または終了理由を登録する。</summary>
        private static void FinishModal(Change op, Slot slot, ModalEnd end, object? answer)
        {
            var terminal = slot.Invalid ?? end;
            (op.Replies ??= new()).Add((slot.Reply!, terminal, answer));
        }
    }
}
