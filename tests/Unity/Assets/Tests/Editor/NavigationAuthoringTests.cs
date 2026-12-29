using System;
using System.Collections;
using System.Linq;
using UnityEngine.TestTools;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Experimental.GraphView;
using UnityEngine;
using UnityEngine.UIElements;
using USceneGraph.Fixtures;
using USceneGraph.Navigation;
using USceneGraph.Unity;
using USceneGraph.Unity.Editor;
using Object = UnityEngine.Object;

namespace USceneGraph.Tests
{
    public sealed class NavigationAuthoringTests
    {
        private NavigationCatalogAsset _asset;
        [SetUp]
        public void SetUp() => _asset = Object.Instantiate(AssetDatabase.LoadAssetAtPath<NavigationCatalogAsset>(Paths.Navigation));

        [TearDown]
        public void TearDown()
        {
            Undo.ClearUndo(_asset);
            Object.DestroyImmediate(_asset);
        }

        [Test]
        public void NewCatalogAllowsPlanningBeforeFirstScreenButRequiresRootBeforeSave()
        {
            var draft = ScriptableObject.CreateInstance<NavigationCatalogAsset>();
            try
            {
                var edit = new NavigationGraphAuthoring(draft);
                edit.SetRouter(RouterMode.Tree);
                edit.AddSession("Main");
                Assert.Throws<ArgumentException>(edit.Save);
                Assert.Throws<ArgumentException>(() => draft.Bind(new NavigationBindings()));
                edit.Add("Home", session: "Main");
                edit.Add("Shop", "Home", session: "Main");
                Assert.That(draft.screens.First().root);
                Assert.That(draft.screens.Last().session, Is.EqualTo("Main"));
                Assert.That(draft.routes.Single().to, Is.EqualTo("Shop"));
                var program = draft.Bind(new NavigationBindings()
                    .Screen<int>("Home", (_, _) => throw new InvalidOperationException())
                    .Screen<int>("Shop", (_, _) => throw new InvalidOperationException()));
                Assert.That(program.Map.Mode, Is.EqualTo(RouterMode.Tree));
            }
            finally { Undo.ClearUndo(draft); Object.DestroyImmediate(draft); }
        }

        [Test]
        public void GraphViewRoutesPreloadAndUndoTouchOnlyTheSelectedDefinition()
        {
            string error = "";
            var graph = new NavigationCanvas(_asset, message => error = message);
            var home = graph.Q<Node>("Home");
            var party = graph.Q<Node>("Party");
            var port = party.outputContainer.Q<Port>();
            Assert.That(graph.GetCompatiblePorts(port, null), Does.Contain(home.inputContainer.Q<Port>()));
            Assert.That(graph.Q<Node>("Confirm").Query<Port>().ToList(), Is.Empty);
            var extent = new GraphViewChange { edgesToCreate = new() { port.ConnectTo(home.inputContainer.Q<Port>()) } };
            var change = graph.graphViewChanged(extent);
            Assert.That(error, Is.Empty);
            Assert.That(change.edgesToCreate.Count, Is.EqualTo(1));
            Assert.That(_asset.routes.Length, Is.EqualTo(3));
            Assert.That(graph.GetCompatiblePorts(port, null), Is.Empty);
            Undo.FlushUndoRecordObjects();
            Undo.IncrementCurrentGroup();
            home.Q<IntegerField>("priority-Party").value = 11;
            var edit = new NavigationGraphAuthoring(_asset);
            edit.SetPreload("Home", "Party", false, 11);
            Assert.That(_asset.routes[0].preload, Is.False);
            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            Assert.That(_asset.routes[0].preload, Is.True);
            Assert.That(_asset.routes.Length, Is.EqualTo(3));
            Assert.That(AssetDatabase.LoadAssetAtPath<NavigationCatalogAsset>(Paths.Navigation).routes.Length, Is.EqualTo(2));
        }

