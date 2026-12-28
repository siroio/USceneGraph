using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Experimental.GraphView;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace USceneGraph.Unity.Editor
{
    internal sealed partial class GraphCanvas
    {
        private readonly List<Group> _groups = new();
        private SceneGraphAuthoring _edit;
        internal Action<string> OnError;

        internal void SetAuthoring(SceneGraphAuthoring edit)
        {
            _edit = edit;
            _placements.Clear();
        }

        private void ConfigureAuthoring()
        {
            graphViewChanged += OnChange;
            elementsAddedToGroup += (group, members) => Assign(members.OfType<Node>(), group.title);
            elementsRemovedFromGroup += (_, members) => Assign(members.OfType<Node>(), "");
            groupTitleChanged += RenameGroup;
            RegisterCallback<DragUpdatedEvent>(e =>
            {
                if (!CanDrop(e.target)) return;
                DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
                e.StopPropagation();
            });
            RegisterCallback<DragPerformEvent>(e =>
            {
                if (!CanDrop(e.target)) return;
                var scenes = DragAndDrop.objectReferences.OfType<SceneAsset>().ToArray();
                var point = contentViewContainer.WorldToLocal(e.mousePosition);
                if (TryEdit(edit => edit.AddScenes(scenes, point))) DragAndDrop.AcceptDrag();
                e.StopPropagation();
            });
        }

        private bool CanDrop(IEventHandler target) => _edit != null &&
            !(target is VisualElement element && (element is ObjectField || element.GetFirstAncestorOfType<ObjectField>() != null)) &&
            DragAndDrop.objectReferences.Length > 0 && DragAndDrop.objectReferences.All(item => item is SceneAsset);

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

        private static GraphNode Model(Node node) => (GraphNode)node.userData;

        public override List<Port> GetCompatiblePorts(Port startPort, NodeAdapter adapter)
        {
            if (_edit == null || startPort.userData is not SceneLink kind) return new List<Port>();
            var excluded = _edit.Incompatible(Model(startPort.node).Key, kind, startPort.direction == Direction.Output);
            return ports.ToList().Where(p => p.direction != startPort.direction && Equals(p.userData, kind) &&
                !excluded.Contains(Model(p.node).Key)).ToList();
        }

        private GraphViewChange OnChange(GraphViewChange change)
        {
            if (_synchronizing) return change;
            if (change.movedElements != null)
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
            // Never translate removal of a diagnostic edge into a change to a component or a runtime.
            removed.RemoveAll(e => _edit == null || (e.capabilities & Capabilities.Deletable) == 0);
            var keys = new HashSet<string>(removed.OfType<Node>().Select(n => Model(n).Key));
            if (keys.Count > 0 && !TryEdit(edit => edit.RemoveScenes(keys)))
            {
                removed.Clear();
                return change;
            }
            if (keys.Count > 0)
            {
                // GraphView also detaches deleted nodes from their groups. Do not translate
                // that notification into a second catalog edit on already removed keys.
                foreach (var group in _groups)
                {
                    var deleted = group.containedElements.OfType<Node>().Where(n => keys.Contains(Model(n).Key)).ToList();
                    if (deleted.Count > 0) group.RemoveElementsWithoutNotification(deleted);
                }
            }
            foreach (var edge in removed.OfType<Edge>())
            {
                if (edge.output?.userData is not SceneLink kind || edge.input == null) continue;
                var source = Model(edge.output.node).Key;
                var target = Model(edge.input.node).Key;
                if (!keys.Contains(source) && !keys.Contains(target))
                    TryEdit(edit => edit.Disconnect(source, target, kind));
            }
            return change;
        }

        private void Remember(IEnumerable<Node> moved)
        {
            var positions = new Dictionary<string, Vector2>();
            foreach (var node in moved)
            {
                // Node.SetPosition writes the inline style immediately. GetPosition reads the
                // previous resolved layout until UI Toolkit runs its next layout pass.
                var position = new Vector2(node.style.left.value.value, node.style.top.value.value);
                if (_edit == null) _placements[node.name] = position;
                else if (!Model(node).Missing) positions[Model(node).Key] = position;
            }
            if (positions.Count > 0) TryEdit(edit => edit.Move(positions));
        }

        private void RemoveGroups()
        {
            foreach (var group in _groups)
            {
                group.RemoveElementsWithoutNotification(group.containedElements.ToList());
                RemoveElement(group);
            }
            _groups.Clear();
        }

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

        private void Assign(IEnumerable<Node> members, string title)
        {
            if (_edit == null || _synchronizing) return;
            var nodes = members.Where(n => !Model(n).Missing).ToArray();
            if (nodes.Length == 0) return;
            TryEdit(edit => edit.SetGroup(nodes.Select(n => Model(n).Key), title));
        }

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

        private Node[] SelectedNodes() => selection.OfType<Node>().Concat(selection.OfType<Group>()
            .SelectMany(g => g.containedElements.OfType<Node>())).Distinct().Where(n => !Model(n).Missing).ToArray();

        internal void GroupSelection()
        {
            if (_edit == null) return;
            var selected = SelectedNodes();
            if (selected.Length == 0) return;
            string name = _edit.NextGroupName();
            Remember(selected);
            Assign(selected, name);
        }

        internal void UngroupSelection() => Assign(SelectedNodes(), "");

        public override void BuildContextualMenu(ContextualMenuPopulateEvent evt)
        {
            base.BuildContextualMenu(evt);
            if (_edit == null || SelectedNodes().Length == 0) return;
            evt.menu.AppendSeparator();
            evt.menu.AppendAction("グループにまとめる", _ => GroupSelection());
            evt.menu.AppendAction("グループから外す", _ => UngroupSelection());
        }

        private void AddFields(Node node, GraphNode model, GraphQuery query)
        {
            if (query.Dependencies) GraphWire.AddConnectors(node, SceneLink.Required);
            if (query.Preloads) GraphWire.AddConnectors(node, SceneLink.Preload);
            var body = node.extensionContainer.Part("fields");
            var key = body.Append(new TextField("キー")
            {
                name = "key", value = model.Key, isDelayed = true,
                tooltip = "カタログ内の接続も更新します。シーン内とコード内のキーは別途更新してください。"
            });
            key.RegisterValueChangedCallback(e =>
            {
                if (!TryEdit(edit => edit.Rename(model.Key, e.newValue))) key.SetValueWithoutNotify(model.Key);
            });
            var scene = body.Append(new ObjectField("シーン")
            {
                name = "asset", objectType = typeof(SceneAsset), allowSceneObjects = false,
                value = AssetDatabase.LoadAssetAtPath<SceneAsset>(model.Path)
            });
            scene.RegisterValueChangedCallback(e =>
            {
                if (!TryEdit(edit => edit.SetScene(model.Key, (SceneAsset)e.newValue))) scene.SetValueWithoutNotify(e.previousValue);
            });
            var estimate = body.Append(new IntegerField("見積 MiB")
            {
                name = "estimate", value = model.EstimatedMiB, isDelayed = true,
                tooltip = "このシーン単体の追加メモリ。0 は未設定です。"
            });
            var priority = body.Append(new IntegerField("優先度")
            {
                name = "priority", value = model.Priority, isDelayed = true, tooltip = "同じ距離では大きい値から先読みします。"
            });
            estimate.RegisterValueChangedCallback(e =>
            {
                if (!TryEdit(edit => edit.SetEstimate(model.Key, e.newValue, priority.value)))
                    estimate.SetValueWithoutNotify(e.previousValue);
            });
            priority.RegisterValueChangedCallback(e => TryEdit(edit => edit.SetEstimate(model.Key, estimate.value, e.newValue)));
        }
    }
}
