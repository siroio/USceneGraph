using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace USceneGraph.Unity.Editor
{
    /// <summary>起点からの距離と所属セッションを基に画面の配置候補を計算する。</summary>
    internal static class NavigationLayout
    {
        /// <summary>ノード内で直接編集できる先読み経路の最大件数。</summary>
        internal const int QuickPreloads = 2;

        /// <summary>経路の距離ごとに列を割り当て、セッションの枠が重ならない配置を提案する。明示的な操作までアセットには保存しない。</summary>
        internal static Dictionary<string, Vector2> Positions(NavigationCatalogAsset asset)
        {
            var outgoing = asset.routes.ToLookup(link => link.from);
            var columns = RouteColumns(asset, outgoing);
            var parents = new Dictionary<string, string>();
            foreach (var session in asset.sessions) parents.TryAdd(session.id, session.parent);
            var positions = new Dictionary<string, Vector2>();
            var rows = new Dictionary<int, int>();
            var groups = asset.screens.OrderBy(s => s.Modal).GroupBy(s => s.session)
                .Select(g => (Screens: g, Name: SessionPath(g.Key, parents)))
                .OrderBy(g => string.IsNullOrEmpty(g.Name)).ThenBy(g => g.Name, StringComparer.Ordinal).ToList();
            var maxDepth = groups.Count == 0 ? 0 : groups.Max(g => g.Name.Count(c => c == '/'));
            int bottom = 0;
            int rootTop = 0;
            int first = int.MaxValue;
            int last = 0;
            string previous = null;
            foreach (var group in groups)
            {
                bool grouped = !string.IsNullOrEmpty(group.Name);
                var path = group.Name.Split('/');
                if (previous != path[0])
                {
                    for (int column = first; column <= last; column++) rows[column] = bottom;
                    first = int.MaxValue;
                    last = 0;
                    rootTop = bottom;
                    previous = path[0];
                }
                int top = grouped ? rootTop + (path.Length - 1) * 72 : 0;
                int left = int.MaxValue, right = 0;
                foreach (var screen in group.Screens)
                {
                    columns.TryGetValue(screen.id, out int column);
                    rows.TryGetValue(column, out int row);
                    row = Math.Max(row, top);
                    left = Math.Min(left, column);
                    right = Math.Max(right, column);
                    positions[screen.id] = new Vector2(42 + maxDepth * 26 + column * 328, 82 + row);
                rows[column] = row + ScreenHeight(screen, outgoing[screen.id].Count());
                    bottom = Math.Max(bottom, rows[column]);
                }
                if (grouped)
                {
                    first = Math.Min(first, left);
                    last = Math.Max(last, right);
                    for (int column = left; column <= right; column++) rows[column] = bottom;
                }
            }
            return positions;
        }

        /// <summary>起点から幅優先でたどり、複数経路で到達する画面も最短の手数に対応する列に置く。</summary>
        private static Dictionary<string, int> RouteColumns(NavigationCatalogAsset asset,
            ILookup<string, NavigationCatalogAsset.Link> outgoing)
        {
            var columns = new Dictionary<string, int>();
            var queue = new Queue<string>();
            foreach (var spec in asset.screens.Where(s => s.root && !s.Modal))
                if (columns.TryAdd(spec.id, 0)) queue.Enqueue(spec.id);
            while (queue.Count > 0)
            {
                var id = queue.Dequeue();
                foreach (var link in outgoing[id])
                    if (columns.TryAdd(link.to, columns[id] + 1)) queue.Enqueue(link.to);
            }
            return columns;
        }

        /// <summary>親子関係が未検証でも同じセッションを二度たどらず、並べ替え用の階層名を返す。</summary>
        private static string SessionPath(string id, Dictionary<string, string> parents)
        {
            var path = new Stack<string>();
            var seen = new HashSet<string>();
            while (!string.IsNullOrEmpty(id) && seen.Add(id))
            {
                path.Push(id);
                parents.TryGetValue(id, out id);
            }
            return string.Join("/", path);
        }

        /// <summary>実際に表示するシーン、サービス、先読みの行数に合わせてノードの縦幅を見積もる。</summary>
        private static int ScreenHeight(NavigationCatalogAsset.ScreenSpec screen, int routeCount)
        {
            int lines = (screen.scenes.Length > 0 ? 1 : 0) + (screen.requiredServices.Length > 0 ? 1 : 0);
            int preloads = Math.Min(routeCount, QuickPreloads + 1);
            return (screen.Modal ? 148 : 194) + 24 * lines + 26 * preloads;
        }
    }
}
