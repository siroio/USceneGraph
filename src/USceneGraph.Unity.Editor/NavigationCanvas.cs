using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Experimental.GraphView;
using UnityEngine;
using UnityEngine.UIElements;
using USceneGraph.Navigation;
using Spec = USceneGraph.Unity.NavigationCatalogAsset.ScreenSpec;
using Link = USceneGraph.Unity.NavigationCatalogAsset.Link;

namespace USceneGraph.Unity.Editor
{
    internal sealed class NavigationCanvas : GraphView
    {
        private readonly NavigationCatalogAsset _asset;
        private readonly NavigationGraphAuthoring _edit;
        private readonly Action<string> _report;
        private readonly Dictionary<string, Node> _nodes = new();
        private readonly Dictionary<string, Port> _inputs = new(), _outputs = new();
        private readonly Dictionary<string, Label> _status = new();
        private bool _building;
        internal readonly bool Writable;

        internal NavigationCanvas(NavigationCatalogAsset asset, Action<string> report)
        {
            var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(
                "Packages/com.siroio.uscenegraph/USceneGraph.Unity.Editor/SceneGraph.uss");
            if (sheet) styleSheets.Add(sheet);
            AddToClassList("usg");
            AddToClassList("navigation-canvas");
            style.flexGrow = 1;
            style.minHeight = 0;
            _asset = asset;
            _edit = new NavigationGraphAuthoring(asset);
            _report = report;
            Writable = !EditorApplication.isPlayingOrWillChangePlaymode &&
                (!EditorUtility.IsPersistent(asset) || AssetDatabase.IsOpenForEdit(asset));
            SetupZoom(ContentZoomer.DefaultMinScale, ContentZoomer.DefaultMaxScale);
            this.AddManipulator(new ContentDragger());
            this.AddManipulator(new SelectionDragger());
            this.AddManipulator(new RectangleSelector());
            graphViewChanged = Change;
            Render();
            elementsAddedToGroup += (group, members) => GroupMembers(members, (string)group.userData);
            elementsRemovedFromGroup += (_, members) => GroupMembers(members, "");
        }

        internal bool Apply(Action<NavigationGraphAuthoring> change)
        {
            try
            {
                if (!Writable) return false;
                change(_edit);
                _report("");
                return true;
            }
            catch (Exception error) { _report(error.Message); return false; }
        }

        private void GroupMembers(IEnumerable<GraphElement> elements, string id)
        {
            if (_building || !Writable) return;
            var ids = elements.OfType<Node>().Select(n => n.name).ToArray();
            if (ids.Length > 0) Apply(edit => edit.AssignSession(ids, id));
        }

        private void Render()
        {
            _building = true;
            try
            {
                var columns = new Dictionary<string, int>();
                var queue = new Queue<string>();
                foreach (var spec in _asset.screens.Where(s => s.root && !s.Modal))
                    if (columns.TryAdd(spec.id, 0)) queue.Enqueue(spec.id);
                var outgoing = _asset.routes.ToLookup(r => r.from);
                while (queue.Count > 0)
                {
                    var id = queue.Dequeue();
                    foreach (var link in outgoing[id])
                        if (columns.TryAdd(link.to, columns[id] + 1)) queue.Enqueue(link.to);
                }
                var rows = new Dictionary<int, int>();
                foreach (var screen in _asset.screens.OrderBy(s => s.Modal))
                {
                    if (_nodes.ContainsKey(screen.id)) continue;
                    columns.TryGetValue(screen.id, out int column);
                    rows.TryGetValue(column, out int row);
                    var node = CreateScreen(screen, outgoing[screen.id]);
                    AddElement(node);
                    _nodes.Add(screen.id, node);
                    var point = screen.positioned ? screen.position : new Vector2(42 + column * 328, 82 + row);
                    node.SetPosition(new Rect(point, new Vector2(248, 0)));
                    node.style.height = StyleKeyword.Auto;
                    rows[column] = row + 302 + outgoing[screen.id].Count() * 28;
                }
                foreach (var link in _asset.routes)
                    if (_outputs.TryGetValue(link.from, out var from) && _inputs.TryGetValue(link.to, out var to))
                    {
                        var edge = from.ConnectTo(to);
                        edge.userData = link;
                        var spec = (Spec)from.node.userData;
                        edge.tooltip = link.from + " → " + link.to +
                            (link.preload || spec.preloadAll ? "　先読み " + link.priority : "") +
                            (link.order == TransitionOrder.Default ? "" : "　" + link.order);
                        edge.capabilities = Capabilities.Selectable | (Writable ? Capabilities.Deletable : 0);
                        AddElement(edge);
                    }
                foreach (var session in _asset.sessions)
                {
                    var members = _asset.screens.Where(s => s.session == session.id).Select(s => _nodes[s.id]).Distinct().ToList();
                    if (members.Count == 0) continue;
                    var group = new Group
                    {
                        title = SessionPath(session.id),
                        userData = session.id,
                        capabilities = Capabilities.Selectable | (Writable ? Capabilities.Movable : 0)
                    };
                    AddElement(group);
                    group.AddElements(members);
                }
            }
            finally { _building = false; }
        }

