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
        /// <summary>遷移の開始や段階の変更、終了などを通知する。</summary>
        public event Action<NavigationEvent>? Transition;

        /// <summary>画面やセッションのライフサイクルの進行を通知する。</summary>
        public event Action<NodeEvent>? Lifecycle;

        /// <summary>フレームの途中で購読が変わっても列挙を続けられる更新対象の配列。</summary>
        private NodeLife[] _ticks = Array.Empty<NodeLife>();

        /// <summary>一つの購読先で発生した例外がほかの通知を止めないよう個別に呼び出す。</summary>
        private static void Publish<T>(Action<T>? handlers, T item)
        {
            if (handlers == null) return;
            foreach (Action<T> callback in handlers.GetInvocationList())
            {
                try { callback(item); }
                catch (Exception) { }
            }
        }

        /// <summary>現在の遷移段階と経過時間をイベントの購読先に伝える。</summary>
        private void Notify(Change op, NavigationEventKind kind, NavigationStatus? status = null) =>
            Publish(Transition, new NavigationEvent(kind, op.Id, op.Action, op.Stage, op.Destination, status,
                op.Elapsed, op.Error?.GetType().Name));

        /// <summary>画面またはセッションの一つのノードについて、開始済みの処理と対になる終了処理を管理する。</summary>
        private sealed class NodeLife
        {
            /// <summary>更新先の登録とライフサイクル通知を引き受けるホスト。</summary>
            private readonly NavigationHost _host;

            /// <summary>このノードが使えるスコープ、親ノード、引数、取得済みシーン。</summary>
            internal readonly NodeContext Context;

            /// <summary>ライフサイクルを呼び出す実体。</summary>
            private NavigationNode Node => Context.Node;

            /// <summary>待機の開始から最終解放までの寿命。</summary>
            private CancellationTokenSource? _standby;

            /// <summary>読み込みの開始からアンロードまでの寿命。</summary>
            private CancellationTokenSource? _load;

            /// <summary>初期化の開始から終了処理までの寿命。</summary>
            private CancellationTokenSource? _init;

            /// <summary>入力を扱える期間に限って有効なキャンセル元。</summary>
            private CancellationTokenSource? _active;

            /// <summary>フレーム更新の対象に登録されているか。</summary>
            private bool _ticking;

            /// <summary>更新失敗が連続する期間には最初の例外だけを通知するための状態。</summary>
            private bool _updateFailed;

            /// <summary>実行時のコンテキストをホストの更新と診断に接続する。</summary>
            internal NodeLife(NavigationHost host, NodeContext context)
            {
                _host = host;
                Context = context;
            }

            /// <summary>処理段階の開始を、原因となった遷移番号とともに通知する。</summary>
            private void Begin(Change op, NodePhase phase) =>
                Publish(_host.Lifecycle, new NodeEvent(op.Id, Context, phase, true, null, TimeSpan.Zero));

            /// <summary>処理段階の所要時間と成否を通知する。</summary>
            private void End(Change op, NodePhase phase, Exception? failure, TimeSpan time)
            {
                var outcome = failure == null ? NavigationStatus.Success :
                    failure is OperationCanceledException ? NavigationStatus.Cancelled : NavigationStatus.Failed;
                Publish(_host.Lifecycle, new NodeEvent(op.Id, Context, phase, false, outcome, time));
            }

            /// <summary>同期コールバックの所要時間を測り、終了処理中の例外を記録する。</summary>
            private void Invoke(Change op, NodePhase phase, Action<NodeLife> action, bool cleanup = false)
            {
                long start = Stopwatch.GetTimestamp();
                Begin(op, phase);
                Exception? failure = null;
                try { action(this); }
                catch (Exception error)
                {
                    failure = error;
                    if (!cleanup) throw;
                    _host.Log(op, NavigationStatus.Failed, error);
                }
                finally { End(op, phase, failure, ElapsedSince(start)); }
            }

            /// <summary>非同期コールバックの開始から完了または失敗までを計測する。</summary>
            private async Task InvokeAsync(Change op, NodePhase phase, Func<NodeLife, Task> action)
            {
                long start = Stopwatch.GetTimestamp();
                Begin(op, phase);
                Exception? failure = null;
                try { await action(this); }
                catch (Exception error)
                {
                    failure = error;
                    if (phase != NodePhase.Unload) throw;
                    _host.Log(op, NavigationStatus.Failed, error);
                }
                finally { End(op, phase, failure, ElapsedSince(start)); }
            }

            /// <summary>ノードのスコープが閉じたときにも終了するキャンセル元を作る。</summary>
            private CancellationTokenSource NewLifetime() =>
                CancellationTokenSource.CreateLinkedTokenSource(Context.Scope.Lifetime);

            /// <summary>開始済みの段階だけを一度終了させ、対になる後処理が必要か返す。</summary>
            private static bool Stop(ref CancellationTokenSource? field)
            {
                var current = field;
                if (current == null) return false;
                field = null;
                Cancel(current);
                current.Dispose();
                return true;
            }

            /// <summary>待機、読み込み、初期化を順に開始し、中断時も開始済みの段階を記憶する。</summary>
            internal async Task StartAsync(Change op)
            {
                op.Abort.Token.ThrowIfCancellationRequested();
                _standby = NewLifetime();
                Invoke(op, NodePhase.Standby, static life => life.Node.Standby(life.Context, life._standby!.Token));
                op.Abort.Token.ThrowIfCancellationRequested();
                _load = NewLifetime();
                using (op.Abort.Token.Register(static state => Cancel((CancellationTokenSource)state!), _load))
                    await InvokeAsync(op, NodePhase.Load, static life => life.Node.LoadAsync(life._load!.Token));
                op.Abort.Token.ThrowIfCancellationRequested();
                _init = NewLifetime();
                using (op.Abort.Token.Register(static state => Cancel((CancellationTokenSource)state!), _init))
                    await InvokeAsync(op, NodePhase.Initialize, static life => life.Node.InitializeAsync(life._init!.Token));
                op.Abort.Token.ThrowIfCancellationRequested();
                lock (_host._gate)
                {
                    Array.Resize(ref _host._ticks, _host._ticks.Length + 1);
                    _host._ticks[_host._ticks.Length - 1] = this;
                    _ticking = true;
                }
            }

            /// <summary>ノードに新しい有効期間を渡して入力を再開する。</summary>
            internal void Activate(Change op)
            {
                if (_active != null) return;
                _active = NewLifetime();
                Invoke(op, NodePhase.Activate, static life => life.Node.Activate(life._active!.Token));
            }

            /// <summary>更新対象かつスコープが開いている間だけフレーム更新を呼ぶ。</summary>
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
                    if (_updateFailed) return;
                    _updateFailed = true;
                    _host.UpdateFailed(Context.Id, error);
                }
            }

            /// <summary>有効期間を終了させ、ノードに入力停止を伝える。</summary>
            internal void Deactivate(Change op)
            {
                if (Stop(ref _active)) Invoke(op, NodePhase.Deactivate, static life => life.Node.Deactivate(), true);
            }

            /// <summary>破棄へ進むノードを以後のフレーム更新から外す。</summary>
            internal void StopTicking()
            {
                lock (_host._gate)
                {
                    if (!_ticking) return;
                    var current = _host._ticks;
                    int index = Array.IndexOf(current, this);
                    var next = current.Length == 1 ? Array.Empty<NodeLife>() : new NodeLife[current.Length - 1];
                    Array.Copy(current, next, index);
                    Array.Copy(current, index + 1, next, index, next.Length - index);
                    _host._ticks = next;
                    _ticking = false;
                }
            }

            /// <summary>開始した段階を逆順にたどり、終了、アンロード、解放を実行する。</summary>
            internal async Task ReleaseAsync(Change op)
            {
                StopTicking();
                Deactivate(op);
                if (Stop(ref _init)) Invoke(op, NodePhase.Terminate, static life => life.Node.Terminate(), true);
                if (Stop(ref _load)) await InvokeAsync(op, NodePhase.Unload, static life => life.Node.UnloadAsync());
                if (Stop(ref _standby)) Invoke(op, NodePhase.Release, static life => life.Node.Release(), true);
            }
        }

        /// <summary>親セッションと引数を解決し、ノードに渡す実行環境を作る。</summary>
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

        /// <summary>ノードの準備を画面の進行中タスクとして追跡し、期限を超えたら中断する。</summary>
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

        /// <summary>セッションと画面を有効化し、入力用の寿命を画面へ渡す。</summary>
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

        /// <summary>遷移先が引き継ぐセッションを残して旧画面の入力を止める。</summary>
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
