using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace USceneGraph.Unity.Editor
{
    internal enum GraphArea { All, Nearby, Owners, Problems }

    internal sealed class GraphQuery
    {
        internal string Text = "";
        internal bool Dependencies = true;
        internal bool Preloads = true;
        internal bool Authoring;
        internal bool References = true;
        internal bool Claims = true;
        internal GraphArea Area;

        internal bool Shows(GraphEdge edge) => edge.IsReference ? References :
            edge.Kind == Relation.Preload ? Preloads :
            (Claims && edge.Demand != null) || (Dependencies && edge.Kind == Relation.Dependency);

        internal static IEnumerable<GraphNode> Matches(IEnumerable<GraphNode> nodes, string text)
        {
            var term = text?.Trim();
            if (string.IsNullOrEmpty(term)) return nodes;
            return nodes.Where(n => n.Matches(term))
                .OrderByDescending(n => string.Equals(n.Key, term, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(n => n.Key.StartsWith(term, StringComparison.OrdinalIgnoreCase));
        }

        internal IEnumerable<GraphNode> Filter(GraphDocument doc, GraphNode selected)
        {
            var visible = doc.Nodes.Where(n => !n.IsScope || n == selected || n.Outgoing.Any(Shows));
            // Keep direct context in search results. Never use the capped canvas as the search index.
            if (!string.IsNullOrWhiteSpace(Text))
            {
                var hits = Matches(doc.Nodes, Text).ToArray();
                return hits.Concat(hits.SelectMany(Neighbors));
            }
            if (Area == GraphArea.Problems) return doc.Nodes.Where(n => n.IsProblem);
            if (selected != null && Area == GraphArea.Nearby)
                return new[] { selected }.Concat(Neighbors(selected));
            if (selected != null && Area == GraphArea.Owners)
                return Trace(selected);

            return visible.OrderByDescending(n => n == selected).ThenByDescending(n => n.IsProblem)
                .ThenByDescending(n => n.IsPresent || n.IsScope).ThenBy(n => n.Path, StringComparer.Ordinal);
        }

        private IEnumerable<GraphNode> Neighbors(GraphNode node) =>
            node.Incoming.Where(Shows).Select(e => e.From).Concat(node.Outgoing.Where(Shows).Select(e => e.To));

        internal static IEnumerable<GraphNode> Trace(GraphNode selected)
        {
            bool edit = !selected.IsScope && selected.State == null;
            return Walk(new[] { selected }, selected.IsScope || edit, edit);
        }

        internal static IEnumerable<GraphNode> Required(IEnumerable<GraphNode> roots) =>
            Walk(roots, downstream: true, edit: true);

        private static IEnumerable<GraphNode> Walk(IEnumerable<GraphNode> roots, bool downstream, bool edit)
        {
            var queue = new Queue<GraphNode>(roots.Distinct());
            var seen = new HashSet<GraphNode>(queue);
            while (queue.Count > 0)
            {
                var node = queue.Dequeue();
                yield return node;
                foreach (var edge in downstream ? node.Outgoing : node.Incoming)
                {
                    if (edit ? edge.Kind != Relation.Dependency : edge.Demand == null) continue;
                    var next = downstream ? edge.To : edge.From;
                    if (seen.Add(next)) queue.Enqueue(next);
                }
            }
        }
    }

    // Merge only equivalent visual links. The document and inspector still have each field and lease.
    internal sealed class WireGroup
    {
        internal GraphEdge Edge;
        internal int Count;
    }

    // Positions are in diagram coordinates. Filtering and layout never change the diagnostic model.
    internal sealed class GraphLayout
    {
        private const int Limit = 150;
        internal readonly Dictionary<GraphNode, Rect> Boxes = new();
        internal readonly List<WireGroup> Edges;
        internal readonly GraphNode First;
        internal readonly int OmittedWires;
        internal readonly int Omitted;
        private readonly Dictionary<GraphNode, int> _ports = new();

        private GraphNode[] _steps;
        private bool _stacked;
        internal bool SingleRoute => _steps != null;

        internal GraphLayout(GraphDocument doc, GraphQuery query, GraphNode selected, RetentionReason route = null)
        {
            // Route edges are exact snapshot objects. Two leases can have the same
            // endpoints, mode and label, and collapsing those would hide the distinction.
            var filtered = route != null ? route.Links.Select(e => e.From).Append(selected).Reverse().ToList()
                : query.Filter(doc, selected).Distinct().ToList();
            First = filtered.FirstOrDefault();
            Omitted = Math.Max(0, filtered.Count - Limit);
            var nodes = new HashSet<GraphNode>(filtered.Take(Limit));
            bool trace = query.Area == GraphArea.Owners && string.IsNullOrWhiteSpace(query.Text);
            bool Include(GraphEdge e) => trace
                ? (doc.Sample != null ? e.Demand != null : e.Kind == Relation.Dependency)
                : query.Shows(e);
            var groups = (route?.Links ?? doc.Edges).Where(e => nodes.Contains(e.From) && nodes.Contains(e.To) && Include(e))
                .GroupBy(e => (e.From, e.To, e.Kind, e.Demand?.Mode, e.Pending, e.Invalid))
                .Select(g => new WireGroup { Edge = g.First(), Count = g.Count() }).ToList();
            const int maxWires = 450;
            OmittedWires = Math.Max(0, groups.Count - maxWires);
            Edges = OmittedWires == 0 ? groups : groups
                .OrderByDescending(g => g.Edge.From == selected || g.Edge.To == selected)
                .ThenByDescending(g => g.Edge.Invalid || g.Edge.Demand != null).Take(maxWires).ToList();
            foreach (var count in Edges.GroupBy(w => w.Edge.From)) _ports[count.Key] = count.Count();
            foreach (var count in Edges.GroupBy(w => w.Edge.To))
                _ports[count.Key] = Math.Max(_ports.GetValueOrDefault(count.Key), count.Count());
            if (route != null)
            {
                _steps = filtered.Take(Limit).Reverse().ToArray();
                PlaceRoute(false);
                return;
            }
            // GraphView.Group encloses all its members. Give each group consecutive columns
            // so its bounds cannot accidentally surround a scene from another group.
            var levels = Levels(nodes);
            var blocks = levels.GroupBy(item => (Group: item.Key.Layout.group ?? "",
                    Level: string.IsNullOrEmpty(item.Key.Layout.group) ? item.Value : -1))
                .OrderBy(block => block.Max(item => item.Value))
                .ThenBy(block => block.Key.Group, StringComparer.Ordinal);
            int x = 0;
            foreach (var block in blocks)
            {
                foreach (var column in block.GroupBy(item => item.Value).OrderBy(c => c.Key))
                {
                    var sorted = column.Select(item => item.Key)
                        .OrderByDescending(n => n.Outgoing.Count(e => e.Kind == Relation.Dependency))
                        .ThenBy(n => n.Key, StringComparer.Ordinal);
                    if (query.Authoring) Place(sorted, x, 250, 142, 48);
                    else Place(sorted, x, 250, 84, 54);
                    x += 350;
                }
            }

            // Align each scope with the center of its visible targets. Repeated leases
            // on the same scene shouldn't pull the scope toward that scene.
            float CenterY(GraphNode node) => node.Layout.positioned
                ? node.Layout.position.y + Boxes[node].height / 2 : Boxes[node].center.y;
            float TargetY(GraphNode scope) => scope.Outgoing.Where(Include).Select(e => e.To)
                .Where(Boxes.ContainsKey).Distinct().Select(CenterY).DefaultIfEmpty(float.MaxValue).Average();
            var owners = nodes.Where(n => n.IsScope).OrderBy(TargetY)
                .ThenBy(n => n.Path, StringComparer.Ordinal).ThenBy(n => n.ScopeId);
            var left = Boxes.Keys.Where(n => n.Layout.positioned).Select(n => n.Layout.position.x)
                .DefaultIfEmpty(0).Min();
            Place(owners, Mathf.Min(0, left) - 292, 174, 62, 28);
            if (Boxes.Keys.Any(n => n.Layout.positioned))
            {
                float bottom = float.MinValue;
                foreach (var scope in owners)
                {
                    var box = Boxes[scope];
                    var targetY = TargetY(scope);
                    if (targetY != float.MaxValue) box.y = Mathf.Max(bottom, targetY - box.height / 2);
                    Boxes[scope] = box;
                    bottom = box.yMax + 28;
                }
            }
            // Let GraphView create its ports in visual order at both ends of each link.
            Edges = Edges.OrderBy(w => CenterY(w.Edge.From))
                .ThenBy(w => CenterY(w.Edge.To)).ThenBy(w => w.Edge.Kind).ToList();
        }

        // Only the temporary inspection view may ignore authored positions and group bounds.
        // Keep the route at a legible scale when docked in a narrow Editor tab.
        internal bool ReflowRoute(float width, float height)
        {
            if (!SingleRoute) return false;
            bool stack = _steps.Length > 1 && width < _steps.Length * 225 && height > width * .53f;
            if (stack == _stacked) return false;
            PlaceRoute(stack);
            return true;
        }

        private void PlaceRoute(bool stack)
        {
            _stacked = stack;
            float x = 0, y = 0;
            foreach (var step in _steps)
            {
                // Keep every input to the right of the preceding output. Otherwise
                // GraphView curves the wire back across the next node's title.
                float width = step.IsScope ? (stack ? 144 : 174) : (stack ? 154 : 238);
                Boxes[step] = new Rect(x, y, width, 104);
                x += width + (stack ? 12 : 64);
                if (stack) y += step.State?.Preload != null ? 138 : 114;
            }
        }

        // Longest required path, independent of observed/serialized backlinks. Cycle members
        // remain in the diagram with diagnostics even when no topological ordering exists.
        private static Dictionary<GraphNode, int> Levels(HashSet<GraphNode> nodes)
        {
            var degree = nodes.Where(n => !n.IsScope).ToDictionary(n => n,
                n => n.Incoming.Count(e => e.Kind == Relation.Dependency && nodes.Contains(e.From)));
            var levels = degree.Keys.ToDictionary(n => n, _ => 0);
            var work = new Queue<GraphNode>(degree.Keys.Where(n => degree[n] == 0));
            while (work.Count != 0)
            {
                var node = work.Dequeue();
                foreach (var edge in node.Outgoing)
                {
                    if (edge.Kind != Relation.Dependency || !degree.ContainsKey(edge.To)) continue;
                    levels[edge.To] = Math.Max(levels[edge.To], levels[node] + 1);
                    if (--degree[edge.To] == 0) work.Enqueue(edge.To);
                }
            }
            return levels;
        }

        private void Place(IEnumerable<GraphNode> nodes, float x, float width, float baseHeight, float gap)
        {
            float Height(GraphNode node) => baseHeight + 24 * _ports.GetValueOrDefault(node) +
                (node.State?.Preload == null ? 0 : 22);
            var list = nodes.ToList();
            float top = -(list.Sum(Height) + (list.Count - 1) * gap) * .5f;
            foreach (var node in list)
            {
                float height = Height(node);
                Boxes[node] = new Rect(x, top, width, height);
                top += height + gap;
            }
        }
    }
}
