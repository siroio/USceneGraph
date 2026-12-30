using System;
using System.Collections.Generic;
using System.Linq;

namespace USceneGraph.Navigation
{
    public sealed partial class NavigationHost
    {
        /// <summary>先読みの候補と保持理由を算出する。取得や解放は計画が確定してから行う。</summary>
        private PreloadPlan Plan(ScreenDefinition start, ScenePreloadLimits limits, IPreloadStrategy? strategy)
        {
            var existing = PreparedItems();
            var enabled = limits.Depth > 0 && limits.MaxScenes > 0 && limits.BudgetMiB > 0;
            var plan = new PreloadPlan();
            if (enabled || existing.Length > 0) MeasureDistances(start, plan.Distance);
            if (!enabled) return plan;

            var planner = new PreloadPlanner(this, start, plan, limits, existing);
            planner.ExpandRoutes(strategy);
            planner.RetainReachable(existing, strategy != null || _strategy != null);
            return plan;
        }

        /// <summary>ショートカットや先読みの指定にかかわらず、実際の辺をたどった最短距離を求める。</summary>
        private void MeasureDistances(ScreenDefinition start, Dictionary<ScreenDefinition, int> distance)
        {
            distance[start] = 0;
            var queue = new Queue<ScreenDefinition>();
            queue.Enqueue(start);
            while (queue.Count > 0)
            {
                var node = queue.Dequeue();
                foreach (var edge in Map.Exits(node))
                    if (distance.TryAdd(edge.To, distance[node] + 1)) queue.Enqueue(edge.To);
            }
        }

        /// <summary>一度の再計画で更新するシーン、準備データ、到達距離と保持理由。</summary>
        private sealed class PreloadPlan
        {
            /// <summary>取得順に並べた、重複のない物理シーン。</summary>
            internal readonly List<SceneKey> Scenes = new();

            /// <summary>自動で準備または保持する画面データ。</summary>
            internal readonly HashSet<ScreenDefinition> Data = new();

            /// <summary>現在地から到達できる画面までの最小遷移数。</summary>
            internal readonly Dictionary<ScreenDefinition, int> Distance = new();

            /// <summary>同じシーンを共有する画面ごとに記録した保持理由。</summary>
            internal readonly List<RetainedScene> Reasons = new();
        }

        /// <summary>先読みの候補を優先順に検査し、先読み枠と全体の常駐予算を両方満たすものを採用する。</summary>
        private sealed class PreloadPlanner
        {
            /// <summary>先読みの方針と既存の保持情報を提供するホスト。</summary>
            private readonly NavigationHost _host;

            /// <summary>経路の距離をゼロとする現在の画面。</summary>
            private readonly ScreenDefinition _start;

            /// <summary>この計画で保持するシーン、画面データ、採用した理由の出力先。</summary>
            private readonly PreloadPlan _plan;

            /// <summary>一回の計画で適用する件数と常駐量の制約。</summary>
            private readonly ScenePreloadLimits _limits;

            /// <summary>依存先とシーンの推定サイズを解決するカタログ。</summary>
            private readonly SceneCatalog _catalog;

            /// <summary>計画開始時点で既に準備中または準備済みのデータを画面別に引く索引。</summary>
            private readonly Dictionary<ScreenDefinition, Prepared> _cached;

            /// <summary>複数経路から同じ画面に到達したときの重複評価を防ぐ集合。</summary>
            private readonly HashSet<ScreenDefinition> _visited = new();

            /// <summary>表示中のシーンと採用済みの候補が必要とする依存先を含む。二重計上を防ぐ。</summary>
            private readonly HashSet<SceneKey> _accounted = new();

            /// <summary>すでに常駐しているシーンに、今回追加するシーンを合算した集合。</summary>
            private readonly HashSet<SceneKey> _residents;

            /// <summary>過去に消費した組。共有先が同じでも、別画面での未使用分は保持できる。</summary>
            private readonly HashSet<(ScreenDefinition, SceneKey)> _used;

            /// <summary>新規候補と前回の保持理由の両方に現れた組を一度だけ検査する。</summary>
            private readonly HashSet<(ScreenDefinition, SceneKey)> _attributed = new();

            /// <summary>先読み用の残り容量を MiB で表す。</summary>
            private long _available;

            /// <summary>既存と追加予定の準備データが常駐予算に占める容量を MiB で表す。</summary>
            private long _residentData;

            /// <summary>計画開始時点の常駐量と利用履歴を取り込む。</summary>
            internal PreloadPlanner(NavigationHost host, ScreenDefinition start, PreloadPlan plan,
                ScenePreloadLimits limits, Prepared[] existing)
            {
                _host = host;
                _start = start;
                _plan = plan;
                _limits = limits;
                _catalog = host._runtime.Catalog;
                _catalog.AddRequired(_accounted, start.Required);
                _residents = host._runtime.ResidentKeys();
                _residentData = host.DataSize();
                _available = limits.BudgetMiB;
                _cached = existing.ToDictionary(item => item.Screen);
                _used = new HashSet<(ScreenDefinition, SceneKey)>(
                    host._retained.Where(item => item.Used).Select(item => (item.Screen, item.Key)));
                _visited.Add(start);
            }

