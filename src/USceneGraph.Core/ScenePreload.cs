using System;
using System.Collections.Generic;
using System.Linq;

namespace USceneGraph
{
    public sealed class ScenePreloadLimits
    {
        public static ScenePreloadLimits Disabled { get; } = new(0, 0, 0);
        public int Depth { get; }
        public int MaxScenes { get; }
        public int BudgetMiB { get; }

        public ScenePreloadLimits(int depth, int maxScenes, int budgetMiB)
        {
            if (depth < 0) throw new ArgumentOutOfRangeException(nameof(depth));
            if (maxScenes < 0) throw new ArgumentOutOfRangeException(nameof(maxScenes));
            if (budgetMiB < 0) throw new ArgumentOutOfRangeException(nameof(budgetMiB));
            Depth = depth;
            MaxScenes = maxScenes;
            BudgetMiB = budgetMiB;
        }
    }

    public enum ScenePreloadState
    {
        Selected, Loading, Held, Consumed, Failed, Covered, MissingEstimate, OverBudget, Limit
    }

    /// <summary>One decision. For equal shortest paths Source is the first root in ordinal order.</summary>
    public sealed class ScenePreload
    {
        public SceneKey Key { get; }
        public SceneKey Source { get; }
        public int Distance { get; }
        public long AdditionalMiB { get; }
        public ScenePreloadState State { get; }

        internal ScenePreload(SceneKey key, SceneKey source, int distance, long additionalMiB, ScenePreloadState state)
        {
            Key = key;
            Source = source;
            Distance = distance;
            AdditionalMiB = additionalMiB;
            State = state;
        }

        internal ScenePreload WithState(ScenePreloadState state) => new(Key, Source, Distance, AdditionalMiB, state);
    }

    public sealed partial class SceneCatalog
    {
        /// <summary>Pure preview used by the runtime and the editor. Requires never extend the search radius.</summary>
        public IReadOnlyList<ScenePreload> PlanPreloads(IEnumerable<SceneKey> active,
            ScenePreloadLimits? limits = null)
        {
            if (active == null) throw new ArgumentNullException(nameof(active));
            limits ??= PreloadLimits;
            if (limits.Depth == 0 || !HasPreloadTargets) return Array.Empty<ScenePreload>();

            var visited = new HashSet<SceneKey>();
            var queue = new List<(SceneKey Key, SceneKey Source, int Distance)>();
            foreach (var key in active.OrderBy(k => k))
            {
                if (!Contains(key)) throw new ArgumentException("Unknown preload source " + key, nameof(active));
                if (visited.Add(key)) queue.Add((key, key, 0));
            }

            int roots = queue.Count;
            for (int i = 0; i < queue.Count; i++)
            {
                var current = queue[i];
                if (current.Distance >= limits.Depth) break;
                foreach (var target in this[current.Key].PreloadTargets)
                    if (visited.Add(target)) queue.Add((target, current.Source, current.Distance + 1));
            }
            if (queue.Count == roots) return Array.Empty<ScenePreload>();

            // A required scene costs only once, including diamonds shared by several candidates.
            var covered = new HashSet<SceneKey>();
            var extra = new HashSet<SceneKey>();
            var stack = new Stack<SceneKey>();
            void Include(SceneKey key, HashSet<SceneKey> result)
            {
                stack.Push(key);
                while (stack.Count > 0)
                {
                    var item = stack.Pop();
                    if (covered.Contains(item) || !result.Add(item)) continue;
                    foreach (var dependency in this[item].Requires) stack.Push(dependency);
                }
            }
            for (int i = 0; i < roots; i++) Include(queue[i].Key, covered);

            var decisions = new List<ScenePreload>();
            int remaining = limits.MaxScenes;
            long budget = limits.BudgetMiB;
            foreach (var candidate in queue.Skip(roots).OrderBy(p => p.Distance)
                         .ThenByDescending(p => this[p.Key].PreloadPriority).ThenBy(p => p.Key))
            {
                long cost = 0;
                ScenePreloadState state;
                if (covered.Contains(candidate.Key)) state = ScenePreloadState.Covered;
                else if (remaining == 0) state = ScenePreloadState.Limit;
                else
                {
                    extra.Clear();
                    Include(candidate.Key, extra);
                    bool unknown = false;
                    foreach (var key in extra)
                    {
                        int estimate = this[key].EstimatedMiB;
                        if (estimate == 0) unknown = true;
                        cost += estimate;
                    }
                    if (unknown) state = ScenePreloadState.MissingEstimate;
                    else if (cost > budget) state = ScenePreloadState.OverBudget;
                    else
                    {
                        state = ScenePreloadState.Selected;
                        remaining--;
                        budget -= cost;
                        covered.UnionWith(extra);
                    }
                }
                decisions.Add(new ScenePreload(candidate.Key, candidate.Source, candidate.Distance, cost, state));
            }
            return decisions.AsReadOnly();
        }
    }
}