        internal string SessionPath(string id)
        {
            var segments = new Stack<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            while (!string.IsNullOrEmpty(id) && seen.Add(id))
            {
                segments.Push(id);
                id = _asset.sessions.FirstOrDefault(s => s.id == id)?.parent;
            }
            return string.Join(" / ", segments);
        }

        internal void UpdateTracking(NavigationSnapshot snapshot, SceneRuntime runtime = null)
        {
            foreach (var pair in _status)
            {
                var id = pair.Key;
                var label = pair.Value;
                var spec = (Spec)_nodes[id].userData;
                var states = new List<string>();
                bool active = false;
                if (snapshot != null)
                {
                    foreach (var entry in snapshot.Entries.Where(item => item.Screen == id))
                    {
                        active |= entry.HasInput;
                        states.Add(entry.HasInput ? "入力中" : entry.ScopeId.HasValue ? "待機" : "履歴 " + entry.Tab);
                    }
                    if (snapshot.Stage != NavigationStage.Idle && snapshot.WaitingFor == id)
                        states.Add(snapshot.Stage.ToString());
                    foreach (var item in snapshot.Resources.Where(item => item.Screen == id))
                    {
                        states.Add(item.State switch
                        {
                            ScreenResourceState.Loading => "読込中",
                            ScreenResourceState.Ready => "先読み済",
                            ScreenResourceState.Consumed => "使用済",
                            _ => "失敗 " + item.Error
                        });
                        if (item.Pins > 0) states.Add("固定 ×" + item.Pins);
                    }
                    foreach (var key in snapshot.Preloads.Where(key => spec.scenes.Contains(key.Value)))
                    {
                        var loaded = runtime?.Explain(key).Phase == ScenePhase.Held;
                        states.Add(key.Value + (loaded ? " 保持中" : " 読込中"));
                    }
                }
                label.text = string.Join("　", states.Distinct());
                label.style.display = states.Count == 0 ? DisplayStyle.None : DisplayStyle.Flex;
                label.style.unityFontStyleAndWeight = active ? FontStyle.Bold : FontStyle.Normal;
            }
        }

