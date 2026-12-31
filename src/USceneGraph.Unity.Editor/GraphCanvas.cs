using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor.Experimental.GraphView;
using UnityEngine;
using UnityEngine.UIElements;

namespace USceneGraph.Unity.Editor
{
    /// <summary>Unity の GraphView を使い、索引や所有権の診断から独立してノードと接続を表示する。</summary>
    internal sealed partial class GraphCanvas : GraphView
    {
        /// <summary>グラフ上の識別子から再利用する表示ノードを引く索引。</summary>
        private readonly Dictionary<string, Node> _nodes = new();

        /// <summary>閲覧中にユーザーが動かした、カタログには保存しない座標。</summary>
        private readonly Dictionary<string, Vector2> _placements = new();

        /// <summary>ユーザーが選択したノード ID の通知先。</summary>
        private readonly Action<string> _select;

        /// <summary>現在表示している範囲のノードと接続の配置。</summary>
        private GraphLayout _layout;

        /// <summary>表示更新による選択や移動の通知をユーザー操作として扱わないための状態。</summary>
        private bool _synchronizing;

        /// <summary>ユーザーが手動で画角を変更するまで自動調整を続けるか。</summary>
        private bool _autoFrame = true;

        /// <summary>自動調整による座標変更と手動のパンやズームを区別する状態。</summary>
        private bool _framing;

        /// <summary>次のレイアウト確定後に画角の調整を予約済みか。</summary>
        private bool _framePending;

        /// <summary>全体を収める表示をユーザーが明示的に選んだか。</summary>
        private bool _overview;

        /// <summary>全体表示で文字が小さくなる場合に優先するノードの識別子。</summary>
        private string _focusId;

        /// <summary>ミニマップの手動指定。未指定なら表示範囲から決める。</summary>
        private bool? _mapPreference;

        /// <summary>グラフ内の現在地を示す GraphView 標準のミニマップ。</summary>
        private MiniMap _map;

        /// <summary>ミニマップの表示状態をツールバーに反映する通知先。</summary>
        internal Action<bool> MapVisibilityChanged;

        /// <summary>GraphView 標準のズーム、移動、選択を設定してパネルに通知を接続する。</summary>
        internal GraphCanvas(Action<string> select, Action<float> zoomChanged)
        {
            _select = select;
            name = "canvas";
            style.flexGrow = 1;
            SetupZoom(ContentZoomer.DefaultMinScale, ContentZoomer.DefaultMaxScale);
            this.AddManipulator(new ContentDragger());
            this.AddManipulator(new SelectionDragger());
            this.AddManipulator(new RectangleSelector());
            viewTransformChanged += graph =>
            {
                if (!_framing) _autoFrame = false;
                EnableInClassList("zoomed-out", graph.scale < .88f);
                zoomChanged(graph.scale);
            };
            RegisterCallback<GeometryChangedEvent>(OnResize);
            ConfigureAuthoring();
        }

        /// <summary>Unity の選択処理を維持し、追加したシーンを詳細欄に通知する。</summary>
        public override void AddToSelection(ISelectable item)
        {
            base.AddToSelection(item);
            if (!_synchronizing && item is Node node) _select(node.name);
        }

        /// <summary>既存のノードを再利用して表示を更新し、復元できる選択と手動の画角を維持する。</summary>
        internal void Show(GraphLayout plan, GraphQuery query, GraphNode selected, bool reset, bool fit)
        {
            _synchronizing = true;
            try
            {
                if (reset) _placements.Clear();
                bool initial = _nodes.Count == 0;
                bool topologyChanged = plan?.Edges.Count != _layout?.Edges.Count ||
                    plan?.Boxes.Count != _nodes.Count;
                _layout = plan;
                var previousSelection = !reset && _edit != null ? selection.OfType<Node>().ToList() : null;
                ClearObsoleteElements(plan);
                if (plan == null || plan.Boxes.Count == 0)
                {
                    ShowMap(false);
                    return;
                }

                if (plan.SingleRoute) plan.ReflowRoute(contentRect.width, contentRect.height);
                foreach (var pair in plan.Boxes)
                    UpdateNode(pair.Key, pair.Value, query, plan.SingleRoute);

                RefreshConnections(plan, query);
                RestoreSelection(previousSelection, selected);

                if (fit || reset || initial) _overview = false;
                if (fit || reset || initial || (_autoFrame && topologyChanged)) ScheduleFrame();
            }
            finally { _synchronizing = false; }
        }

