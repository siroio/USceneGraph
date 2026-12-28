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
                if (plan == null) return;
                foreach (var pair in plan.Boxes)
                {
                    var model = pair.Key;
                    if (!_nodes.TryGetValue(model.Id, out var node))
                    {
                        node = new Node { name = model.Id };
                        node.RegisterCallback<GeometryChangedEvent>(OnResize);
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
                    if (editable) AddFields(node, model, query);
                    else if (!model.IsScope)
                    {
                        var state = model.State;
                        node.extensionContainer.Line(state == null
                            ? System.IO.Path.GetFileName(model.Path) + (model.Index?.Unsaved == true ? "  (未保存)" : "")
                            : $"{state.Phase}    目標 {state.Target}");
                    }
                    if (model.State?.Preload is ScenePreload preload)
                        node.extensionContainer.Line($"{GraphElements.PreloadState(preload)}    {preload.Source} から {preload.Distance} 段");
                    if (!editable) node.extensionContainer.Line(GraphElements.Summary(model));
                    var box = pair.Value;
                    if (model.Layout.positioned) box.position = model.Layout.position;
                    if (!editable && _placements.TryGetValue(model.Id, out var saved)) box.position = saved;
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
                AddGroups();
                Highlight(selected);
                if (previousSelection?.Count > 1 && previousSelection.Any(n => n.name == selected?.Id))
                    foreach (var node in previousSelection)
                        if (_nodes.ContainsKey(node.name) && !selection.Contains(node)) AddToSelection(node);
                if (fit || reset || initial || (_autoFrame && topologyChanged)) ScheduleFrame();
            }
            finally { _synchronizing = false; }
        }

        internal void Highlight(GraphNode node)
        {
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
            _placements.Clear();
            foreach (var pair in _layout.Boxes) _nodes[pair.Key.Id].SetPosition(pair.Value);
            Remember(_nodes.Values);
            ScheduleFrame();
        }

        internal void Reveal(string id)
        {
            schedule.Execute(() =>
            {
                if (!_nodes.TryGetValue(id, out var node) || !selection.Contains(node)) return;
                if (!worldBound.Contains(node.worldBound.min) || !worldBound.Contains(node.worldBound.max))
                    FrameSelection();
            });
        }

        // A mode switch can leave non-zero sizes from the previous UI Toolkit layout pass.
        // Fit after the measured size changes, unless the user has taken over the viewport.
        private void OnResize(GeometryChangedEvent evt)
        {
            if (_autoFrame && evt.oldRect.size != evt.newRect.size) ScheduleFrame();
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
                _nodes.Values.Any(n => !(n.layout.width > 0 && n.layout.height > 0)))
            {
                ScheduleFrame();
                return;
            }
            _framing = true;
            try { FrameAll(); }
            finally { _framing = false; }
        }
    }
}
