using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace USceneGraph.Unity.Editor
{
    /// <summary>グラフに含める範囲を指定する表示モード。</summary>
    internal enum GraphArea
    {
        /// <summary>選択された接続種別を使って全体を表示する。</summary>
        All,

        /// <summary>選択したノードと直接接続した相手を表示する。</summary>
        Nearby,

        /// <summary>編集時の必須依存または実行時の保持経路をたどる。</summary>
        Owners,

        /// <summary>検査で問題が見つかったノードと隔離中のシーンを表示する。</summary>
        Problems
    }

    /// <summary>グラフと一覧に適用する検索条件、接続種別、表示範囲。</summary>
    internal sealed class GraphQuery
    {
        /// <summary>シーン、スコープ、参照情報に照合する自由入力の検索語。</summary>
        internal string Text = "";

        /// <summary>必須の依存を表示するか。</summary>
        internal bool Dependencies = true;

        /// <summary>先読み候補への線を表示するか。</summary>
        internal bool Preloads = true;

        /// <summary>編集用の端子や入力欄を表示するか。</summary>
        internal bool Authoring;

        /// <summary>シリアライズされた参照、読み取り、監視を表示するか。</summary>
        internal bool References = true;

        /// <summary>実際の保持要求を表示するか。</summary>
        internal bool Claims = true;

        /// <summary>検索語がないときに使うグラフの表示範囲。</summary>
        internal GraphArea Area;

        /// <summary>現在選択されている関係の種類に該当する接続か判定する。</summary>
        internal bool Shows(GraphEdge edge) => edge.IsReference ? References :
            edge.Kind == Relation.Preload ? Preloads :
            (Claims && edge.Demand != null) || (Dependencies && edge.Kind == Relation.Dependency);

        /// <summary>大文字小文字を区別せず検索し、キーの完全一致と前方一致を優先する。</summary>
        internal static IEnumerable<GraphNode> Matches(IEnumerable<GraphNode> nodes, string text)
        {
            var term = text?.Trim();
            if (string.IsNullOrEmpty(term)) return nodes;
            return nodes.Where(n => n.Matches(term))
                .OrderByDescending(n => string.Equals(n.Key, term, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(n => n.Key.StartsWith(term, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>描画件数で制限する前の全ノードを検索し、一致したノードの直接の接続先も返す。</summary>
        internal IEnumerable<GraphNode> Filter(GraphDocument doc, GraphNode selected, GraphNode[] matches)
        {
            var visible = doc.Nodes.Where(n => !n.IsScope || n == selected || n.Outgoing.Any(Shows));
            if (matches != null)
            {
                var results = matches.Concat(matches.SelectMany(Neighbors));
                if (selected != null && matches.Length > GraphLayout.Limit && Array.IndexOf(matches, selected) >= 0)
                    return new[] { selected }.Concat(Neighbors(selected)).Concat(results);
                return results;
            }
            if (Area == GraphArea.Problems) return doc.Nodes.Where(n => n.IsProblem);
            if (selected != null && Area == GraphArea.Nearby)
                return new[] { selected }.Concat(Neighbors(selected));
            if (selected != null && Area == GraphArea.Owners)
                return Trace(selected);

            return visible.OrderByDescending(n => n == selected).ThenByDescending(n => n.IsProblem)
                .ThenByDescending(n => n.IsPresent || n.IsScope).ThenBy(n => n.Path, StringComparer.Ordinal);
        }

        /// <summary>表示対象の入出力に直接つながるノードを列挙する。</summary>
        private IEnumerable<GraphNode> Neighbors(GraphNode node) =>
            node.Incoming.Where(Shows).Select(e => e.From).Concat(node.Outgoing.Where(Shows).Select(e => e.To));

        /// <summary>編集時は必須の依存先を、再生中は選んだシーンの保持元またはスコープの保持先をたどる。</summary>
        internal static IEnumerable<GraphNode> Trace(GraphNode selected)
        {
            bool edit = !selected.IsScope && selected.State == null;
            return Walk(new[] { selected }, selected.IsScope || edit, edit);
        }

        /// <summary>起点と必須の依存先を重複なく列挙する。</summary>
        internal static IEnumerable<GraphNode> Required(IEnumerable<GraphNode> roots) =>
            Walk(roots, downstream: true, edit: true);

        /// <summary>調べる方向と関係を限定して幅優先で探索し、循環があっても同じノードを再訪しない。</summary>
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

    /// <summary>グラフ上で同じ線にまとめる接続。個々の要求は元のグラフに残る。</summary>
    internal sealed class WireGroup
    {
        /// <summary>表示する端子と線の内容を決める代表の接続。</summary>
        internal GraphEdge Edge;

        /// <summary>同じ線で表す接続の件数。</summary>
        internal int Count;
    }

    /// <summary>GraphView のノード位置と描画する線を決める。絞り込みは診断データや保存済みの位置を変更しない。</summary>
    internal sealed class GraphLayout
    {
        /// <summary>一度にキャンバスへ置くノード数の上限。</summary>
        internal const int Limit = 150;

        /// <summary>表示件数で制限する前の直接一致。隣接ノードは検索巡回に含めない。</summary>
        internal readonly GraphNode[] Matches;

        /// <summary>各ノードに割り当てたグラフ座標上の矩形。</summary>
        internal readonly Dictionary<GraphNode, Rect> Boxes = new();

        /// <summary>描画する接続を端子の縦位置に合わせて並べた一覧。</summary>
        internal readonly List<WireGroup> Edges;

        /// <summary>絞り込み後に最初に選択できるノード。</summary>
        internal readonly GraphNode First;

        /// <summary>描画上限を超えて省略した線の数。</summary>
        internal readonly int OmittedWires;

        /// <summary>描画上限を超えて省略したノードの数。</summary>
        internal readonly int Omitted;

        /// <summary>ノードの左右の端子を収めるために必要な行数。</summary>
        private readonly Dictionary<GraphNode, int> _ports = new();

        /// <summary>一つの保持経路だけを表示するときの保持元から対象までの並び。</summary>
        private GraphNode[] _steps;

        /// <summary>保持経路を幅の狭いウィンドウ向けの配置にしているか。</summary>
        private bool _stacked;

        /// <summary>選択した保持経路だけを表示する一時的な配置か。</summary>
        internal bool SingleRoute => _steps != null;

        /// <summary>表示範囲を決め、選択中の関係と問題を優先して端子やノードに必要な領域を割り当てる。</summary>
        internal GraphLayout(GraphDocument doc, GraphQuery query, GraphNode selected, RetentionReason route = null)
        {
            if (route == null && !string.IsNullOrWhiteSpace(query.Text))
                Matches = GraphQuery.Matches(doc.Nodes, query.Text).ToArray();
            var filtered = route != null ? route.Links.Select(e => e.From).Append(selected).Reverse().ToList()
                : query.Filter(doc, selected, Matches).Distinct().ToList();
            First = filtered.FirstOrDefault();
            Omitted = Math.Max(0, filtered.Count - Limit);
            var nodes = new HashSet<GraphNode>(filtered.Take(Limit));
            bool trace = query.Area == GraphArea.Owners && string.IsNullOrWhiteSpace(query.Text);
            bool Include(GraphEdge e) => trace
                ? (doc.Sample != null ? e.Demand != null : e.Kind == Relation.Dependency)
                : query.Shows(e);

            var groups = GroupWires(route?.Links ?? doc.Edges, nodes, Include);
            const int maxWires = 450;
            OmittedWires = Math.Max(0, groups.Count - maxWires);
            Edges = OmittedWires == 0 ? groups : groups
                .OrderByDescending(g => g.Edge.From == selected || g.Edge.To == selected)
                .ThenByDescending(g => g.Edge.Invalid || g.Edge.Demand != null).Take(maxWires).ToList();
            CountPorts();

            if (route != null)
            {
                _steps = filtered.Take(Limit).Reverse().ToArray();
                PlaceRoute(false);
                return;
            }

            PlaceScenes(nodes, query.Authoring);
            PlaceScopes(nodes, Include);
            Edges = Edges.OrderBy(w => CenterY(w.Edge.From))
                .ThenBy(w => CenterY(w.Edge.To)).ThenBy(w => w.Edge.Kind).ToList();
        }

        /// <summary>描画上同じに見える線だけを束ねる。保持経路を表示する場合は選択された要求に属する辺だけを使う。</summary>
        private static List<WireGroup> GroupWires(IEnumerable<GraphEdge> links, HashSet<GraphNode> nodes,
            Func<GraphEdge, bool> include)
        {
            return links.Where(edge => nodes.Contains(edge.From) && nodes.Contains(edge.To) && include(edge))
                .GroupBy(e => (e.From, e.To, e.Kind, e.Demand?.Mode, e.Pending, e.Invalid))
                .Select(g => new WireGroup { Edge = g.First(), Count = g.Count() }).ToList();
        }

        /// <summary>左右の端子のうち、より多くの行が必要な側に合わせて各ノードの高さを確保する。</summary>
        private void CountPorts()
        {
            foreach (var count in Edges.GroupBy(w => w.Edge.From)) _ports[count.Key] = count.Count();
            foreach (var count in Edges.GroupBy(w => w.Edge.To))
                _ports[count.Key] = Math.Max(_ports.GetValueOrDefault(count.Key), count.Count());
        }

        /// <summary>グループの枠に他のシーンが入り込まないよう、同じグループを連続する列に置く。</summary>
        private void PlaceScenes(HashSet<GraphNode> nodes, bool authoring)
        {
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
                        .ThenByDescending(n => n.Outgoing.Any(e => e.IsReference))
                        .ThenBy(n => n.Key, StringComparer.Ordinal);
                    if (authoring) Place(sorted, x, 250, 142, 48);
                    else Place(sorted, x, 250, 84, 54);
                    x += 350;
                }
            }
        }

        /// <summary>保存済みの位置を優先して、接続先を並べる基準となる縦方向の中心を返す。</summary>
        private float CenterY(GraphNode node) => node.Layout.positioned
            ? node.Layout.position.y + Boxes[node].height / 2 : Boxes[node].center.y;

        /// <summary>保持元を左端の列に並べる。同じシーンへの複数の要求は一つの配置先として中心を計算する。</summary>
        private void PlaceScopes(HashSet<GraphNode> nodes, Func<GraphEdge, bool> include)
        {
            float TargetY(GraphNode scope) => scope.Outgoing.Where(include).Select(e => e.To)
                .Where(Boxes.ContainsKey).Distinct().Select(CenterY).DefaultIfEmpty(float.MaxValue).Average();
            var owners = nodes.Where(n => n.IsScope).OrderBy(TargetY)
                .ThenBy(n => n.Path, StringComparer.Ordinal).ThenBy(n => n.ScopeId);
            var left = Boxes.Keys.Where(n => n.Layout.positioned).Select(n => n.Layout.position.x)
                .DefaultIfEmpty(0).Min();
            const int scopeWidth = 174;
            Place(owners, Mathf.Min(0, left) - scopeWidth - 76, scopeWidth, 62, 28);
            if (!Boxes.Keys.Any(node => node.Layout.positioned)) return;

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

        /// <summary>ペインの縦横比から保持経路の並べ方を選び、切り替えが必要なときだけ再配置する。</summary>
        internal bool ReflowRoute(float width, float height)
        {
            if (!SingleRoute) return false;
            bool stack = _steps.Length > 1 && width < _steps.Length * 225 && height > width * .53f;
            if (stack == _stacked) return false;
            PlaceRoute(stack);
            return true;
        }

        /// <summary>入力端子が直前の出力より右に来るように並べ、戻り線が次のタイトルを横切るのを避ける。</summary>
        private void PlaceRoute(bool stack)
        {
            _stacked = stack;
            float x = 0, y = 0;
            foreach (var step in _steps)
            {
                float width = step.IsScope ? 174 : 238;
                if (stack)
                {
                    bool middle = step != _steps[0] && step != _steps[_steps.Length - 1];
                    width = middle ? 196 : step.IsScope ? 122 : 168;
                }
                Boxes[step] = new Rect(x, y, width, 104);
                x += width + (stack ? 12 : 64);
                if (stack) y += step.State?.Preload != null ? 138 : 114;
            }
        }

        /// <summary>必須依存だけから最長経路に沿った列を求める。循環に含まれるノードも診断のため残す。</summary>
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

        /// <summary>端子の行数と先読み表示に必要な高さを加味して、列の中央から上下に配置する。</summary>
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
