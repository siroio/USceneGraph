using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor.Experimental.GraphView;
using UnityEngine;
using UnityEngine.UIElements;

namespace USceneGraph.Unity.Editor
{
    // Keep the Experimental.GraphView surface isolated from indexing and ownership diagnostics.
    internal sealed partial class GraphCanvas : GraphView
    {
        private readonly Dictionary<string, Node> _nodes = new();
        private readonly Dictionary<string, Vector2> _placements = new();
        private readonly Action<string> _select;
        private GraphLayout _layout;
        private bool _synchronizing;
        private bool _autoFrame = true;
        private bool _framing;
        private bool _framePending;
        private bool _overview;
        private string _focusId;
        private bool? _mapPreference;
        private MiniMap _map;
        internal Action<bool> MapVisibilityChanged;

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
                zoomChanged(graph.scale);
            };
            RegisterCallback<GeometryChangedEvent>(OnResize);
            ConfigureAuthoring();
        }

        public override void AddToSelection(ISelectable item)
        {
            base.AddToSelection(item);
            if (!_synchronizing && item is Node node) _select(node.name);
        }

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
                if (plan == null || plan.Boxes.Count == 0)
                {
                    ShowMap(false);
                    return;
                }
                // A fresh live sample brings a new layout even when the same route
                // stays selected. Keep its size stable without reframing a manual zoom.
                if (plan.SingleRoute) plan.ReflowRoute(contentRect.width, contentRect.height);
                foreach (var pair in plan.Boxes)
                {
                    var model = pair.Key;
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
                    node.inputContainer.Clear();
                    node.outputContainer.Clear();
                    node.extensionContainer.Clear();
                    node.tooltip = model.Path + (model.IsProblem ? "\n" + string.Join("\n", model.Problems) : "");
                    var title = model.IsScope ? $"{model.Key}  (Scope #{model.ScopeId})" : model.Key;
                    node.title = (model.IsProblem ? "!  " : "") + title;
                    if (editable)
                    {
                        if (query.Dependencies) GraphWire.AddConnectors(node, SceneLink.Required);
                        if (query.Preloads) GraphWire.AddConnectors(node, SceneLink.Preload);
                    }
                    var body = node.extensionContainer;
                    if (model.Missing) body.Line("カタログに未登録", "node-info");
                    else if (model.IsScope) body.Line(model.Path, "node-info");
                    else if (model.State == null)
                    {
                        string name = GraphElements.SceneName(model.Path);
                        body.Line(name + (model.Index?.Unsaved == true ? "  (未保存)" : ""), "node-info").tooltip = model.Path;
                        if (editable && model.EstimatedMiB > 0)
                            body.Line($"{model.EstimatedMiB} MiB    優先度 {model.Priority}", "node-info");
                    }
                    else
                    {
                        body.Line(GraphElements.Summary(model.State), "node-info");
                        if (model.State.Preload is ScenePreload preload)
                            body.Line($"{GraphElements.PreloadState(preload)}    {preload.Source} から {preload.Distance} 段", "node-info");
                    }
                    var box = pair.Value;
                    if (!plan.SingleRoute)
                    {
                        if (model.Layout.positioned) box.position = model.Layout.position;
                        if (!editable && _placements.TryGetValue(model.Id, out var saved)) box.position = saved;
                    }
                    node.style.width = box.width;
                    node.SetPosition(box);
                }

                foreach (var wire in plan.Edges)
                    AddElement(GraphWire.Connect(_nodes[wire.Edge.From.Id], _nodes[wire.Edge.To.Id], wire, query));
                foreach (var node in _nodes.Values)
                {
                    node.RefreshExpandedState();
                    node.RefreshPorts();
                }
                if (!plan.SingleRoute) AddGroups();
                Highlight(selected);
                if (previousSelection?.Count > 1 && previousSelection.Any(n => n.name == selected?.Id))
                    foreach (var node in previousSelection)
                        if (_nodes.ContainsKey(node.name) && !selection.Contains(node)) AddToSelection(node);
                if (fit || reset || initial) _overview = false;
                if (fit || reset || initial || (_autoFrame && topologyChanged)) ScheduleFrame();
            }
            finally { _synchronizing = false; }
        }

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

        internal void Arrange()
        {
            if (_layout == null) return;
            if (!_layout.SingleRoute) _placements.Clear();
            foreach (var pair in _layout.Boxes) _nodes[pair.Key.Id].SetPosition(pair.Value);
            if (!_layout.SingleRoute) Remember(_nodes.Values);
            ScheduleFrame();
        }

        internal void Overview()
        {
            _overview = true;
            ScheduleFrame();
        }

        internal void ToggleMap(bool show)
        {
            _mapPreference = show;
            ShowMap(show && _nodes.Count > 0);
        }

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

        // A mode switch can leave non-zero sizes from the previous UI Toolkit layout pass.
        // Fit after the measured size changes, unless the user has taken over the viewport.
        private void OnResize(GeometryChangedEvent evt)
        {
            // Group bounds can move after their children settle without changing size.
            if (_autoFrame && (evt.oldRect.size != evt.newRect.size ||
                (evt.target is Group && evt.oldRect.position != evt.newRect.position))) ScheduleFrame();
        }

        internal void ScheduleFrame()
        {
            _autoFrame = true;
            if (_nodes.Count == 0 || _framePending) return;
            _framePending = true;
            schedule.Execute(AfterLayout);
        }

        private void AfterLayout()
        {
            _framePending = false;
            if (!_autoFrame || _nodes.Count == 0) return;
            // GraphView's built-in framing needs measured ports and a non-zero viewport.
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
                    node.SetPosition(pair.Value);
                }
                ScheduleFrame();
                return;
            }
            _framing = true;
            try
            {
                FrameAll();
                // A whole-world frame in a docked tab can shrink labels to a few pixels.
                // Keep the selected scene readable and offer a deliberate full overview.
                bool focus = !_overview && scale < .74f && _focusId != null && _nodes.ContainsKey(_focusId);
                if (focus)
                {
                    // FrameSelection frames every selected node. Keep the last scene legible
                    // even for distant selections and while a tab is taking keyboard focus.
                    if (selection.Count == 1 && selection[0] is Node) FrameSelection();
                    else ActualSize();
                }
                ShowMap(_mapPreference ?? focus);
            }
            finally { _framing = false; }
        }
    }
}
