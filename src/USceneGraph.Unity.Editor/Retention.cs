using System.Collections.Generic;
using System.Linq;

namespace USceneGraph.Unity.Editor
{
    /// <summary>一つの保持要求が対象のシーンに届く経路、または解放処理が進まない理由。</summary>
    internal sealed class RetentionReason
    {
        /// <summary>保持元から対象までをたどるための表示用の経路。</summary>
        internal string Path;

        /// <summary>要求の理由や解放を妨げている処理の説明。</summary>
        internal string Text;

        /// <summary>一覧用に短くまとめた保持理由。</summary>
        internal string Summary;

        /// <summary>保持が確定する前の要求か。</summary>
        internal bool Pending;

        /// <summary>保持要求を発行した起点。</summary>
        internal GraphNode Origin;

        /// <summary>保持の理由を調べているシーン。</summary>
        internal GraphNode Target;

        /// <summary>起点から伝わったシーンの保持モード。</summary>
        internal SceneMode Mode;

        /// <summary>同じ所有者の複数の要求を区別する番号。</summary>
        internal long? RequestId;

        /// <summary>この理由に該当する実際の接続。経路だけを表示するときにも再利用する。</summary>
        internal readonly List<GraphEdge> Links = new();
    }

    /// <summary>次の取得時点でも同じ保持原因を追跡するための識別情報。</summary>
    internal sealed class RetentionFocus
    {
        /// <summary>実行し直したゲームに古い選択を引き継がないためのランタイム ID。</summary>
        private readonly System.Guid _host;

        /// <summary>調査中のシーンを識別するキー。</summary>
        private readonly string _target;

        /// <summary>予約から取得済みに変わっても同じ保持を追える要求番号。</summary>
        private readonly long? _request;

        /// <summary>解放処理が止まっているシーンの実体を特定する世代付き ID。</summary>
        private readonly SceneInstanceId? _blocker;

        /// <summary>要求の番号または解放中の実体を使って選択を記録する。</summary>
        internal RetentionFocus(RetentionReason reason)
        {
            var target = reason.Target;
            _host = target.State.InstanceId.RuntimeId;
            _target = target.Id;
            _request = reason.RequestId;
            _blocker = reason.Origin.State?.InstanceId;
        }

        /// <summary>更新後も同じランタイムと同じ原因が存在するときだけ経路を選び直す。</summary>
        internal RetentionReason Resolve(GraphNode node)
        {
            if (node?.State?.InstanceId.RuntimeId != _host || node.Id != _target) return null;
            return node.Reasons.FirstOrDefault(r =>
                r.RequestId == _request && r.Origin.State?.InstanceId == _blocker);
        }
    }

    /// <summary>シーンに実際に伝わった保持要求を調べて、解放されない理由を表示用にまとめる。</summary>
    internal static class Retention
    {
        /// <summary>共有先へ至る経路が多数あっても、起点の要求ごとに最短の一経路を返す。別の保持は統合しない。</summary>
        internal static List<RetentionReason> Explain(GraphNode target)
        {
            var reasons = new List<RetentionReason>();
            if (target.State == null) return reasons;
            var next = new Dictionary<GraphNode, GraphEdge> { [target] = null };
            var queue = new Queue<GraphNode>();
            queue.Enqueue(target);
            RetentionReason Route(GraphNode current, GraphEdge root = null)
            {
                var reason = new RetentionReason { Target = target, Origin = root?.From ?? current };
                var keys = new List<string>();
                if (root != null)
                {
                    reason.Links.Add(root);
                    keys.Add(root.From.Path);
                }
                keys.Add(current.Key);
                while (next[current] is GraphEdge hop)
                {
                    reason.Links.Add(hop);
                    current = hop.To;
                    keys.Add(current.Key);
                }
                reason.Path = string.Join(" → ", keys);
                return reason;
            }

            while (queue.Count > 0)
            {
                var scene = queue.Dequeue();
                var state = scene.State;
                var blocker = Blocker(state);
                if (blocker != null)
                {
                    var reason = Route(scene);
                    reason.Text = blocker;
                    reasons.Add(reason);
                }

                foreach (var edge in scene.Incoming)
                {
                    var demand = edge.Demand;
                    if (demand == null) continue;
                    if (edge.From.IsScope)
                    {
                        var ticket = edge.Pending ? "予約 #" + demand.RequestId : "Lease #" + demand.LeaseId;
                        var reason = Route(scene, edge);
                        var message = GraphElements.Reason(demand);
                        reason.Text = $"{demand.Mode}   {ticket}   ·   {message}";
                        if (!edge.Pending && !string.IsNullOrWhiteSpace(message))
                            reason.Summary = $"{demand.Mode}   ·   {message}";
                        reason.Pending = edge.Pending;
                        reason.Mode = demand.Mode;
                        reason.RequestId = demand.RequestId;
                        reasons.Add(reason);
                    }
                    else if (next.TryAdd(edge.From, edge)) queue.Enqueue(edge.From);
                }
            }
            return reasons.OrderBy(r => r.Pending).ThenBy(r => r.Path, System.StringComparer.Ordinal).ToList();
        }

        /// <summary>要求がなくても解放を待つ必要のある処理や隔離の情報を表示する。</summary>
        private static string Blocker(SceneSnapshot state)
        {
            if (state.IsIsolated)
            {
                var cause = state.LastFailure?.InnerException;
                var retry = state.CanRetryCleanup ? "回収の再試行が可能" : "回収待ち";
                var step = state.RetryPhase switch
                {
                    ScenePhase.Stopping => "停止処理",
                    ScenePhase.Unloading => "解放処理",
                    ScenePhase phase => GraphElements.Phase(phase),
                    _ => "回収処理"
                };
                return $"隔離中  {step}で中断  ·  {retry}\n{cause?.GetType().Name}  {cause?.Message}";
            }
            if (state.Phase == ScenePhase.Stopping) return $"停止処理 #{state.OperationId} の完了待ち";
            if (state.Phase == ScenePhase.Unloading) return $"シーンの解放 #{state.OperationId} の完了待ち";
            if (state.Target == SceneMode.None && state.OperationId.HasValue)
                return $"要求は返却済み。{GraphElements.Phase(state.Phase)}の処理 #{state.OperationId} の完了後に回収";
            if (state.IsRecovering) return "依存先の消失に伴う回収待ち";
            return null;
        }
    }
}