            /// <summary>物理シーンと画面データを合わせて上限件数に達したか。</summary>
            private bool Full => _plan.Scenes.Count + _plan.Data.Count >= _limits.MaxScenes;

            /// <summary>距離の短い層から順に、同じ層では優先度と画面 ID で採用順を決める。</summary>
            internal void ExpandRoutes(IPreloadStrategy? strategy)
            {
                var frontier = new List<ScreenDefinition> { _start };
                for (int depth = 1; frontier.Count != 0 && depth <= _limits.Depth; depth++)
                {
                    var next = new List<ScreenDefinition>();
                    var candidates = frontier.SelectMany(_host.Map.Exits)
                        .Select(route => (Route: route, Priority: strategy != null
                            ? strategy.Priority(_start, route, depth)
                            : route.Preload ? (int?)route.Priority : null))
                        .Where(candidate => candidate.Priority.HasValue)
                        .OrderByDescending(candidate => candidate.Priority)
                        .ThenBy(candidate => candidate.Route.To.Id, StringComparer.Ordinal);

                    foreach (var candidate in candidates)
                    {
                        var route = candidate.Route;
                        if (!_visited.Add(route.To)) continue;
                        next.Add(route.To);
                        ConsiderScreen(route.To, candidate.Priority, route.From.Id);
                    }
                    frontier = next;
                }
            }

            /// <summary>以前の先読みを再評価する。消費済みの資源は戻り先として近い間だけ残す。</summary>
            internal void RetainReachable(Prepared[] existing, bool filterByStrategy)
            {
                var pending = _host.PreloadKeys();
                foreach (var previous in _host._retained)
                {
                    if (filterByStrategy && !_visited.Contains(previous.Screen)) continue;
                    if (!_plan.Distance.TryGetValue(previous.Screen, out var hops)) continue;
                    if (hops == 0)
                    {
                        if (_host._adjacentDepth > 0)
                            _plan.Reasons.Add(new RetainedScene(_start, previous.Key, true, 0));
                        continue;
                    }
                    if (previous.Used && hops > _host._adjacentDepth) continue;
                    if (_residents.Contains(previous.Key) || pending.Contains(previous.Key))
                        ConsiderScene(previous.Screen, previous.Key, previous.Used);
                }

                var reachable = existing.Where(item => item.Auto && _plan.Distance.ContainsKey(item.Screen))
                    .Where(item => !filterByStrategy || _visited.Contains(item.Screen))
                    .Where(item => !item.Consumed || _plan.Distance[item.Screen] <= _host._adjacentDepth)
                    .OrderBy(item => _plan.Distance[item.Screen]);
                foreach (var item in reachable) ConsiderScreen(item.Screen, null);
            }

            /// <summary>遷移候補の必須シーンと準備データを別々に判定する。既存データの延長ではシーンを増やさない。</summary>
            private void ConsiderScreen(ScreenDefinition screen, int? priority, string? from = null)
            {
                if (screen == _start)
                {
                    if (_host._adjacentDepth > 0) _plan.Data.Add(screen);
                    return;
                }

                if (priority.HasValue)
                {
                    foreach (var key in screen.Required)
                    {
                        var used = _used.Contains((screen, key));
                        if (!used || _plan.Distance[screen] <= _host._adjacentDepth)
                            ConsiderScene(screen, key, used, priority, from);
                    }
                }

                if (screen.Preparation == null || Full || _plan.Data.Contains(screen)) return;
                _cached.TryGetValue(screen, out var item);
                if (item != null && item.Consumed && _plan.Distance[screen] > _host._adjacentDepth) return;

                var cost = screen.Preparation.EstimatedMiB;
                var extraData = item == null ? cost : 0;
                if (cost > _available || _host._budget != long.MaxValue &&
                    _catalog.EstimatedSize(_residents) > _host._budget - _residentData - extraData) return;

                _available -= cost;
                _residentData += extraData;
                _plan.Data.Add(screen);
            }

            /// <summary>物理シーンの追加費用は一度だけ差し引き、保持理由は要求した各画面に残す。</summary>
            private void ConsiderScene(ScreenDefinition page, SceneKey key, bool used, int? priority = null,
                string? from = null)
            {
                if (!_attributed.Add((page, key))) return;
                var reason = new RetainedScene(page, key, used, _plan.Distance[page], priority, from);
                if (_plan.Scenes.Contains(key))
                {
                    _plan.Reasons.Add(reason);
                    return;
                }
                if (Full || _accounted.Contains(key)) return;

                var extra = new HashSet<SceneKey>();
                _catalog.AddRequired(extra, new[] { key });
                extra.ExceptWith(_accounted);
                var size = _catalog.EstimatedSize(extra);
                if (size > _available || _host._budget != long.MaxValue &&
                    _catalog.EstimatedSize(_residents, extra) > _host._budget - _residentData) return;

                _available -= size;
                _accounted.UnionWith(extra);
                _residents.UnionWith(extra);
                _plan.Scenes.Add(key);
                _plan.Reasons.Add(reason);
            }
        }
    }
}
