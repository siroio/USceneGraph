using System;
using System.Collections.Generic;
using System.Linq;

namespace USceneGraph
{
    /// <summary>アクティブなシーンから自動的に先読みできる範囲を決める。</summary>
    public sealed class ScenePreloadLimits
    {
        /// <summary>自動先読みを行わない上限設定。</summary>
        public static ScenePreloadLimits Disabled { get; } = new(0, 0, 0);

        /// <summary>先読みの辺をたどる最大段数。0 で探索を停止する。</summary>
        public int Depth { get; }

        /// <summary>新たに選ぶ候補の上限。必須依存を個別の候補として加算しない。</summary>
        public int MaxScenes { get; }

        /// <summary>追加で確保できるメモリ見積もりの上限。単位は MiB。</summary>
        public int BudgetMiB { get; }

        /// <summary>先読みの範囲と容量を設定する。</summary>
        /// <param name="depth">起点からたどる段数。</param>
        /// <param name="maxScenes">選択する候補の上限。</param>
        /// <param name="budgetMiB">追加費用の上限。</param>
        /// <exception cref="ArgumentOutOfRangeException">負の値を指定した場合。</exception>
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

    /// <summary>先読み候補が選択されたかどうかと、その後の処理状況を示す。</summary>
    public enum ScenePreloadState
    {
        /// <summary>探索範囲と予算の条件を満たし、先読み対象に選ばれました。</summary>
        Selected,

        /// <summary>自動取得を要求し、Hold が成立するのを待っている。</summary>
        Loading,

        /// <summary>先読み用の Hold が成立した。</summary>
        Held,

        /// <summary>先読みの結果を実際の Run 取得が利用した。</summary>
        Consumed,

        /// <summary>自動取得に失敗した。元の利用者の取得とは別に記録する。</summary>
        Failed,

        /// <summary>起点や先に選んだ候補が確保するため、追加の Hold は不要。</summary>
        Covered,

        /// <summary>候補または追加で必要な依存先に未計測のシーンがある。</summary>
        MissingEstimate,

        /// <summary>追加コストが残り予算を超えている。</summary>
        OverBudget,

        /// <summary>この計画で選べる候補の件数に達している。</summary>
        Limit
    }

    /// <summary>一つの先読み候補の起点、距離、追加費用と採否を記録する。</summary>
    public sealed class ScenePreload
    {
        /// <summary>評価した候補のシーンキー。</summary>
        public SceneKey Key { get; }

        /// <summary>最短経路の起点。同じ距離ならキー順で最初の起点を選ぶ。</summary>
        public SceneKey Source { get; }

        /// <summary>起点からたどった先読みの辺の数。</summary>
        public int Distance { get; }

        /// <summary>この候補に固有の追加見積もり。共有済みの必須依存を除き、未計測の項目は加算しない。</summary>
        public long AdditionalMiB { get; }

        /// <summary>選択、読み込み、消費または候補から外れた理由。</summary>
        public ScenePreloadState State { get; }

        /// <summary>先読み元、距離、追加費用、処理段階を一つの候補として記録する。</summary>
        internal ScenePreload(SceneKey key, SceneKey source, int distance, long additionalMiB, ScenePreloadState state)
        {
            Key = key;
            Source = source;
            Distance = distance;
            AdditionalMiB = additionalMiB;
            State = state;
        }

        /// <summary>選定理由を維持し、処理段階だけを更新した候補を作る。</summary>
        internal ScenePreload WithState(ScenePreloadState state) => new(Key, Source, Distance, AdditionalMiB, state);
    }