        /// <summary>描画のたびに接続とグループを外し、表示対象から消えたノードだけを破棄する。</summary>
        private void ClearObsoleteElements(GraphLayout plan)
        {
            ClearSelection();
            RemoveGroups();
            foreach (var edge in edges.ToList())
            {
                edge.input?.Disconnect(edge);
                edge.output?.Disconnect(edge);
                RemoveElement(edge);
            }
            var visible = plan == null ? new HashSet<string>() : new HashSet<string>(plan.Boxes.Keys.Select(n => n.Id));
            foreach (var id in _nodes.Keys.Where(id => !visible.Contains(id)).ToList())
            {
                RemoveElement(_nodes[id]);
                _nodes.Remove(id);
            }
        }

        /// <summary>ノードを再利用し、現在の編集権限、接続端子と位置を反映する。</summary>
        private void UpdateNode(GraphNode model, Rect box, GraphQuery query, bool singleRoute)
        {
            if (!_nodes.TryGetValue(model.Id, out var node))
            {
                node = new Node { name = model.Id };
                node.RegisterCallback<GeometryChangedEvent>(OnResize);
                node.titleContainer.Q<Label>()?.AddToClassList("scene-title");
                AddElement(node);
                _nodes.Add(model.Id, node);
            }
            bool editable = _edit != null && !model.IsScope && !model.Missing;
            node.userData = model;
            node.capabilities = Capabilities.Selectable | Capabilities.Movable | Capabilities.Ascendable |
                Capabilities.Snappable | Capabilities.Collapsible;
            if (editable) node.capabilities |= Capabilities.Deletable | Capabilities.Groupable;
            node.mainContainer.Q<Port>("reference-in")?.RemoveFromHierarchy();
            node.inputContainer.Clear();
            node.outputContainer.Clear();
            node.extensionContainer.Clear();
            node.tooltip = model.Path + (model.IsProblem ? "\n" + string.Join("\n", model.Problems) : "");
            node.title = (model.IsProblem ? "!  " : "") + model.Key;
            if (editable)
            {
                if (query.Dependencies) GraphWire.AddConnectors(node, SceneLink.Required);
                if (query.Preloads) GraphWire.AddConnectors(node, SceneLink.Preload);
            }
            PopulateNode(node, model, singleRoute, editable);
            if (!singleRoute)
            {
                if (model.Layout.positioned) box.position = model.Layout.position;
                if (!editable && _placements.TryGetValue(model.Id, out var saved)) box.position = saved;
            }
            node.style.width = box.width;
            node.SetPosition(box);
        }

        /// <summary>未登録、所有者、編集用、実行中の表示を分ける。単一経路の表示では保持しない監視者数をツールチップに残す。</summary>
        private static void PopulateNode(Node node, GraphNode model, bool singleRoute, bool editable)
        {
            var body = node.extensionContainer;
            if (model.Missing) body.Line("カタログに未登録", "node-info");
            else if (model.IsScope)
            {
                int slash = model.Path.LastIndexOf('/');
                int from = slash > 0 ? model.Path.LastIndexOf('/', slash - 1) + 1 : 0;
                string parent = slash > 0 ? model.Path.Substring(from, slash - from) : "";
                node.tooltip = $"Scope #{model.ScopeId}　" + node.tooltip;
                var caption = singleRoute && slash > 0 ? $"親　{parent}" : $"Scope #{model.ScopeId}　{parent}".TrimEnd();
                var scope = body.Line(caption, "node-info");
                scope.AddToClassList("scope-path");
                scope.tooltip = node.tooltip;
            }
            else if (model.State == null)
            {
                string name = GraphElements.SceneName(model.Path);
                body.Line(name + (model.Index?.Unsaved == true ? "  (未保存)" : ""), "node-info").tooltip = model.Path;
                if (editable && model.EstimatedMiB > 0)
                    body.Line($"{model.EstimatedMiB} MiB" + (model.Priority == 0 ? "" : $"　優先度 {model.Priority}"), "node-info");
            }
            else
            {
            var status = body.Line(GraphElements.Summary(model.State, !singleRoute), "node-info");
            if (singleRoute) status.tooltip = GraphElements.Summary(model.State);
                if (model.State.Preload is ScenePreload preload)
                    body.Line($"{GraphElements.PreloadState(preload)}    {preload.Source} から {preload.Distance} 段", "node-info");
            }
        }

