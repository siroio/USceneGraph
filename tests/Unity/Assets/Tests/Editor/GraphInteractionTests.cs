using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Experimental.GraphView;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using USceneGraph.Fixtures;
using USceneGraph.Unity;
using USceneGraph.Unity.Editor;
using Object = UnityEngine.Object;

namespace USceneGraph.Tests
{
    public sealed class GraphInteractionTests
    {
        private SceneCatalogAsset _asset;
        private GraphPanel _panel;
        private GraphCanvas _canvas;
        private Dictionary<string, IndexedScene> _index;

        [SetUp]
        public void Create()
        {
            _asset = Object.Instantiate(AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>(Paths.GraphCatalog));
            _panel = new GraphPanel(_ => { }, _ => { }, () => { });
            _panel.Mode(false, _asset);
            _index = new Dictionary<string, IndexedScene> { [Paths.East] = new SceneIndex().Read(Paths.East) };
            Refresh();
            _canvas = _panel.Q<GraphCanvas>();
        }

        private void Refresh() => _panel.Display(GraphDocument.Authoring(_asset, _index), false);
        private Node Node(string id) => _canvas.Q<Node>("scene/" + id);

        [TearDown]
        public void Remove()
        {
            Undo.ClearUndo(_asset);
            Object.DestroyImmediate(_asset);
        }

        [Test]
        public void EditablePortsUseGraphViewAndDoNotPermitReferenceEditsOrRequiredCycles()
        {
            Assert.That(_canvas.Q<Port>("out-preload"), Is.Null);
            _panel.Edit(true);
            var port = Node("A").Q<Port>("out-preload");
            var compatible = _canvas.GetCompatiblePorts(port, null);
            Assert.That(compatible, Has.Member(Node("B").Q<Port>("in-preload")));
            Assert.That(compatible, Has.No.Member(Node("A").Q<Port>("in-preload")));
            Assert.That(compatible, Has.No.Member(Node("B").Q<Port>("in-required")));
            Assert.That(_canvas.GetCompatiblePorts(Node("Terrain").Q<Port>("out-required"), null),
                Has.No.Member(Node("A").Q<Port>("in-required")));
            Assert.That(_canvas.GetCompatiblePorts(Node("A").Q<Port>("in-required"), null),
                Has.No.Member(Node("Terrain").Q<Port>("out-required")));
            var gesture = new Edge { output = port, input = Node("B").Q<Port>("in-preload") };
            _canvas.graphViewChanged(new GraphViewChange { edgesToCreate = new List<Edge> { gesture } });
            Assert.That(_asset.Build()["A"].PreloadTargets.Single().Value, Is.EqualTo("B"));
            Refresh();
            Assert.That(_canvas.edges.ToList().Count, Is.EqualTo(4));
            var drawn = _canvas.edges.ToList().Single(e => e.output.name == "out-preload");
            var reference = _canvas.edges.ToList().Single(e => e.output.portName.Contains("Door"));
            Assert.That((reference.capabilities & Capabilities.Deletable) == 0);
            Assert.That((drawn.capabilities & Capabilities.Deletable) != 0);
            _canvas.DeleteElements(new[] { drawn });
            Refresh();
            Assert.That(_asset.Build()["A"].PreloadTargets, Is.Empty);
            Assert.That(_panel.Document.Edges.Count(e => e.Kind == Relation.Serialized), Is.EqualTo(1));
            Assert.That(_canvas.edges.ToList().Count, Is.EqualTo(3));
        }