        [UnityTest]
        public IEnumerator NativeNavigationPortsAndPreloadFieldsCanBeEditedAndUndone()
        {
            var window = ScriptableObject.CreateInstance<NavigationGraphWindow>();
            try
            {
                if (GraphCapture.NativeWindows)
                {
                    window.Show();
                    window.position = new Rect(10, 10, 1120, 720);
                }
                window.Use(_asset);
                var root = window.rootVisualElement;
                var canvas = root.Q<NavigationCanvas>();
                Assert.That(canvas.Writable, Is.True);
                var from = canvas.Q<Node>("Home").outputContainer.Q<Port>();
                var to = canvas.Q<Node>("Battle").inputContainer.Q<Port>();
                Assert.That(canvas.GetCompatiblePorts(from, null), Does.Contain(to));
                if (!GraphCapture.NativeWindows || root.panel == null) yield break;
                yield return GraphWindowTests.Until(() => from.worldBound.width > 0 && to.worldBound.width > 0, "layout");
                var field = root.Q<Node>("Home").Q<IntegerField>("priority-Party");
                field.value = 14;
                yield return GraphWindowTests.Until(() => _asset.routes[0].priority == 14, "preload priority");
                yield return GraphWindowTests.Until(() => root.Q<NavigationCanvas>() != canvas, "updated priority");
                canvas = root.Q<NavigationCanvas>();
                from = canvas.Q<Node>("Home").outputContainer.Q<Port>();
                to = canvas.Q<Node>("Battle").inputContainer.Q<Port>();
                for (int i = 0; i < 4; i++) yield return null;
                Undo.IncrementCurrentGroup();
                yield return GraphWindowTests.Drag(from, from.worldBound.center, to.worldBound.center);
                Undo.FlushUndoRecordObjects();
                yield return GraphWindowTests.Until(() => _asset.routes.Any(r => r.from == "Home" && r.to == "Battle"), "shortcut");
                Undo.PerformUndo();
                yield return GraphWindowTests.Until(() => _asset.routes.Length == 2 && root.Q<NavigationCanvas>().edges.ToList().Count == 2,
                    "undo in navigation view");
                Assert.That(_asset.routes[0].priority, Is.EqualTo(14));
                for (int i = 0; i < 4; i++) yield return null;
                var modal = root.Q<Node>("Confirm");
                var point = modal.titleContainer.worldBound.center;
                yield return GraphWindowTests.Drag(modal, point, point + new Vector2(65, 25));
                var spec = _asset.screens.Single(s => s.id == "Confirm");
                Assert.That(spec.positioned);
                Assert.That(spec.position.x, Is.GreaterThan(80));
                Debug.Log("USG-TEST Navigation Graph port gesture, preload priority, undo, layout");
                yield return GraphCapture.Save(null, "Party", "navigation-edit");
                canvas = root.Q<NavigationCanvas>();
                canvas.SelectSession("Lobby");
                Assert.That(canvas.selection.Single(), Is.InstanceOf<Group>());
                root.Q<TextField>("new-id").value = "Shop";
                Undo.IncrementCurrentGroup();
                var add = root.Q<Button>("add");
                using (var submit = NavigationSubmitEvent.GetPooled())
                {
                    submit.target = add;
                    add.SendEvent(submit);
                }
                yield return GraphWindowTests.Until(() => root.Q<Node>("Shop") != null, "screen in selected session");
                Assert.That(_asset.screens.Single(s => s.id == "Shop").session, Is.EqualTo("Lobby"));
                Assert.That(_asset.routes, Has.Length.EqualTo(2));
                Undo.PerformUndo();
                yield return GraphWindowTests.Until(() => root.Q<Node>("Shop") == null, "undo screen in group");
                Assert.That(_asset.sessions.Single().id, Is.EqualTo("Lobby"));
            }
            finally
            {
                if (window.rootVisualElement.panel != null) window.Close();
                else Object.DestroyImmediate(window);
            }
        }