        /// <summary>ノード位置の確定後に接続を引き直し、ラベル、ポート、グループを更新する。</summary>
        private void RefreshConnections(GraphLayout plan, GraphQuery query)
        {
            foreach (var wire in plan.Edges)
            {
                var from = _nodes[wire.Edge.From.Id];
                var to = _nodes[wire.Edge.To.Id];
                var vertical = wire.Edge.IsReference && CanLinkVertically(from, to);
                AddElement(GraphWire.Connect(from, to, wire, query, vertical));
            }
            foreach (var node in _nodes.Values)
            {
                GraphWire.FitLabels(node);
                node.RefreshExpandedState();
                node.RefreshPorts();
            }
            if (!plan.SingleRoute) AddGroups();
        }

        /// <summary>選択の中心が残っている場合は、表示範囲内の複数選択も復元する。</summary>
        private void RestoreSelection(List<Node> previousSelection, GraphNode selected)
        {
            Highlight(selected);
            if (previousSelection == null || previousSelection.Count <= 1 ||
                !previousSelection.Any(node => node.name == selected?.Id)) return;
            foreach (var node in previousSelection)
                if (_nodes.ContainsKey(node.name) && !selection.Contains(node)) AddToSelection(node);
        }

        /// <summary>二つのノードの相対位置から縦方向の端子で接続できるか判定する。</summary>
        private bool CanLinkVertically(Node from, Node to)
        {
            var x = from.style.left.value.value;
            var start = from.style.top.value.value;
            var end = to.style.top.value.value;
            if (x != to.style.left.value.value || start >= end || to.mainContainer.Q<Port>("reference-in") != null) return false;
            float mid = x + from.style.width.value.value * .5f;
            foreach (var other in _nodes.Values)
            {
                float y = other.style.top.value.value;
                float left = other.style.left.value.value;
                if (y > start && y < end && left <= mid && mid <= left + other.style.width.value.value) return false;
            }
            return true;
        }

        /// <summary>省略されたノードや接続がなく、選択だけで表示を更新できるか。</summary>
        internal bool ShowsFullLayout => _layout is { Omitted: 0, OmittedWires: 0 };

        /// <summary>詳細欄で選択されたノードにグラフの選択表示を合わせる。</summary>
        internal void Highlight(GraphNode node)
        {
            _focusId = node?.Id;
            if (node == null || !_nodes.TryGetValue(node.Id, out var visual) || selection.Contains(visual)) return;
            bool before = _synchronizing;
            _synchronizing = true;
            try
            {
                ClearSelection();
                AddToSelection(visual);
            }
            finally { _synchronizing = before; }
        }

        /// <summary>閲覧時の一時配置をリセットし、現在の表示範囲にノードを並べ直す。</summary>
        internal void Arrange()
        {
            if (_layout == null) return;
            if (!_layout.SingleRoute) _placements.Clear();
            foreach (var pair in _layout.Boxes) _nodes[pair.Key.Id].SetPosition(pair.Value);
            if (!_layout.SingleRoute) Remember(_nodes.Values);
            ScheduleFrame();
        }

        /// <summary>選択項目への自動拡大を解除してグラフ全体を表示する。</summary>
        internal void Overview()
        {
            _overview = true;
            ScheduleFrame();
        }