    public sealed partial class SceneCatalog
    {
        /// <summary>状態を変更せずに、自動先読みの候補ごとの採否と追加コストを求める。</summary>
        /// <param name="active">探索の起点となるシーン。</param>
        /// <param name="limits">今回だけ使う上限。省略時はカタログの初期値を使う。</param>
        /// <returns>距離、優先度、キーの順で評価した候補。</returns>
        /// <remarks>必須依存は予算に含めるが、先読みの深さには数えない。同じ地形を複数の候補が使う場合は一度だけ計上する。</remarks>
        public IReadOnlyList<ScenePreload> PlanPreloads(IEnumerable<SceneKey> active,
            ScenePreloadLimits? limits = null)
        {
            if (active == null) throw new ArgumentNullException(nameof(active));
            limits ??= PreloadLimits;
            if (limits.Depth == 0 || !HasPreloadTargets) return Array.Empty<ScenePreload>();

            var candidates = CollectCandidates(active, limits.Depth, out int rootCount);
            if (candidates.Count == rootCount) return Array.Empty<ScenePreload>();

            var covered = new HashSet<SceneKey>();
            AddRequired(covered, candidates.Take(rootCount).Select(item => item.Key));

            var ranked = candidates.Skip(rootCount)
                .OrderBy(item => item.Distance)
                .ThenByDescending(item => this[item.Key].PreloadPriority)
                .ThenBy(item => item.Key);

            var decisions = new List<ScenePreload>();
            var extra = new HashSet<SceneKey>();
            var pending = new Stack<SceneKey>();
            long budget = limits.BudgetMiB;
            int remaining = limits.MaxScenes;
            foreach (var candidate in ranked)
            {
                var state = EvaluateCandidate(candidate.Key, covered, extra, pending, remaining, budget, out long cost);
                if (state == ScenePreloadState.Selected)
                {
                    remaining--;
                    budget -= cost;
                    covered.UnionWith(extra);
                }

                decisions.Add(new ScenePreload(candidate.Key, candidate.Source, candidate.Distance, cost, state));
            }

            return decisions.AsReadOnly();
        }

        /// <summary>先読みの辺だけを幅優先でたどり、最短距離が同じ場合はキー順で最初の起点を選ぶ。</summary>
        private List<(SceneKey Key, SceneKey Source, int Distance)> CollectCandidates(
            IEnumerable<SceneKey> active, int depth, out int rootCount)
        {
            var visited = new HashSet<SceneKey>();
            var queue = new List<(SceneKey Key, SceneKey Source, int Distance)>();
            foreach (var key in active.OrderBy(key => key))
            {
                if (!Contains(key)) throw new ArgumentException("Unknown preload source " + key, nameof(active));
                if (visited.Add(key)) queue.Add((key, key, 0));
            }

            rootCount = queue.Count;
            for (int index = 0; index < queue.Count; index++)
            {
                var current = queue[index];
                if (current.Distance >= depth) break;

                foreach (var target in this[current.Key].PreloadTargets)
                    if (visited.Add(target)) queue.Add((target, current.Source, current.Distance + 1));
            }

            return queue;
        }

        /// <summary>取得済みの地形などを二重計上せず、この候補で新たに必要になるシーンだけを見積もる。</summary>
        private ScenePreloadState EvaluateCandidate(SceneKey key, HashSet<SceneKey> covered,
            HashSet<SceneKey> extra, Stack<SceneKey> pending, int remaining, long budget, out long cost)
        {
            cost = 0;
            if (covered.Contains(key)) return ScenePreloadState.Covered;
            if (remaining == 0) return ScenePreloadState.Limit;

            bool unknown = false;
            extra.Clear();
            pending.Push(key);
            while (pending.Count > 0)
            {
                var current = pending.Pop();
                if (covered.Contains(current) || !extra.Add(current)) continue;

                var definition = this[current];
                unknown |= definition.EstimatedMiB == 0;
                cost += definition.EstimatedMiB;
                foreach (var dependency in definition.Requires) pending.Push(dependency);
            }

            if (unknown) return ScenePreloadState.MissingEstimate;
            return cost > budget ? ScenePreloadState.OverBudget : ScenePreloadState.Selected;
        }
    }
}
