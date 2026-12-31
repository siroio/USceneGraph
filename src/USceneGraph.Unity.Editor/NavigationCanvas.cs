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
    /// <summary>画面をノード、遷移を接続、セッションをグループとして表示・編集する GraphView。</summary>
    internal sealed class NavigationCanvas : GraphView
    {
        /// <summary>表示中の画面、経路、セッションの定義。</summary>
        private readonly NavigationCatalogAsset _asset;

        /// <summary>キャンバスの操作を検証付きのカタログ変更へ変換する編集先。</summary>
        private readonly NavigationGraphAuthoring _edit;

        /// <summary>操作を受け付けられなかった理由の通知先。</summary>
        private readonly Action<string> _report;

        /// <summary>ノードのタイトルからビューの C# を開く操作。</summary>
        private readonly Action<string> _openView;

        /// <summary>ノードに収まりきらない遷移先を詳細欄で開く操作。</summary>
        private readonly Action<string> _showRoutes;

        /// <summary>画面 ID に対応する GraphView の表示ノード。</summary>
        private readonly Dictionary<string, Node> _nodes = new();

        /// <summary>遷移先となる通常画面の入力端子。</summary>
        private readonly Dictionary<string, Port> _inputs = new();

        /// <summary>遷移元となる通常画面の出力端子。</summary>
        private readonly Dictionary<string, Port> _outputs = new();

        /// <summary>表示中の画面とその先読みの状態を更新するラベル。</summary>
        private readonly Dictionary<string, Label> _status = new();

        /// <summary>定義からの再構築中に変更通知が再び編集として適用されるのを防ぐ状態。</summary>
        private bool _building;

        /// <summary>セッションを移動し終えた位置から新しい親を判定するための座標。</summary>
        private Vector2? _dropPosition;

        /// <summary>現在カタログへの編集を受け付けられるか。</summary>
        internal readonly bool Writable;

        /// <summary>Unity 標準の移動、選択、グループ操作を設定し、編集と診断の通知を接続する。</summary>
        internal NavigationCanvas(NavigationCatalogAsset asset, Action<string> report, Action<string> openView = null,
            Action<string> showRoutes = null)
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
            _showRoutes = showRoutes;
            Writable = !EditorApplication.isPlayingOrWillChangePlaymode && GraphElements.CanEdit(asset);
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

        /// <summary>編集を試み、検証エラーをウィンドウへ報告して成否を返す。</summary>
        internal bool Apply(Action<NavigationGraphAuthoring> change)
        {
            try
            {
                if (!Writable) return false;
                change(_edit);
                _report("");
                return true;
            }
            catch (Exception error)
            {
                _report(error.Message);
                return false;
            }
        }

        /// <summary>セッションの階層を表すグループ。入れ子にできる対象を画面とセッションに限定する。</summary>
        private sealed class SessionGroup : Group
        {
            /// <summary>子の配置後に確定したヘッダー幅で、標準のタイトルを再計測する。</summary>
            internal SessionGroup()
            {
                var caption = headerContainer.Q<Label>("titleLabel");
                if (caption == null) return;
                RegisterCallback<GeometryChangedEvent>(evt =>
                {
                    if (evt.newRect.width != evt.oldRect.width)
                        caption.style.maxWidth = caption.parent.contentRect.width;
                });
            }

            /// <summary>このグラフのセッション階層に加えられる要素を判定する。</summary>
            public override bool AcceptsElement(GraphElement element, ref string reasonWhyNotAccepted)
            {
                if (element is not SessionGroup other) return base.AcceptsElement(element, ref reasonWhyNotAccepted);
                if (!Descendants(new[] { other }).Contains(this)) return true;
                reasonWhyNotAccepted = "自分自身や子セッションの中には移動できません。";
                return false;
            }

            /// <summary>生成した API からも参照するセッション ID をグループのタイトル編集から保護する。</summary>
            protected override void OnGroupRenamed(string oldName, string newName)
            {
                title = (string)userData;
            }
        }

        /// <summary>指定した要素とグループ配下の要素をまとめて列挙する。</summary>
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

        /// <summary>画面の所属先とセッションの親子関係を一度の編集にまとめる。</summary>
        private void GroupMembers(IEnumerable<GraphElement> elements, string id)
        {
            if (_building || !Writable) return;
            var members = elements.ToArray();
            var pages = members.OfType<Node>().Select(n => n.name).ToArray();
            var sections = members.OfType<SessionGroup>().Select(g => (string)g.userData).ToArray();
            if (pages.Length + sections.Length > 0) Apply(edit => edit.Reparent(pages, sections, id));
        }

        /// <summary>内側のグループから順にメンバーを登録し、外枠に子の寸法を反映させる。</summary>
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
            for (int i = order.Count - 1; i >= 0; --i)
            {
                var key = order[i];
                var group = groups[key];
                var reason = "";
                group.AddElements(members[key].Distinct().Where(e => group.AcceptsElement(e, ref reason)).ToArray());
            }
        }

        /// <summary>保存済みの配置を尊重してノード、セッション、遷移の接続を再構築する。</summary>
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

        /// <summary>親セッションをたどってルートから現在の所属先までの名前を表示する。</summary>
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

        /// <summary>画面ごとに入力権、先読み、保持の状態を更新する。</summary>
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
                label.tooltip = label.text = string.Join("　", states.Distinct());
                label.style.display = states.Count == 0 ? DisplayStyle.None : DisplayStyle.Flex;
                label.style.unityFontStyleAndWeight = active ? FontStyle.Bold : FontStyle.Normal;
            }
        }

        /// <summary>標準ノードにタイトル、遷移端子、役割と先読みの操作を配置する。</summary>
        private Node CreateScreen(Spec spec, IEnumerable<Link> links)
        {
            var node = new Node { name = spec.id, title = spec.id, userData = spec };
            node.style.width = 248;
            ConfigureTitle(node, spec);
            node.capabilities = Capabilities.Selectable | Capabilities.Collapsible | Capabilities.Ascendable;
            if (Writable)
                node.capabilities |= Capabilities.Movable | Capabilities.Groupable | Capabilities.Deletable | Capabilities.Snappable;
            if (!spec.Modal) AddRoutePorts(node, spec.id);

            var content = node.extensionContainer;
            AddScreenSummary(content, spec);
            if (Writable) AddQuickPreloads(content, spec, links);
            node.RefreshExpandedState();
            node.RefreshPorts();
            return node;
        }

        /// <summary>引数、結果型、ビューの参照先をタイトルの補足にまとめ、ダブルクリックに編集操作を割り当てる。</summary>
        private void ConfigureTitle(Node node, Spec spec)
        {
            var title = node.titleContainer.Q<Label>();
            if (title != null)
            {
                title.AddToClassList("scene-title");
                var arguments = spec.generateArguments ? "Parameter" : spec.arguments;
                var result = spec.Modal ? spec.result : spec.backResult;
                title.tooltip = spec.id + "　" + arguments + (string.IsNullOrEmpty(result) ? "" : " → " + result)
                    + (spec.viewScript ? "\n" + AssetDatabase.GetAssetPath(spec.viewScript) : "")
                    + (_openView != null ? "\nダブルクリックでビューを開く" : "");
            }
            if (_openView != null)
                node.titleContainer.RegisterCallback<ClickEvent>(evt =>
                {
                    if (evt.button == 0 && evt.clickCount == 2 && evt.target is not Toggle) _openView(spec.id);
                });
        }

        /// <summary>通常画面に遷移用の入出力端子を登録し、再生中は接続の変更を無効にする。</summary>
        private void AddRoutePorts(Node node, string id)
        {
            Port Connector(Direction direction)
            {
                var port = Port.Create<Edge>(Orientation.Horizontal, direction, Port.Capacity.Multi, typeof(ScreenDefinition));
                port.portName = direction == Direction.Input ? "In" : "Out";
                port.SetEnabled(Writable);
                return port;
            }

            node.inputContainer.Add(_inputs[id] = Connector(Direction.Input));
            node.outputContainer.Add(_outputs[id] = Connector(Direction.Output));
        }

        /// <summary>画面の役割、戻り先、必要なシーンだけを表示する。所属セッションはグループの枠で確認できる。</summary>
        private void AddScreenSummary(VisualElement content, Spec spec)
        {
            content.AddToClassList("screen-summary");
            var status = _status[spec.id] = content.Line("");
            status.name = "status-" + spec.id;
            status.style.display = DisplayStyle.None;

            void Line(string text)
            {
                if (text.Length != 0) content.Line(text).tooltip = text;
            }

            var tags = new List<string>();
            if (spec.Modal) tags.Add("モーダル");
            else if (spec.root) tags.Add("起点");
            if (spec.singleInstance) tags.Add("単一");
            if (!spec.Modal && _asset.router == RouterMode.Tree && !spec.root)
            {
                if (spec.shortcut == Shortcut.Global) tags.Add("Global");
                if (spec.shortcut == Shortcut.Scoped) tags.Add("Scoped " + spec.shortcutScope);
                if (!string.IsNullOrEmpty(spec.treeParent)) tags.Add("戻る → " + spec.treeParent);
            }
            if (!spec.Modal && spec.skipBack) tags.Add("戻り先から除外");
            Line(string.Join("　", tags));
            if (!EditorApplication.isPlayingOrWillChangePlaymode)
            {
                if (spec.scenes.Length != 0) Line("シーン　" + string.Join(", ", spec.scenes));
                if (spec.requiredServices.Length != 0) Line("サービス　" + string.Join(", ", spec.requiredServices));
            }
        }

        /// <summary>頻繁に使う先読み設定だけをノード内に置き、残りの経路は詳細欄へ案内する。</summary>
        private void AddQuickPreloads(VisualElement content, Spec spec, IEnumerable<Link> links)
        {
            foreach (var link in links.Take(NavigationLayout.QuickPreloads))
                AddPreload(content, spec, link);
            var count = links.Count();
            if (count > NavigationLayout.QuickPreloads)
                content.Add(new Button(() => _showRoutes?.Invoke(spec.id))
                {
                    name = "show-routes", text = $"遷移先をすべて表示 ({count})",
                    tooltip = "先読み " + links.Count(l => l.preload || spec.preloadAll) + " 件。詳細で各経路を編集します。"
                });
        }

        /// <summary>一つの遷移先に対して先読みの有無を確認・変更する欄を追加する。</summary>
        private void AddPreload(VisualElement content, Spec spec, Link link)
        {
            var row = content.Append(new VisualElement());
            row.AddToClassList("quick-preload");
            var toggle = row.Append(new Toggle("先読み → " + link.to)
                { name = "preload-" + link.to, value = link.preload || spec.preloadAll });
            toggle.SetEnabled(!spec.preloadAll);
            if (spec.preloadAll) toggle.tooltip = "「全遷移先を先読み」が有効です。";
            toggle.labelElement.tooltip = "先読み → " + link.to;
            var priority = row.Append(new IntegerField
                { name = "priority-" + link.to, value = link.priority, isDelayed = true, tooltip = "先読みの優先度。大きい順です。" });
            priority.style.visibility = toggle.value ? Visibility.Visible : Visibility.Hidden;
            toggle.RegisterValueChangedCallback(e =>
            {
                if (!Apply(edit => edit.SetPreload(link.from, link.to, e.newValue, priority.value)))
                    toggle.SetValueWithoutNotify(e.previousValue);
                priority.style.visibility = toggle.value ? Visibility.Visible : Visibility.Hidden;
            });
            priority.RegisterValueChangedCallback(e =>
            {
                if (!Apply(edit => edit.SetPreload(link.from, link.to, link.preload, e.newValue)))
                    priority.SetValueWithoutNotify(e.previousValue);
            });
        }

        /// <summary>逆向きの端子から、既存経路の重複や自身への接続にならない候補を返す。</summary>
        public override List<Port> GetCompatiblePorts(Port start, NodeAdapter adapter)
        {
            if (!Writable) return new List<Port>();
            return ports.ToList().Where(p => p.direction != start.direction && p.node != start.node &&
                !_asset.routes.Any(r => r.from == (p.direction == Direction.Input ? start : p).node.name &&
                    r.to == (p.direction == Direction.Output ? start : p).node.name)).ToList();
        }

        /// <summary>Unity の選択移動が終わった後で、標準のドロップ対象から除外されるセッションだけを移動先のグループへ加える。</summary>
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
                if (!target.AcceptsElement(root, ref reason))
                {
                    _report(reason);
                    return;
                }
            target.AddElements(roots);
        }

        /// <summary>GraphView からの移動、経路の接続、削除をカタログの編集へ変換する。</summary>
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

        /// <summary>接続元と接続先の組から該当する経路を選択する。</summary>
        internal void SelectRoute(string from, string to)
        {
            var edge = edges.ToList().FirstOrDefault(e => e.output.node.name == from && e.input.node.name == to);
            ClearSelection();
            if (edge != null) AddToSelection(edge);
        }

        /// <summary>指定したセッションを表すグループを選択する。</summary>
        internal void SelectSession(string id)
        {
            var group = graphElements.ToList().OfType<Group>().FirstOrDefault(g => (string)g.userData == id);
            ClearSelection();
            if (group != null) AddToSelection(group);
        }

        /// <summary>指定した画面を選択し、必要に応じて表示範囲へ移す。</summary>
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