        private Node CreateScreen(Spec spec, IEnumerable<Link> links)
        {
            var node = new Node { name = spec.id, title = spec.id, userData = spec };
            node.style.width = 248;
            node.titleContainer.Q<Label>()?.AddToClassList("scene-title");
            node.capabilities = Capabilities.Selectable | Capabilities.Collapsible | Capabilities.Ascendable;
            if (Writable)
                node.capabilities |= Capabilities.Movable | Capabilities.Groupable | Capabilities.Deletable | Capabilities.Snappable;
            if (!spec.Modal)
            {
                Port Connector(Direction direction)
                {
                    var port = Port.Create<Edge>(Orientation.Horizontal, direction, Port.Capacity.Multi, typeof(ScreenDefinition));
                    port.portName = direction == Direction.Input ? "In" : "Out";
                    port.SetEnabled(Writable);
                    return port;
                }
                node.inputContainer.Add(_inputs[spec.id] = Connector(Direction.Input));
                node.outputContainer.Add(_outputs[spec.id] = Connector(Direction.Output));
            }
            var content = node.extensionContainer;
            content.style.paddingLeft = content.style.paddingRight = 6;
            content.style.paddingBottom = 6;
            var status = _status[spec.id] = content.Line("");
            status.name = "status-" + spec.id;
            status.style.whiteSpace = WhiteSpace.Normal;
            status.style.display = DisplayStyle.None;
            var arguments = spec.generateArguments ? "Parameter" : spec.arguments;
            var result = spec.Modal ? spec.result : spec.backResult;
            content.Line((spec.Modal ? "モーダル　" : "引数　") + arguments + (string.IsNullOrEmpty(result) ? "" : " → " + result))
                .style.whiteSpace = WhiteSpace.Normal;
            var owned = spec.scenes.Length == 0 ? "なし" : string.Join(", ", spec.scenes);
            content.Line("シーン　" + owned).style.whiteSpace = WhiteSpace.Normal;
            if (spec.requiredServices.Length > 0)
                content.Line("サービス　" + string.Join(", ", spec.requiredServices)).style.whiteSpace = WhiteSpace.Normal;
            if (!spec.Modal && (_asset.router == RouterMode.Tree || spec.skipBack))
            {
                var parent = spec.treeParent;
                if (string.IsNullOrEmpty(parent)) parent = _asset.routes.FirstOrDefault(r => r.to == spec.id)?.from;
                var back = spec.root ? "起点" : "戻る　" + (parent ?? "未設定");
                var shortcut = spec.shortcut == Shortcut.None ? "" :
                    spec.shortcut == Shortcut.Global ? "　Global" : "　Scope " + spec.shortcutScope;
                content.Line((_asset.router == RouterMode.Tree ? back + shortcut : "") +
                    (spec.skipBack ? "　戻り先から除外" : "")).style.whiteSpace = WhiteSpace.Normal;
            }
            if (!Writable)
            {
                if (!string.IsNullOrWhiteSpace(spec.session)) content.Line("セッション　" + spec.session);
                if (spec.root || spec.singleInstance) content.Line((spec.root ? "起点　" : "") + (spec.singleInstance ? "単一" : ""));
                foreach (var link in links)
                    content.Line((link.preload || spec.preloadAll ? $"先読み {link.priority}" : "遷移") + " → " + link.to);
                node.RefreshExpandedState();
                node.RefreshPorts();
                return node;
            }
            var controls = content.Append(new VisualElement());
            var options = controls.Append(new VisualElement());
            options.style.flexDirection = FlexDirection.Row;
            var root = options.Append(new Toggle(spec.Modal ? "戻るで閉じる" : "起点")
                { name = "root", value = spec.Modal ? spec.dismissOnBack : spec.root });
            var single = options.Append(new Toggle("単一") { name = "single", value = spec.singleInstance });
            root.labelElement.style.minWidth = root.labelElement.style.width = spec.Modal ? 86 : 38;
            single.labelElement.style.minWidth = single.labelElement.style.width = 38;
            void ApplyOptions(ChangeEvent<bool> e)
            {
                if (!Apply(edit => edit.SetOptions(spec.id, !spec.Modal && root.value, single.value,
                    spec.Modal ? root.value : spec.dismissOnBack))) ((Toggle)e.currentTarget).SetValueWithoutNotify(e.previousValue);
            }
            root.RegisterValueChangedCallback(ApplyOptions);
            single.RegisterValueChangedCallback(ApplyOptions);
            var choices = new List<string> { "セッションなし" };
            choices.AddRange(_asset.sessions.Select(s => s.id));
            var sessions = controls.Append(new DropdownField(choices, Math.Max(0, choices.IndexOf(spec.session))));
            sessions.RegisterValueChangedCallback(e =>
            {
                if (!Apply(edit => edit.AssignSession(new[] { spec.id }, sessions.index == 0 ? "" : e.newValue)))
                    sessions.SetValueWithoutNotify(e.previousValue);
            });
            foreach (var link in links)
            {
                var row = controls.Append(new VisualElement());
                row.style.flexDirection = FlexDirection.Row;
                row.style.alignItems = Align.Center;
                var toggle = row.Append(new Toggle("先読み → " + link.to)
                    { name = "preload-" + link.to, value = link.preload || spec.preloadAll });
                toggle.SetEnabled(!spec.preloadAll);
                toggle.style.flexGrow = 1;
                toggle.labelElement.style.minWidth = 0;
                toggle.labelElement.style.flexGrow = 1;
                toggle.labelElement.tooltip = "先読み → " + link.to;
                var priority = row.Append(new IntegerField
                    { name = "priority-" + link.to, value = link.priority, isDelayed = true, tooltip = "先読みの優先度。大きい順です。" });
                priority.style.width = 56;
                priority.SetEnabled(toggle.value);
                toggle.RegisterValueChangedCallback(e =>
                {
                    if (!Apply(edit => edit.SetPreload(link.from, link.to, e.newValue, priority.value)))
                        toggle.SetValueWithoutNotify(e.previousValue);
                    priority.SetEnabled(toggle.value);
                });
                priority.RegisterValueChangedCallback(e =>
                {
                    if (!Apply(edit => edit.SetPreload(link.from, link.to, link.preload, e.newValue)))
                        priority.SetValueWithoutNotify(e.previousValue);
                });
            }
            node.RefreshExpandedState();
            node.RefreshPorts();
            return node;
        }

