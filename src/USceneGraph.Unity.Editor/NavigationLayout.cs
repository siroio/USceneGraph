using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace USceneGraph.Unity.Editor
{
    // A column per route distance, a separate row band per session. Positions are
    // suggestions until the user explicitly chooses AutoLayout or moves a node.
    internal static class NavigationLayout
    {
        internal static Dictionary<string, Vector2> Positions(NavigationCatalogAsset asset)
        {
            var columns = new Dictionary<string, int>();
            var queue = new Queue<string>();
            foreach (var spec in asset.screens.Where(s => s.root && !s.Modal))
                if (columns.TryAdd(spec.id, 0)) queue.Enqueue(spec.id);
            var outgoing = asset.routes.ToLookup(r => r.from);
            while (queue.Count > 0)
            {
                var id = queue.Dequeue();
                foreach (var link in outgoing[id])
                    if (columns.TryAdd(link.to, columns[id] + 1)) queue.Enqueue(link.to);
            }

            var parents = new Dictionary<string, string>();
            foreach (var session in asset.sessions) parents.TryAdd(session.id, session.parent);
            string Path(string id)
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

            var positions = new Dictionary<string, Vector2>();
            var rows = new Dictionary<int, int>();
            var groups = asset.screens.OrderBy(s => s.Modal).GroupBy(s => s.session)
                .Select(g => (Screens: g, Name: Path(g.Key)))
                .OrderBy(g => string.IsNullOrEmpty(g.Name)).ThenBy(g => g.Name, StringComparer.Ordinal).ToList();
            var maxDepth = groups.Count == 0 ? 0 : groups.Max(g => g.Name.Count(c => c == '/'));
            int bottom = 0, rootTop = 0, first = int.MaxValue, last = 0;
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
                    rows[column] = row + 302 + outgoing[screen.id].Count() * 28;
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
    }
}