        [Test]
        public void SessionTreeAndAdditionalParentAreAtomicAndUndoable()
        {
            var edit = new NavigationGraphAuthoring(_asset);
            Assert.Throws<ArgumentException>(() => edit.Add("Missing", session: "Unknown"));
            Assert.That(_asset.screens.Any(s => s.id == "Missing"), Is.False);
            edit.SetRouter(RouterMode.Tree);
            edit.AddSession("Team", "Lobby", new[] { "Party" });
            edit.AddSession("PartyDetails", "Team");
            var graph = new NavigationCanvas(_asset, _ => { });
            Assert.That(graph.SessionPath("PartyDetails"), Is.EqualTo("Lobby / Team / PartyDetails"));
            edit.Connect("Home", "Battle");
            Assert.That(_asset.screens.Single(s => s.id == "Battle").treeParent, Is.EqualTo("Party"));
            edit.SetRouting("Battle", false, "Home", Shortcut.Scoped, "Home");
            var before = EditorJsonUtility.ToJson(_asset);
            Assert.Throws<ArgumentException>(() => edit.SetSessionParent("Lobby", "PartyDetails"));
            Assert.Throws<ArgumentException>(() => edit.SetRouting("Party", true, "Battle", Shortcut.None, ""));
            Assert.That(EditorJsonUtility.ToJson(_asset), Is.EqualTo(before));
            Undo.FlushUndoRecordObjects();
            Undo.IncrementCurrentGroup();
            edit.RemoveSession("Team");
            Undo.FlushUndoRecordObjects();
            Assert.That(_asset.screens.Single(s => s.id == "Party").session, Is.EqualTo("Lobby"));
            Assert.That(_asset.sessions.Single(s => s.id == "PartyDetails").parent, Is.EqualTo("Lobby"));
            Undo.PerformUndo();
            Assert.That(EditorJsonUtility.ToJson(_asset), Is.EqualTo(before));
        }

        [Test]
        public void NativeSelectionPanelWritesScreenRouteAndSessionWithoutAnInspectorRoundTrip()
        {
            var graph = new NavigationCanvas(_asset, message => { if (!string.IsNullOrEmpty(message)) Assert.Fail(message); });
            var catalog = AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>(Paths.JourneyCatalog);
            var panel = new NavigationDetails(_asset, catalog, graph, _ => { }, _ => { });
            // A detached UI Toolkit field does not dispatch ChangeEvent on a value assignment.
            var settings = ScriptableObject.CreateInstance<PanelSettings>();
            var theme = ScriptableObject.CreateInstance<ThemeStyleSheet>();
            var owner = new GameObject("Navigation field test");
            try
            {
                owner.SetActive(false);
                settings.themeStyleSheet = theme;
                var document = owner.AddComponent<UIDocument>();
                document.panelSettings = settings;
                owner.SetActive(true);
                document.rootVisualElement.Add(panel);
                panel.Show(_asset.screens.Single(s => s.id == "Home"));
                panel.Q<Toggle>("preload-all").value = true;
                Assert.That(_asset.screens.Single(s => s.id == "Home").preloadAll);
                panel.Show(_asset.routes.First());
                panel.Q<EnumField>("route-order").value = TransitionOrder.OutIn;
                Assert.That(_asset.routes[0].order, Is.EqualTo(TransitionOrder.OutIn));
                panel.Show("Lobby");
                panel.Q<DropdownField>("add-scene").value = "B";
                Assert.That(_asset.sessions.Single(s => s.id == "Lobby").scenes, Does.Contain("B"));
                panel.Show(null);
                panel.Q<IntegerField>("adjacent").value = 4;
                Assert.That(_asset.unpreloadAdjacentDepth, Is.EqualTo(4));
            }
            finally
            {
                Object.DestroyImmediate(owner);
                Object.DestroyImmediate(settings);
                Object.DestroyImmediate(theme);
            }
        }

        [Test]
        public void InvalidBatchLeavesNoPartialEditsAndRouteCyclesAreLegal()
        {
            var edit = new NavigationGraphAuthoring(_asset);
            var before = EditorJsonUtility.ToJson(_asset);
            Assert.Throws<ArgumentException>(() => edit.Remove(new[] { "Party" }, Array.Empty<(string, string)>()));
            Assert.Throws<ArgumentException>(() => edit.Connect("Home", "Confirm"));
            Assert.Throws<ArgumentException>(() => edit.Connect("Home", "Party"));
            Assert.That(EditorJsonUtility.ToJson(_asset), Is.EqualTo(before));
            edit.Connect("Battle", "Party");
            edit.Add("Results", "Battle");
            edit.AssignSession(new[] { "Results" }, "Lobby");
            Assert.That(_asset.screens.Last().session, Is.EqualTo("Lobby"));
            _asset.Validate(AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>(Paths.JourneyCatalog).Build());
        }
    }
}