        public override List<Port> GetCompatiblePorts(Port start, NodeAdapter adapter)
        {
            if (!Writable) return new List<Port>();
            return ports.ToList().Where(p => p.direction != start.direction && p.node != start.node &&
                !_asset.routes.Any(r => r.from == (p.direction == Direction.Input ? start : p).node.name &&
                    r.to == (p.direction == Direction.Output ? start : p).node.name)).ToList();
        }

        private GraphViewChange Change(GraphViewChange change)
        {
            if (_building) return change;
            if (change.movedElements != null && Writable)
            {
                var moved = change.movedElements;
                var positions = moved.OfType<Node>().Concat(moved.OfType<Group>()
                    .SelectMany(g => g.containedElements.OfType<Node>())).Distinct()
                    .ToDictionary(n => n.name, n => new Vector2(n.style.left.value.value, n.style.top.value.value));
                if (positions.Count != 0) Apply(edit => edit.Move(positions));
            }
            change.edgesToCreate?.RemoveAll(edge => !Apply(edit => edit.Connect(edge.output.node.name, edge.input.node.name)));
            if (change.elementsToRemove != null)
            {
                var removed = change.elementsToRemove;
                removed.RemoveAll(e => !Writable || e is not (Node or Edge));
                var ids = removed.OfType<Node>().Select(n => n.name).ToArray();
                var links = removed.OfType<Edge>().Select(e => (e.output.node.name, e.input.node.name)).ToArray();
                if (removed.Count != 0 && !Apply(edit => edit.Remove(ids, links))) removed.Clear();
            }
            return change;
        }

        internal void SelectRoute(string from, string to)
        {
            var edge = edges.ToList().FirstOrDefault(e => e.output.node.name == from && e.input.node.name == to);
            ClearSelection();
            if (edge != null) AddToSelection(edge);
        }

        internal void SelectSession(string id)
        {
            var group = graphElements.ToList().OfType<Group>().FirstOrDefault(g => (string)g.userData == id);
            ClearSelection();
            if (group != null) AddToSelection(group);
        }

        internal void SelectScreen(string id, bool frame = false)
        {
            ClearSelection();
            if (id != null && _nodes.TryGetValue(id, out var node))
            {
                AddToSelection(node);
                if (frame) FrameSelection();
            }
        }
    }
}
