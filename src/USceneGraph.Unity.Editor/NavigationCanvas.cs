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
        private readonly Action<string> _report, _openView;
        private readonly Dictionary<string, Node> _nodes = new();
        private readonly Dictionary<string, Port> _inputs = new(), _outputs = new();
        private readonly Dictionary<string, Label> _status = new();
        private bool _building;
        private Vector2? _dropPosition;
        internal readonly bool Writable;

        internal NavigationCanvas(NavigationCatalogAsset asset, Action<string> report, Action<string> openView = null)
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
            _openView = openView;
            Writable = !EditorApplication.isPlayingOrWillChangePlaymode &&
                (!EditorUtility.IsPersistent(asset) || AssetDatabase.IsOpenForEdit(asset));
            SetupZoom(ContentZoomer.DefaultMinScale, ContentZoomer.DefaultMaxScale);
            this.AddManipulator(new ContentDragger());
            this.AddManipulator(new SelectionDragger());
            this.AddManipulator(new RectangleSelector());
            RegisterCallback<MouseDownEvent>(_ => _dropPosition = null, TrickleDown.TrickleDown);
            RegisterCallback<MouseUpEvent>(evt =>
            {
                if (evt.button == 0) _dropPosition = evt.mousePosition;
            }, TrickleDown.TrickleDown);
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

        private sealed class SessionGroup : Group
        {
            // Keep Unity's normal group drop, layout and selection handling. The public
            // acceptance hook admits only our own session subtrees, never arbitrary scopes.
            public override bool AcceptsElement(GraphElement element, ref string reasonWhyNotAccepted)
            {
                if (element is not SessionGroup other) return base.AcceptsElement(element, ref reasonWhyNotAccepted);
                if (!Descendants(new[] { other }).Contains(this)) return true;
                reasonWhyNotAccepted = "自分自身や子セッションの中には移動できません。";
                return false;
            }

            protected override void OnGroupRenamed(string oldName, string newName)
            {
                // Session identifiers are referenced by the generated API.
                title = (string)userData;
            }
        }

        private static IEnumerable<GraphElement> Descendants(IEnumerable<GraphElement> roots)
        {
            var stack = new Stack<GraphElement>(roots);
            var seen = new HashSet<GraphElement>();
            while (stack.Count > 0)
            {
                var item = stack.Pop();
                if (!seen.Add(item)) continue;
                yield return item;
                if (item is Group group)
                    foreach (var child in group.containedElements) stack.Push(child);
            }
        }

        private void GroupMembers(IEnumerable<GraphElement> elements, string id)
        {
            if (_building || !Writable) return;
            var members = elements.ToArray();
            var pages = members.OfType<Node>().Select(n => n.name).ToArray();
            var sections = members.OfType<SessionGroup>().Select(g => (string)g.userData).ToArray();
            if (pages.Length + sections.Length > 0) Apply(edit => edit.Reparent(pages, sections, id));
        }

        private void RenderSessions()
        {
            var parents = new Dictionary<string, string>();
            foreach (var session in _asset.sessions) parents.TryAdd(session.id, session.parent);
            var groups = new Dictionary<string, SessionGroup>();
            var members = new Dictionary<string, List<GraphElement>>();
            var order = new List<string>();
            foreach (var screen in _asset.screens)
            {
                var id = screen.session;
                var path = new Stack<string>();
                while (!string.IsNullOrEmpty(id) && parents.ContainsKey(id) && !groups.ContainsKey(id))
                {
                    path.Push(id);
                    groups[id] = new SessionGroup
                    {
                        title = id, userData = id, tooltip = SessionPath(id),
                        capabilities = Capabilities.Selectable |
                            (Writable ? Capabilities.Movable | Capabilities.Groupable : 0)
                    };
                    members[id] = new List<GraphElement>();
                    id = parents[id];
                }
                while (path.Count != 0)
                {
                    var key = path.Pop();
                    var group = groups[key];
                    AddElement(group);
                    order.Add(key);
                    if (!string.IsNullOrEmpty(parents[key]) && members.TryGetValue(parents[key], out var list) &&
                        list != members[key]) list.Add(group);
                }
                if (!string.IsNullOrEmpty(screen.session) && members.TryGetValue(screen.session, out var bucket))
                    bucket.Add(_nodes[screen.id]);
            }
            // Populate inner groups first so Scope measures their final contents.
            for (int i = order.Count - 1; i >= 0; --i)
            {
                var key = order[i];
                var group = groups[key];
                var reason = "";
                group.AddElements(members[key].Distinct().Where(e => group.AcceptsElement(e, ref reason)).ToArray());
            }
        }

        private void Render()
        {
            _building = true;
            try
            {
                var layout = NavigationLayout.Positions(_asset);
                var outgoing = _asset.routes.ToLookup(r => r.from);
                foreach (var screen in _asset.screens.OrderBy(s => s.Modal))
                {
                    if (_nodes.ContainsKey(screen.id)) continue;
                    var node = CreateScreen(screen, outgoing[screen.id]);
                    AddElement(node);
                    _nodes.Add(screen.id, node);
                    var point = screen.positioned ? screen.position : layout[screen.id];
                    node.SetPosition(new Rect(point, new Vector2(248, 0)));
                    node.style.height = StyleKeyword.Auto;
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
                RenderSessions();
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
                    foreach (var hold in snapshot.PreloadReasons.Where(h => h.Screen == id))
                    {
                        string state = runtime?.Explain(hold.Key).Phase switch
                        {
                            ScenePhase.Active => "使用中",
                            ScenePhase.Held => "保持中",
                            ScenePhase.Loading => "読込中",
                            _ => "先読み"
                        };
                        states.Add(hold.Key.Value + " " + state);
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
            if (_openView != null)
            {
                var title = node.titleContainer.Q<Label>();
                if (title != null) title.tooltip = "ダブルクリックでビューを開く";
                node.titleContainer.RegisterCallback<ClickEvent>(evt =>
                {
                    if (evt.button == 0 && evt.clickCount == 2 && evt.target is not Toggle) _openView(spec.id);
                });
            }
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
            if (spec.viewScript) content.Line("ビュー　" + spec.viewScript.name).tooltip = AssetDatabase.GetAssetPath(spec.viewScript);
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

        // Unity 6.3 GroupDropArea excludes all Groups before calling AcceptsElement.
        // Let SelectionDragger finish the native move, then join only selected session
        // groups to the target under the pointer using Scope's normal membership API.
        private void JoinSessions(List<GraphElement> moved)
        {
            var point = _dropPosition;
            _dropPosition = null;
            if (!point.HasValue || panel == null) return;
            var selected = selection.OfType<SessionGroup>().Where(moved.Contains).ToArray();
            if (selected.Length == 0) return;
            var children = new HashSet<GraphElement>(Descendants(selected.SelectMany(g => g.containedElements)));
            var hits = new List<VisualElement>();
            panel.PickAll(point.Value, hits);
            var target = hits.OfType<SessionGroup>().FirstOrDefault(g =>
                g.GetFirstAncestorOfType<NavigationCanvas>() == this && !children.Contains(g) && !selected.Contains(g));
            if (target == null) return;
            var roots = selected.Where(g => !children.Contains(g) && !target.containedElements.Contains(g)).ToArray();
            if (roots.Length == 0) return;
            string reason = "";
            foreach (var root in roots)
                if (!target.AcceptsElement(root, ref reason)) { _report(reason); return; }
            target.AddElements(roots);
        }

        private GraphViewChange Change(GraphViewChange change)
        {
            if (_building) return change;
            if (change.movedElements != null && Writable)
            {
                var moved = change.movedElements;
                var positions = Descendants(moved).OfType<Node>()
                    .ToDictionary(n => n.name, n => new Vector2(n.style.left.value.value, n.style.top.value.value));
                if (positions.Count != 0 && Apply(edit => edit.Move(positions))) JoinSessions(moved);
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
