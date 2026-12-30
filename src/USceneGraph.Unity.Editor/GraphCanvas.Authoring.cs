using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Experimental.GraphView;
using UnityEngine;
using UnityEngine.UIElements;

namespace USceneGraph.Unity.Editor
{
    internal sealed partial class GraphCanvas
    {
        /// <summary>グラフに表示中の Unity 標準のグループ。</summary>
        private readonly List<Group> _groups = new();

        /// <summary>編集操作を受け付けるカタログ。閲覧中は空。</summary>
        private SceneGraphAuthoring _edit;

        /// <summary>編集を受け付けられなかった理由の通知先。</summary>
        internal Action<string> OnError;

        /// <summary>編集後のグラフで選択し直すキーの通知先。</summary>
        internal Action<string> FocusAfterEdit;

        /// <summary>選択中のシーンを作業セットに追加する操作。</summary>
        internal Action AddToWorkset;

        /// <summary>挿入元と接続種別、画面座標を指定して検索ウィンドウを開く操作。</summary>
        internal Action<string, SceneLink, Vector2> OpenSearch;

        /// <summary>閲覧と編集を切り替え、前の表示に固有の一時座標をリセットする。</summary>
        internal void SetAuthoring(SceneGraphAuthoring edit)
        {
            _edit = edit;
            nodeCreationRequest = edit == null ? null : context =>
                OpenSearch?.Invoke(null, default, context.screenMousePosition);
            _placements.Clear();
        }

        /// <summary>GraphView の変更、グループ操作、アセットのドロップを編集操作に対応付ける。</summary>
        private void ConfigureAuthoring()
        {
            graphViewChanged += OnChange;
            elementsAddedToGroup += (group, members) => Assign(members.OfType<Node>(), group.title);
            elementsRemovedFromGroup += (_, members) => Assign(members.OfType<Node>(), "");
            groupTitleChanged += RenameGroup;
            RegisterCallback<DragUpdatedEvent>(e =>
            {
                if (!CanDrop()) return;
                DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
                e.StopPropagation();
            });
            RegisterCallback<DragPerformEvent>(e =>
            {
                if (!CanDrop()) return;
                var scenes = DragAndDrop.objectReferences.OfType<SceneAsset>().ToArray();
                var point = contentViewContainer.WorldToLocal(e.mousePosition);
                if (TryEdit(edit =>
                {
                    var keys = edit.AddScenes(scenes, point);
                    if (keys.Count > 0) FocusAfterEdit?.Invoke(keys[0]);
                })) DragAndDrop.AcceptDrag();
                e.StopPropagation();
            });
        }

        /// <summary>現在の編集状態でドラッグ中のシーンアセットを受け付けられるか調べる。</summary>
        private bool CanDrop() => _edit != null &&
            DragAndDrop.objectReferences.Length > 0 && DragAndDrop.objectReferences.All(item => item is SceneAsset);

        /// <summary>カタログの更新を試み、検証に失敗したら理由を表示側へ返す。</summary>
        internal bool TryEdit(Action<SceneGraphAuthoring> action)
        {
            if (_edit == null || _synchronizing) return false;
            try
            {
                action(_edit);
                return true;
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException)
            {
                OnError?.Invoke(e.Message);
                return false;
            }
        }

        /// <summary>表示用ノードが表すシーンまたはスコープを取り出す。</summary>
        private static GraphNode Model(Node node) => (GraphNode)node.userData;

        /// <summary>接続先候補から自分自身、重複、必須依存の循環を生む相手を除く。</summary>
        public override List<Port> GetCompatiblePorts(Port startPort, NodeAdapter adapter)
        {
            if (_edit == null || startPort.userData is not SceneLink kind) return new List<Port>();
            var excluded = _edit.Incompatible(Model(startPort.node).Key, kind, startPort.direction == Direction.Output);
            return ports.ToList().Where(p => p.direction != startPort.direction && Equals(p.userData, kind) &&
                !excluded.Contains(Model(p.node).Key)).ToList();
        }

        /// <summary>ユーザーが編集した接続とノードだけをカタログに反映する。診断用の線の削除や削除後のグループ通知を編集として扱わない。</summary>
        private GraphViewChange OnChange(GraphViewChange change)
        {
            if (_synchronizing) return change;
            if (change.movedElements != null && _layout?.SingleRoute != true)
            {
                var moved = change.movedElements;
                Remember(moved.OfType<Node>().Concat(moved.OfType<Group>()
                    .SelectMany(group => group.containedElements.OfType<Node>())).Distinct());
            }
            if (change.edgesToCreate != null)
                change.edgesToCreate.RemoveAll(edge =>
                {
                    if (edge.output?.userData is not SceneLink link || !Equals(edge.input?.userData, link)) return true;
                    bool added = TryEdit(edit => edit.Connect(Model(edge.output.node).Key, Model(edge.input.node).Key, link));
                    if (added) edge.capabilities = Capabilities.Deletable | Capabilities.Selectable;
                    return !added;
                });

            if (change.elementsToRemove == null) return change;
            var removed = change.elementsToRemove;
            removed.RemoveAll(e => _edit == null || (e.capabilities & Capabilities.Deletable) == 0);
            var keys = new HashSet<string>(removed.OfType<Node>().Select(n => Model(n).Key));
            if (keys.Count > 0 && !TryEdit(edit => edit.RemoveScenes(keys)))
            {
                removed.Clear();
                return change;
            }
            if (keys.Count > 0)
            {
                foreach (var group in _groups)
                {
                    var deleted = group.containedElements.OfType<Node>().Where(n => keys.Contains(Model(n).Key)).ToList();
                    if (deleted.Count > 0) group.RemoveElementsWithoutNotification(deleted);
                }
            }
            foreach (var edge in removed.OfType<Edge>().ToArray())
            {
                if (edge.output?.userData is not SceneLink kind || edge.input == null) continue;
                var source = Model(edge.output.node).Key;
                var target = Model(edge.input.node).Key;
                if (!keys.Contains(source) && !keys.Contains(target) &&
                    !TryEdit(edit => edit.Disconnect(source, target, kind))) removed.Remove(edge);
            }
            return change;
        }

