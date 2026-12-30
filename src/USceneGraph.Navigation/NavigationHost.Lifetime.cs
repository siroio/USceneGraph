using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph.Navigation
{
    public sealed partial class NavigationHost
    {
        /// <summary>複数の表示が同時に参照でき、最後の表示が離れた時点で解放するセッションの実体。</summary>
        private sealed class SharedSession
        {
            /// <summary>共有候補を照合するセッションの定義。</summary>
            internal readonly Session Definition;

            /// <summary>画面の切り替えをまたいでシーンを保持するスコープ。</summary>
            internal readonly SceneScope Scope;

            /// <summary>同じ定義でも異なる引数の実体を区別する共有キー。</summary>
            internal readonly object Key;

            /// <summary>このセッションが所有する実行用のシーン参照。</summary>
            internal readonly List<SceneLease> Leases = new();

            /// <summary>遷移中の候補を含む、この実体を使用している画面数。</summary>
            internal int References = 1;

            /// <summary>セッション固有のノードと開始済みのライフサイクル。</summary>
            internal NodeLife? Life;

            /// <summary>取得と初期化を終え、ほかの画面から再利用できるか。</summary>
            internal bool Ready;

            /// <summary>最初の画面に一件の参照を割り当てる。</summary>
            internal SharedSession(Session definition, SceneScope scope, object key)
            {
                Definition = definition;
                Scope = scope;
                Key = key;
            }
        }

        /// <summary>一回の表示に紐付くスコープ、ビュー、入力権。履歴だけが残るときには破棄する。</summary>
        private sealed class Slot
        {
            /// <summary>表示の再構築に使う履歴項目。</summary>
            internal readonly Entry Entry;

            /// <summary>この画面自身のシーンを保持するスコープ。</summary>
            internal readonly SceneScope Scope;

            /// <summary>モーダルを開いた側のスコープ。閉じるとモーダルも失効する。</summary>
            internal readonly SceneScope? Owner;

            /// <summary>モーダルの終了結果を通知する宛先。</summary>
            internal readonly IReply? Reply;

            /// <summary>画面が利用できる取得済みのシーン参照。</summary>
            internal readonly List<SceneLease> Leases = new();

            /// <summary>外側から内側の順に保持する親セッションの実体。</summary>
            internal readonly List<SharedSession> Sessions = new();

            /// <summary>遷移先が必要とするセッション定義と共有キーの組。</summary>
            internal readonly List<(Session Definition, object Key)> Path = new();

            /// <summary>スコープやシーンの失効を検出する登録。表示の終了時に解除する。</summary>
            internal readonly List<CancellationTokenRegistration> Listeners = new();

            /// <summary>表示中に更新できる状態。履歴に保存した状態から独立している。</summary>
            internal readonly Dictionary<string, object?> State;

            /// <summary>表示している間は解放しない準備済みデータ。</summary>
            internal Prepared? Resource;

            /// <summary>実際の表示と演出を担当するビュー。</summary>
            internal NavigationView? View;

            /// <summary>ビューへ渡すスコープ、状態、操作窓口。</summary>
            internal ScreenContext? Context;

            /// <summary>この表示が入力権を失った時点で終了するキャンセル元。</summary>
            internal CancellationTokenSource? InputLifetime;

            /// <summary>画面固有のノードと開始済みのライフサイクル。</summary>
            internal NodeLife? Life;

            /// <summary>表示を操作し得る最後のタスク。完了までビューを破棄しない。</summary>
            internal Task Effect = Task.CompletedTask;

            /// <summary>この表示を以後使えなくした最初の理由。</summary>
            internal ModalEnd? Invalid;

            /// <summary>表示の切り離しを既に開始したか。</summary>
            internal bool Retired;

            /// <summary>履歴の状態を複製し、表示の所有者と回答先を関連付ける。</summary>
            internal Slot(Entry entry, SceneScope scope, SceneScope? owner, IReply? reply)
            {
                Entry = entry;
                Scope = scope;
                Owner = owner;
                Reply = reply;
                State = new Dictionary<string, object?>(entry.State);
            }

            /// <summary>所有者と必要なシーン参照がすべて有効で、表示を継続できるか。</summary>
            internal bool Valid => Invalid == null && Scope.IsOpen && Owner?.IsOpen != false &&
                Leases.TrueForAll(static lease => lease.IsValid);
        }

        /// <summary>演出や解放が期限を超えたため、再利用せず完了を待っている表示。</summary>
        private readonly HashSet<Slot> _quarantined = new();

        /// <summary>切り離した表示をすべて回収した時点で待機元に通知する。</summary>
        private TaskCompletionSource<bool>? _reclaimed;

        /// <summary>ホスト停止後に残る回収処理の完了を通知する。</summary>
        private readonly TaskCompletionSource<bool> _detached = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>制限時間を超えて隔離された処理の後始末を待つ。通常の遷移は待機中も進行できる。</summary>
        /// <returns>切り離した画面と準備データの回収を待つタスク。</returns>
        public Task WhenReclaimedAsync()
        {
            CheckWait();
            lock (_gate)
                if (_closed) return _detached.Task;
            return AwaitReclamationAsync();
        }

        /// <summary>表示と準備データの回収を両方待つ。</summary>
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

        /// <summary>失効理由を一度だけ記録し、遷移の中断または表示の復旧へ進める。</summary>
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

        /// <summary>キャンセル通知に失効理由を対応付け、登録を表示の寿命に結び付ける。</summary>
        private void Listen(Slot slot, CancellationToken token, ModalEnd cause) =>
            slot.Listeners.Add(token.Register(() => Invalidate(slot, cause)));

        /// <summary>指定されたスコープでシーンを実行用に取得し、参照の失効を監視する。</summary>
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

        /// <summary>旧画面と共有できるセッションの参照を増やし、必要な実体を確保する。</summary>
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
                    !existing.Scope.IsOpen || !existing.Leases.TrueForAll(static lease => lease.IsValid)) continue;
                Interlocked.Increment(ref existing.References);
                slot.Sessions.Add(existing);
                foreach (var lease in existing.Leases)
                {
                    slot.Leases.Add(lease);
                    Listen(slot, lease.Lifetime, ModalEnd.DependencyLost);
                }
            }
        }

        /// <summary>親セッションから順にシーンとデータを揃え、画面の初期化まで行う。</summary>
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

        /// <summary>取得済みの参照と画面の状態からコンテキストとビューを作る。</summary>
        private void CreateView(Change op, Slot slot)
        {
            var screen = slot.Entry.Screen;
            Stage(op, NavigationStage.Preparing, screen.Id);
            var context = new ScreenContext(this, slot.Entry.Id, slot.Scope, slot.Leases.AsReadOnly(), slot.State,
                () => Invalidate(slot, ModalEnd.DependencyLost), op.Action == NavigationAction.Back ? op.Value : null)
            {
                Reply = slot.Reply,
                Resource = slot.Resource?.Data,
                Node = slot.Life?.Context ?? slot.Sessions.LastOrDefault(session => session.Life != null)?.Life?.Context
            };
            slot.Context = context;
            slot.View = screen.Create(context, slot.Entry.Args) ?? throw new InvalidOperationException("Null view.");
            slot.View.SetInput(false);
            slot.View.SetVisible(false);
        }

        /// <summary>作業自体を破棄せずに、設定した待ち時間内に完了したか返す。</summary>
        private async Task<bool> WithinDeadline(Task work)
        {
            if (work.IsCompleted) return true;
            using var timer = new CancellationTokenSource();
            var delay = Task.Delay(_timeout, timer.Token);
            await Task.WhenAny(work, delay);
            timer.Cancel();
            return work.IsCompleted;
        }

        /// <summary>遅れて完了する演出がビューに触れなくなるまで待ち、画面と最後の共有参照を順に解放する。</summary>
        /// <remarks>演出の失敗は遷移側で報告済みのため、ここでは成否にかかわらず解放を続ける。</remarks>
        private async Task ReleaseAsync(Change op, Slot slot)
        {
            try { await slot.Effect; }
            catch (Exception) { }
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

        /// <summary>スコープの終了時に発生した例外を遷移の診断に残す。</summary>
        private async Task ReleaseScopeAsync(Change op, SceneScope scope)
        {
            try { await scope.DisposeAsync(); }
            catch (Exception error) { Log(op, NavigationStatus.Failed, error); }
        }

        /// <summary>表示を一度だけ切り離す。期限を超えた解放は後から回収できるよう追跡する。</summary>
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

        /// <summary>切り離した表示の解放結果を記録し、残りがなければ回収の完了を通知する。</summary>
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

        /// <summary>通常表示を復旧できないときに原因を記録し、代替表示へ切り替える。</summary>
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
