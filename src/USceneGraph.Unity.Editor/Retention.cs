using System.Collections.Generic;
using System.Linq;

namespace USceneGraph.Unity.Editor
{
    internal sealed class RetentionReason
    {
        internal string Path;
        internal string Text;
        internal bool Pending;
        internal GraphNode Origin;
        internal GraphNode Target;
        internal SceneMode Mode;
        internal long? RequestId;
        internal readonly List<GraphEdge> Links = new();
    }

    // A pending request keeps its ID when granted a lease. A cleanup blocker belongs
    // to a physical scene generation. Never use a path label as an identity.
    internal sealed class RetentionFocus
    {
        private readonly System.Guid _host;
        private readonly string _target;
        private readonly long? _request;
        private readonly SceneInstanceId? _blocker;

        internal RetentionFocus(RetentionReason reason)
        {
            var target = reason.Target;
            _host = target.State.InstanceId.RuntimeId;
            _target = target.Id;
            _request = reason.RequestId;
            _blocker = reason.Origin.State?.InstanceId;
        }

        internal RetentionReason Resolve(GraphNode node)
        {
            if (node?.State?.InstanceId.RuntimeId != _host || node.Id != _target) return null;
            return node.Reasons.FirstOrDefault(r =>
                r.RequestId == _request && r.Origin.State?.InstanceId == _blocker);
        }
    }

    internal static class Retention
    {
        // Walk only real forwarded demands. A DAG can have exponentially many routes to a
        // shared scene, so show one shortest route per originating claim, keeping distinct leases.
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
                        reason.Text = $"{demand.Mode}   {ticket}   ·   {GraphElements.Reason(demand)}";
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
