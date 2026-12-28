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
        internal SceneMode Mode;
    }

    internal static class Retention
    {
        // Walk only real forwarded demands. A DAG can have exponentially many routes to a
        // shared scene, so show one shortest route per originating claim, keeping distinct leases.
        internal static List<RetentionReason> Explain(GraphNode target)
        {
            var reasons = new List<RetentionReason>();
            if (target.State == null) return reasons;
            var next = new Dictionary<GraphNode, GraphNode> { [target] = null };
            var queue = new Queue<GraphNode>();
            queue.Enqueue(target);
            string Route(GraphNode current)
            {
                var keys = new List<string>();
                for (var node = current; node != null; node = next[node]) keys.Add(node.Key);
                return string.Join(" → ", keys);
            }

            while (queue.Count > 0)
            {
                var scene = queue.Dequeue();
                var state = scene.State;
                var blocker = Blocker(state);
                if (blocker != null)
                    reasons.Add(new RetentionReason { Path = Route(scene), Text = blocker, Origin = scene });

                foreach (var edge in scene.Incoming)
                {
                    var demand = edge.Demand;
                    if (demand == null) continue;
                    if (edge.From.IsScope)
                    {
                        var ticket = edge.Pending ? "予約 #" + demand.RequestId : "Lease #" + demand.LeaseId;
                        reasons.Add(new RetentionReason
                        {
                            Path = edge.From.Path + " → " + Route(scene),
                            Text = $"{demand.Mode}   {ticket}   ·   {GraphElements.Reason(demand)}",
                            Origin = edge.From,
                            Pending = edge.Pending,
                            Mode = demand.Mode
                        });
                    }
                    else if (next.TryAdd(edge.From, scene)) queue.Enqueue(edge.From);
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
