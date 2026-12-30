using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace USceneGraph
{
    public sealed partial class SceneRuntime
    {
        /// <summary>一つの返却から生じた後処理だけを追跡する。共有していた別の利用者の返却を待つ必要はない。</summary>
        private sealed class Cleanup
        {
            /// <summary>この返却を発生させた所有範囲。</summary>
            internal readonly SceneScope Scope;

            /// <summary>個別に返却の完了を待つ呼び出し元への通知。</summary>
            internal readonly TaskCompletionSource<bool>? Completion;

            /// <summary>この返却から派生した各経路の失敗。</summary>
            internal List<SceneOperationException>? Failures;

            /// <summary>まだ完了していない後処理の数。</summary>
            internal int Outstanding = 1;

            /// <summary>返却元と任意の完了通知を一つの単位に結び付ける。</summary>
            internal Cleanup(SceneScope scope, TaskCompletionSource<bool>? completion)
            {
                Scope = scope;
                Completion = completion;
                scope.Returning++;
            }
        }

        /// <summary>返却から派生した依存先で障害が起きたときに、要求元までたどるための経路。</summary>
        private sealed class CleanupPath
        {
            /// <summary>複数の依存経路が共有する元の返却。</summary>
            internal readonly Cleanup Batch;

            /// <summary>この段階で後処理を必要としたシーン。</summary>
            internal readonly SceneKey Key;

            /// <summary>元の返却に一段近い経路。</summary>
            internal readonly CleanupPath? Parent;

            /// <summary>同じ返却の経路を一段延長する。</summary>
            internal CleanupPath(Cleanup batch, SceneKey key, CleanupPath? parent = null)
            {
                Batch = batch;
                Key = key;
                Parent = parent;
            }

            /// <summary>原因のシーンから返却元までの経路を復元し、失敗を集計する。</summary>
            internal void Fail(SceneInstanceId id, ScenePhase phase, Exception cause)
            {
                var path = new Stack<SceneKey>();
                for (CleanupPath? step = this; step != null; step = step.Parent) path.Push(step.Key);
                (Batch.Failures ??= new()).Add(new SceneOperationException(id, phase, path, cause));
            }

            /// <summary>同じ経路で後処理をもう一件待つよう登録する。</summary>
            internal CleanupPath Retain()
            {
                Batch.Outstanding++;
                return this;
            }
        }

        /// <summary>取得または予約による要求を一件取り下げ、その結果必要になる後処理を追跡する。</summary>
        private void Drop(Node node, SceneMode mode, SceneScope scope, SceneLease? lease)
        {
            bool shared = mode == SceneMode.Run ? node.Runs > 1 : node.Holds > 1 || node.Runs > 0;
            if (shared)
            {
                ApplyDemand(node, mode, SceneMode.None, null);
                if (lease != null) Defer(lease, static (_, item) => item.CompleteSharedReturn());
                return;
            }

            var cause = new CleanupPath(new Cleanup(scope, lease?.Completion), node.Id.Key);
            ChangeDemand(node, mode, SceneMode.None, cause);
            Finish(cause);
        }

        /// <summary>寿命の終了など先に予約した通知を届けた後で呼び出し元に成功を通知する。</summary>
        private void CompleteAfterUnlock(TaskCompletionSource<bool> completion) =>
            Defer(completion, static (_, result) => result.TrySetResult(true));

        /// <summary>最後の経路が終わった時点で個別の返却を完了し、終了中のスコープへ失敗を引き継ぐ。</summary>
        private void Finish(CleanupPath? cause)
        {
            if (cause == null || --cause.Batch.Outstanding > 0) return;
            var batch = cause.Batch;
            batch.Scope.Returning--;
            if (batch.Completion != null)
                Defer(batch, static (_, cleanup) => CompleteCleanup(cleanup.Completion!, cleanup.Failures));
            if (batch.Scope.Closing && !batch.Scope.Closed)
            {
                if (batch.Failures != null) (batch.Scope.Failures ??= new()).AddRange(batch.Failures);
                _closing.Enqueue(batch.Scope);
            }
        }

        /// <summary>集計した例外の有無に応じて返却の成功か失敗を通知する。</summary>
        private static void CompleteCleanup(TaskCompletionSource<bool> completion, List<SceneOperationException>? failures)
        {
            if (failures == null || failures.Count == 0) completion.TrySetResult(true);
            else completion.TrySetException(new SceneCleanupException(failures));
        }

        /// <summary>直接の要求を変更し、その影響を依存先に反映する。</summary>
        private void ChangeDemand(Node node, SceneMode from, SceneMode to, CleanupPath? cause)
        {
            ApplyDemand(node, from, to, cause);
            Propagate(node, cause);
        }

        /// <summary>取得数の増減に合わせて停止とアンロードの待機元を更新する。発行済みの物理操作は中断しない。</summary>
        private void ApplyDemand(Node node, SceneMode from, SceneMode to, CleanupPath? cause)
        {
            var old = node.Target;
            if (from == SceneMode.Run) node.Runs--;
            if (from == SceneMode.Hold) node.Holds--;
            if (to == SceneMode.Run) node.Runs++;
            if (to == SceneMode.Hold) node.Holds++;
            Mark(node);

            var next = node.Target;
            if (next < old)
            {
                if (old == SceneMode.Run && node.Phase is ScenePhase.Starting or ScenePhase.Active)
                    node.StopOwner ??= cause?.Retain();
                if (next == SceneMode.None && node.Phase is ScenePhase.Loading or ScenePhase.Held
                        or ScenePhase.Starting or ScenePhase.Active or ScenePhase.Stopping)
                    node.UnloadOwner ??= cause?.Retain();
            }
            else if (next > old)
            {
                if (node.Phase != ScenePhase.Unloading)
                {
                    Finish(node.UnloadOwner);
                    node.UnloadOwner = null;
                }
                if (next == SceneMode.Run && node.Phase != ScenePhase.Stopping)
                {
                    Finish(node.StopOwner);
                    node.StopOwner = null;
                }
            }
        }

        /// <summary>目標に加えて進行中の停止やアンロードを考慮し、依存先に必要な最低モードを求める。</summary>
        private static SceneMode RequiredBy(Node node) => node.Phase switch
        {
            ScenePhase.Absent when node.Missing => SceneMode.None,
            ScenePhase.Quarantined when node.RetryPhase == ScenePhase.Stopping => SceneMode.Run,
            ScenePhase.Starting or ScenePhase.Active or ScenePhase.Stopping => SceneMode.Run,
            ScenePhase.Unloading or ScenePhase.Quarantined => SceneMode.Hold,
            ScenePhase.Held or ScenePhase.Loading when node.Target == SceneMode.None => SceneMode.Hold,
            _ => node.Target
        };

        /// <summary>独立して完了する直接の依存先について、許可された順序を記録して後始末に利用する。</summary>
        private sealed class DependencyOrder
        {
            /// <summary>このモードでまだ準備が終わっていない依存先。</summary>
            private readonly HashSet<Node> _pending = new();

            /// <summary>許可時は準備完了順、返却時は逆順に並べる。依存先の数は定義から変わらない。</summary>
            private readonly Node[] _order;

            /// <summary>今回のモードで許可された依存先の数。</summary>
            private int _count;

            /// <summary>初回の利用時だけ順序を記録する配列を作る。</summary>
            internal DependencyOrder(int count) => _order = new Node[count];

            /// <summary>新たに Hold または Run が必要になるたび、その時点から順序を記録し直す。</summary>
            internal void Begin(Node[] dependencies)
            {
                _count = 0;
                _pending.Clear();
                foreach (var child in dependencies) _pending.Add(child);
            }

            /// <summary>準備完了を最初に確認した時点の順番を記録する。</summary>
            internal void Grant(Node child)
            {
                if (_pending.Remove(child)) _order[_count++] = child;
            }

            /// <summary>成立済みの依存を逆順に並べ、未成立の予約を宣言順に続ける。</summary>
            internal Node[] ReleaseOrder(Node[] dependencies)
            {
                Array.Reverse(_order, 0, _count);
                if (_pending.Count == 0) return _order;
                foreach (var child in dependencies)
                    if (_pending.Contains(child)) _order[_count++] = child;
                _pending.Clear();
                return _order;
            }
        }

        /// <summary>依存先が満たした Hold と Run の準備順序を要求元に記録する。</summary>
        private static void RecordReady(Node parent, Node child)
        {
            if (child.Ready(SceneMode.Hold)) parent.HoldOrder?.Grant(child);
            if (child.Ready(SceneMode.Run)) parent.RunOrder?.Grant(child);
        }

        /// <summary>モードを上げるときは宣言順、下げるときは実際の準備順の逆で依存先を処理する。</summary>
        private static Node[] OrderDependencies(Node parent, SceneMode previous, SceneMode next)
        {
            var children = parent.Dependencies;
            if (children.Length < 2) return children;
            if (next > previous)
            {
                if (previous == SceneMode.None)
                    (parent.HoldOrder ??= new DependencyOrder(children.Length)).Begin(children);
                if (next == SceneMode.Run)
                    (parent.RunOrder ??= new DependencyOrder(children.Length)).Begin(children);
                foreach (var child in children) RecordReady(parent, child);
                return children;
            }

            var order = previous == SceneMode.Run ? parent.RunOrder : parent.HoldOrder;
            return order!.ReleaseOrder(children);
        }

        /// <summary>深い依存グラフでも再帰せずに要求の変更を伝えるための作業領域。</summary>
        private readonly Queue<(Node Node, CleanupPath? Cause)> _propagation = new();

        /// <summary>転送モードが変わった辺だけを更新する。一つの物理シーンは、利用者数や到達経路の数にかかわらず各依存先へ一件だけ寄与する。</summary>
        private void Propagate(Node root, CleanupPath? cause)
        {
            _propagation.Enqueue((root, cause));
            while (_propagation.Count > 0)
            {
                var (parent, path) = _propagation.Dequeue();
                var next = RequiredBy(parent);
                var previous = parent.Forwarded;
                if (next == previous) continue;
                parent.Forwarded = next;
                foreach (var child in OrderDependencies(parent, previous, next))
                {
                    if (next == SceneMode.None) child.Parents!.Remove(parent);
                    else if (previous == SceneMode.None) (child.Parents ??= new()).Add(parent);
                    var step = path == null ? null : new CleanupPath(path.Batch, child.Id.Key, path);
                    ApplyDemand(child, previous, next, step);
                    _propagation.Enqueue((child, step));
                }
            }
        }
    }
}