        /// <summary>ミニマップの表示に関するユーザーの指定を保持して適用する。</summary>
        internal void ToggleMap(bool show)
        {
            _mapPreference = show;
            ShowMap(show && _nodes.Count > 0);
        }

        /// <summary>表示中のミニマップとツールバーの状態を揃える。</summary>
        private void ShowMap(bool show)
        {
            if (show && _map == null)
            {
                _map = new MiniMap { anchored = true, name = "overview-map" };
                _map.SetPosition(new Rect(8, 8, 134, 88));
                Add(_map);
            }
            if (_map != null) _map.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
            MapVisibilityChanged?.Invoke(show);
        }

        /// <summary>表示倍率を等倍に戻す。</summary>
        internal void ActualSize()
        {
            if (!(scale > 0)) return;
            _overview = false;
            var center = contentRect.center;
            var anchor = _focusId != null && _nodes.TryGetValue(_focusId, out var current)
                ? current : selection.OfType<Node>().FirstOrDefault();
            var position = anchor != null ? anchor.GetPosition().center :
                contentViewContainer.WorldToLocal(this.LocalToWorld(center));
            UpdateViewTransform(center - position, Vector3.one);
        }

        /// <summary>ID で指定したノードを表示領域へ移す。</summary>
        internal void Reveal(string id)
        {
            schedule.Execute(() =>
            {
                if (!_nodes.TryGetValue(id, out var node) || !selection.Contains(node)) return;
                if (worldBound.Contains(node.worldBound.min) && worldBound.Contains(node.worldBound.max)) return;
                if (selection.Count == 1) FrameSelection();
                else ActualSize();
            });
        }

        /// <summary>利用可能な幅と高さが変わったら、保持経路と画角を再調整する。</summary>
        private void OnResize(GeometryChangedEvent evt)
        {
            if (_autoFrame && (evt.oldRect.size != evt.newRect.size ||
                (evt.target is Group && evt.oldRect.position != evt.newRect.position))) ScheduleFrame();
        }

        /// <summary>端子や表示領域の実寸が得られるまで画角の調整を遅らせ、重複予約をまとめる。</summary>
        internal void ScheduleFrame()
        {
            _autoFrame = true;
            if (_nodes.Count == 0 || _framePending) return;
            _framePending = true;
            schedule.Execute(AfterLayout);
        }

        /// <summary>メンバーの外側に広がるグループの枠にも余白を取って表示範囲を求める。</summary>
        public override Rect CalculateRectToFitAll(VisualElement container)
        {
            var bounds = base.CalculateRectToFitAll(container);
            if (_groups.Count == 0) return bounds;
            const float gutter = 12f;
            return Rect.MinMaxRect(bounds.xMin - gutter, bounds.yMin - gutter, bounds.xMax + gutter, bounds.yMax + gutter);
        }

        /// <summary>実測したノードと表示領域に合わせて画角を決める。手動操作後は自動で動かさない。</summary>
        private void AfterLayout()
        {
            _framePending = false;
            if (!_autoFrame || _nodes.Count == 0) return;
            if (!(contentRect.width > 0 && contentRect.height > 0) ||
                _nodes.Values.Any(n => !(n.layout.width > 0 && n.layout.height > 0)) ||
                _groups.Any(g => !(g.layout.width > 0 && g.layout.height > 0)))
            {
                ScheduleFrame();
                return;
            }
            if (_layout.ReflowRoute(contentRect.width, contentRect.height))
            {
                foreach (var pair in _layout.Boxes)
                {
                    var node = _nodes[pair.Key.Id];
                    node.style.width = pair.Value.width;
                    GraphWire.FitLabels(node);
                    node.SetPosition(pair.Value);
                }
                ScheduleFrame();
                return;
            }
            _framing = true;
            try
            {
                FrameAll();
                bool focus = !_overview && scale < .74f && _focusId != null && _nodes.ContainsKey(_focusId);
                if (focus)
                {
                    if (selection.Count == 1 && selection[0] is Node) FrameSelection();
                    else ActualSize();
                }
                ShowMap(_mapPreference ?? focus);
            }
            finally { _framing = false; }
        }
    }
}