        /// <summary>移動直後の座標を記録する。レイアウト確定前は GraphView が返す旧座標より直接指定された位置を優先する。</summary>
        private void Remember(IEnumerable<Node> moved)
        {
            var positions = new Dictionary<string, Vector2>();
            foreach (var node in moved)
            {
                var position = new Vector2(node.style.left.value.value, node.style.top.value.value);
                if (_edit == null) _placements[node.name] = position;
                else if (!Model(node).Missing) positions[Model(node).Key] = position;
            }
            if (positions.Count > 0) TryEdit(edit => edit.Move(positions));
        }

        /// <summary>メンバーのシーンを残したまま表示用のグループを取り除く。</summary>
        private void RemoveGroups()
        {
            foreach (var group in _groups)
            {
                group.RemoveElementsWithoutNotification(group.containedElements.ToList());
                RemoveElement(group);
            }
            _groups.Clear();
        }

        /// <summary>カタログの所属情報からグループを復元し、表示中のメンバーを登録する。</summary>
        private void AddGroups()
        {
            foreach (var members in _nodes.Values.Where(n => !string.IsNullOrWhiteSpace(Model(n).Layout.group))
                         .GroupBy(n => Model(n).Layout.group))
            {
                var group = new Group
                {
                    title = members.Key,
                    userData = members.Key,
                    capabilities = Capabilities.Selectable | Capabilities.Movable
                };
                group.RegisterCallback<GeometryChangedEvent>(OnResize);
                AddElement(group);
                _groups.Add(group);
                group.AddElements(members);
            }
        }

        /// <summary>一度の編集で複数のシーンを指定したグループに移す。</summary>
        private void Assign(IEnumerable<Node> members, string title)
        {
            if (_edit == null || _synchronizing) return;
            var nodes = members.Where(n => !Model(n).Missing).ToArray();
            if (nodes.Length == 0) return;
            TryEdit(edit => edit.SetGroup(nodes.Select(n => Model(n).Key), title));
        }

        /// <summary>見えていないメンバーにも新しいグループ名が反映されるよう定義を更新する。</summary>
        private void RenameGroup(Group group, string title)
        {
            string before = group.userData as string;
            if (_synchronizing || before == title) return;
            if (_edit == null || !TryEdit(edit => edit.RenameGroup(before, title)))
            {
                group.title = before;
                return;
            }
            group.userData = title.Trim();
        }

        /// <summary>選択中のグループに含まれるノードも展開し、重複を除く。</summary>
        private Node[] SelectedNodes() => selection.OfType<Node>().Concat(selection.OfType<Group>()
            .SelectMany(g => g.containedElements.OfType<Node>())).Distinct().Where(n => !Model(n).Missing).ToArray();

        /// <summary>選択したノードから保持元スコープを除いてシーンだけを返す。</summary>
        internal IEnumerable<GraphNode> SelectedScenes() => SelectedNodes().Select(Model).Where(n => !n.IsScope);

        /// <summary>選択中のシーンを新しいグループにまとめる。</summary>
        internal void GroupSelection()
        {
            if (_edit == null) return;
            var selected = SelectedNodes();
            if (selected.Length == 0) return;
            string name = _edit.NextGroupName();
            Remember(selected);
            Assign(selected, name);
        }

        /// <summary>選択中のシーンの所属を解除する。</summary>
        internal void UngroupSelection() => Assign(SelectedNodes(), "");

        /// <summary>現在の選択と編集可否に応じて GraphView の右クリックメニューを構成する。</summary>
        public override void BuildContextualMenu(ContextualMenuPopulateEvent evt)
        {
            base.BuildContextualMenu(evt);
            if (_edit == null) return;
            var selected = SelectedNodes();
            if (selected.Length == 0) return;
            if (selected.Length == 1)
            {
                string key = Model(selected[0]).Key;
                var screen = GUIUtility.GUIToScreenPoint(evt.mousePosition);
                evt.menu.AppendSeparator();
                evt.menu.AppendAction("必須依存を追加…", _ => OpenSearch?.Invoke(key, SceneLink.Required, screen));
                evt.menu.AppendAction("先読みを追加…", _ => OpenSearch?.Invoke(key, SceneLink.Preload, screen));
            }
            evt.menu.AppendSeparator();
            evt.menu.AppendAction("作業セットに追加", _ => AddToWorkset?.Invoke());
            evt.menu.AppendAction("グループにまとめる", _ => GroupSelection());
            evt.menu.AppendAction("グループから外す", _ => UngroupSelection());
        }

        /// <summary>画面座標または接続元を基準に、新しいノードを置くグラフ座標を求める。</summary>
        internal Vector2 InsertionPoint(string source, Vector2? screen)
        {
            if (screen.HasValue)
                return contentViewContainer.WorldToLocal(GUIUtility.ScreenToGUIPoint(screen.Value));
            var scene = source != null && _nodes.TryGetValue("scene/" + source, out var node) ? node :
                selection.OfType<Node>().FirstOrDefault();
            if (scene == null) return Vector2.zero;
            var box = scene.GetPosition();
            var slot = new Rect(box.x + 350, box.y, 260, 180);
            var visible = _nodes.Values.Select(n => n.GetPosition()).ToList();
            while (visible.Any(slot.Overlaps)) slot.y += 220;
            return slot.position;
        }
    }
}