        [Test]
        public void GroupAndPositionSurviveRefreshAndAuthoringCanBeSwitchedOff()
        {
            _panel.Edit(true);
            Assert.That(Node("A").Q<ObjectField>("asset").value, Is.EqualTo(AssetDatabase.LoadAssetAtPath<SceneAsset>(Paths.East)));
            Assert.That(Node("B").Q<IntegerField>("estimate"), Is.Not.Null);
            Assert.That(_panel.Q<IntegerField>("depth"), Is.Not.Null);
            _canvas.ClearSelection();
            _canvas.AddToSelection(Node("A"));
            _canvas.AddToSelection(Node("B"));
            _canvas.GroupSelection();
            Refresh();
            var group = _canvas.Query<Group>().ToList().Single();
            Assert.That(group.containedElements.Count(), Is.EqualTo(2));
            Assert.That(group.ContainsElement(Node("A")), Is.True);
            var at = new Vector2(520, -320);
            Node("A").SetPosition(new Rect(at, new Vector2(280, 225)));
            _canvas.graphViewChanged(new GraphViewChange { movedElements = new List<GraphElement> { Node("A") } });
            Refresh();
            Assert.That(_panel.Document.Scenes["A"].Layout.position, Is.EqualTo(at));
            Assert.That(_canvas.Query<Group>().ToList().Single().containedElements.Count(), Is.EqualTo(2));
            _panel.Edit(false);
            Assert.That(Node("B").Q<IntegerField>("estimate"), Is.Null);
            Assert.That(_canvas.graphElements.ToList().All(e => (e.capabilities & Capabilities.Deletable) == 0), Is.True);
            Assert.That(_canvas.Query<Group>().ToList().Count, Is.EqualTo(1));
            Assert.That(_panel.Q<ToolbarButton>("save"), Is.Not.Null);
        }

        [Test]
        public void DependencyTraceKeepsContextWithoutCreatingEditablePortsWhenTheFilterIsOff()
        {
            _panel.Edit(true);
            var query = new GraphQuery { Authoring = true, Area = GraphArea.Owners, Dependencies = false };
            var selected = _panel.Document.Scenes["A"];
            var plan = new GraphLayout(_panel.Document, query, selected);
            _canvas.Show(plan, query, selected, false, true);
            Assert.That(Node("A").Q<Port>("out-required"), Is.Null);
            Assert.That(_canvas.edges.ToList().Single().capabilities & Capabilities.Deletable, Is.EqualTo((Capabilities)0));
        }

        [Test]
        public void DeletingAGroupedSceneKeepsItsAssetAndCanBeUndone()
        {
            _panel.Edit(true);
            var edit = new SceneGraphAuthoring(_asset);
            edit.SetGroup(new[] { "A", "B" }, "World");
            edit.Connect("B", "A", SceneLink.Preload);
            Undo.FlushUndoRecordObjects();
            Refresh();
            Undo.IncrementCurrentGroup();
            string error = null;
            _canvas.OnError = message => error = message;
            _canvas.DeleteElements(new[] { Node("A") });
            Undo.FlushUndoRecordObjects();
            Refresh();
            Assert.That(error, Is.Null);
            Assert.That(Node("A"), Is.Null);
            Assert.That(_asset.Build()["B"].PreloadTargets, Is.Empty);
            Assert.That(AssetDatabase.LoadAssetAtPath<SceneAsset>(Paths.East), Is.Not.Null);
            Undo.PerformUndo();
            Refresh();
            Assert.That(_canvas.Query<Group>().ToList().Single().containedElements.Count(), Is.EqualTo(2));
            Assert.That(_asset.Build()["B"].PreloadTargets.Single().Value, Is.EqualTo("A"));
        }

        [Test]
        public void PreloadPreviewShowsTheReasonForSkippingAndCanBeFilteredIndependently()
        {
            var edit = new SceneGraphAuthoring(_asset);
            edit.Connect("A", "B", SceneLink.Preload);
            edit.SetLimits(1, 1, 15);
            Refresh();
            _panel.Select("scene/A");
            Assert.That(_panel.Query<Label>().ToList().Any(e => e.text.Contains("見積もり未設定")), Is.True);
            edit.SetEstimate("B", 10, 5);
            Refresh();
            Assert.That(_panel.Query<Label>().ToList().Any(e => e.text.Contains("10 MiB")), Is.True);
            var plan = new GraphLayout(_panel.Document, new GraphQuery { Preloads = false }, _panel.Document.Scenes["A"]);
            Assert.That(plan.Edges.Count, Is.EqualTo(3));
            Assert.That(plan.Edges.Any(e => e.Edge.Kind == Relation.Preload), Is.False);
        }
    }
}
