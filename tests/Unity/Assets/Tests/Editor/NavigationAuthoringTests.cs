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
        internal const string LongScreen = "ShopCampaignSeasonLimitedSelectionPreview";
        private NavigationCatalogAsset _asset;
        [SetUp]
        public void SetUp() => _asset = Object.Instantiate(AssetDatabase.LoadAssetAtPath<NavigationCatalogAsset>(Paths.Navigation));

        [Test]
        public void SearchInBothDirectionsWrapsWithoutChangingAssets()
        {
            var window = ScriptableObject.CreateInstance<NavigationGraphWindow>();
            try
            {
                window.Use(_asset);
                var canvas = window.rootVisualElement.Q<NavigationCanvas>();
                string before = EditorJsonUtility.ToJson(_asset);
                window.ShowScreen("Home");
                window.Find(" lobby ", true);
                Assert.That(canvas.selection, Does.Contain(canvas.Q<Node>("Party")));
                window.Find("LOBBY");
                Assert.That(canvas.selection, Does.Contain(canvas.Q<Node>("Home")));
                window.Find("no such route");
                Assert.That(canvas.selection, Does.Contain(canvas.Q<Node>("Home")));
                Assert.AreEqual(before, EditorJsonUtility.ToJson(_asset));
            }
            finally { Object.DestroyImmediate(window); }
        }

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
        public void BusyScreenKeepsTwoQuickPreloadsAndAllRoutesInSelection()
        {
            var edit = new NavigationGraphAuthoring(_asset);
            for (int i = 0; i < 8; i++) edit.Add("Shop" + i, "Home");
            var graph = new NavigationCanvas(_asset, message => Assert.That(message, Is.Empty));
            var home = graph.Q<Node>("Home");
            Assert.That(home.Query<IntegerField>().ToList().Count, Is.EqualTo(2));
            Assert.That(home.Q<IntegerField>("priority-Party"), Is.Not.Null);
            Assert.That(home.Q<Button>("show-routes").text, Does.Contain("9"));
            Assert.That(home.Q<DropdownField>(), Is.Null, "The session group already identifies the parent.");
            var labels = home.extensionContainer.Query<Label>().ToList().Select(label => label.text).ToArray();
            Assert.That(labels.Count(label => label.Contains("起点")), Is.EqualTo(1));
            Assert.That(labels.Any(label => label.Contains("なし") || label.Contains("System.")), Is.False);

            var details = new NavigationDetails(_asset, null, graph, _ => { }, _ => { });
            details.Show(home.userData);
            Assert.That(details.Q("routes").Q<ListView>().itemsSource.Count, Is.EqualTo(9));
            Assert.That(details.Q<Foldout>("routes").value, Is.False);
            Assert.That(details.Q<Toggle>("root").value);
            Assert.That(details.Q<Toggle>("single").value);
            Assert.That(details.Q<DropdownField>("session").value, Is.EqualTo("Lobby"));
            Assert.That(details.Q<Foldout>("view-options").value, Is.False);
            Assert.That(details.Q<TextField>("arguments").value, Is.EqualTo("System.Int32"));
        }

        [UnityTest]
        public IEnumerator OverflowReopensTheInspectorAndCanSelectTheLastRoute()
        {
            if (!GraphCapture.NativeWindows) yield break;
            var edit = new NavigationGraphAuthoring(_asset);
            edit.Add(LongScreen, "Home");
            for (int i = 1; i < 8; i++) edit.Add("Shop" + i, "Home");
            yield return GraphCapture.Save(null, "Home", "navigation-hub", nested: _asset);
            if (GraphCapture.Requested)
                Assert.That(_asset.routes.Single(r => r.to == LongScreen).preload);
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
                for (int i = 0; i < 4; i++) yield return null;
                Assert.That(root.Q<NavigationCanvas>().selection, Does.Contain(root.Q<Node>("Shop")),
                    "GraphView must keep the new screen selected through its first layout");
                Assert.That(root.Q<NavigationDetails>().Q<DropdownField>("session")?.value, Is.EqualTo("Lobby"));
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
                var options = panel.Q<Foldout>("view-options");
                options.value = true;
                panel.Q<Toggle>("single").value = false;
                Assert.That(_asset.screens.Single(s => s.id == "Home").singleInstance, Is.False);
                panel.Show(_asset.screens.Single(s => s.id == "Home"));
                Assert.That(panel.Q<Foldout>("view-options").value, Is.True);
                panel.Q<Toggle>("preload-all").value = true;
                Assert.That(_asset.screens.Single(s => s.id == "Home").preloadAll);
                var route = _asset.routes.First();
                new NavigationGraphAuthoring(_asset).SetPreload(route.from, route.to, false, route.priority);
                panel.Show(_asset.routes.First());
                var inherited = panel.Q<Toggle>("route-preload");
                Assert.That(inherited.value && !inherited.enabledSelf, "Reflect the screen's preload-all setting");
                panel.Q<IntegerField>("route-priority").value = 42;
                Assert.That(_asset.routes.First().preload, Is.False);
                Assert.That(_asset.routes.First().priority, Is.EqualTo(42));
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

        /// <summary>長い ID の表示幅と、所属セッションの完全なパスを検査する。</summary>
        [UnityTest]
        public IEnumerator LongSessionNameDoesNotCoverAdjacentScreensOrActions()
        {
            const string session = "SeasonalWorldEventPartyLobbyForReturningPlayersAndFriends";
            var edit = new NavigationGraphAuthoring(_asset);
            edit.AddSession(session, "Lobby", new[] { "Party" });
            edit.AutoLayout();
            var graph = new NavigationCanvas(_asset, message => Assert.That(message, Is.Empty));
            var group = (Group)graph.Q<Node>("Party").GetContainingScope();
            Assert.AreEqual(session, group.title);
            Assert.AreEqual("Lobby / " + session, group.tooltip);
            yield return GraphCapture.Save(null, "Party", "navigation-session-name", nested: _asset);
        }

        [UnityTest]
        public IEnumerator NativeNestedSessionsContainAndMoveTheirDescendants()
        {
            var edit = new NavigationGraphAuthoring(_asset);
            edit.AddSession("Team", "Lobby", new[] { "Party" });
            edit.AutoLayout();
            var initial = _asset.screens.ToDictionary(s => s.id, s => s.position);
            Assert.Throws<ArgumentException>(() => edit.Reparent(new[] { "Home" }, new[] { "Lobby" }, "Team"));
            Assert.That(_asset.screens.Single(s => s.id == "Home").session, Is.EqualTo("Lobby"));
            var window = ScriptableObject.CreateInstance<NavigationGraphWindow>();
            try
            {
                if (GraphCapture.NativeWindows)
                {
                    window.Show();
                    window.position = new Rect(10, 10, 1280, 760);
                }
                window.Use(_asset);
                var root = window.rootVisualElement;
                var graph = root.Q<NavigationCanvas>();
                var groups = graph.graphElements.ToList().OfType<Group>().ToDictionary(g => (string)g.userData);
                var outer = groups["Lobby"];
                var child = groups["Team"];
                Assert.That(outer.containedElements, Does.Contain(child));
                Assert.That(child.containedElements.Single(), Is.SameAs(graph.Q<Node>("Party")));
                string reason = "";
                Assert.That(child.AcceptsElement(outer, ref reason), Is.False);
                Assert.That(outer.AcceptsElement(outer, ref reason), Is.False);
                if (!GraphCapture.NativeWindows || root.panel == null) yield break;
                yield return GraphWindowTests.Until(() => child.worldBound.width > 200 &&
                    outer.worldBound.Contains(child.worldBound.center), "session geometry");
                for (int frame = 0; frame < 6; ++frame) yield return null;
                Assert.That(outer.worldBound.Contains(child.worldBound.min));
                Assert.That(outer.worldBound.Contains(child.worldBound.max));
                Assert.That(outer.worldBound.Overlaps(graph.Q<Node>("Confirm").worldBound), Is.False);
                yield return GraphCapture.Save(null, "Party", "navigation-sessions", nested: _asset);
                Undo.FlushUndoRecordObjects();
                Undo.IncrementCurrentGroup();
                var point = outer.Q<Label>("titleLabel").worldBound.center;
                yield return GraphWindowTests.Drag(outer, point, point + new Vector2(48, 18));
                Undo.FlushUndoRecordObjects();
                Vector2 Delta(string id) => _asset.screens.Single(s => s.id == id).position - initial[id];
                Assert.That(Delta("Home").x, Is.GreaterThan(30));
                Assert.That((Delta("Party") - Delta("Home")).magnitude, Is.LessThan(1.5f));
                Assert.That(Delta("Battle"), Is.EqualTo(Vector2.zero));
                Assert.That(Delta("Confirm"), Is.EqualTo(Vector2.zero));
                Undo.PerformUndo();
                Assert.That(Delta("Party"), Is.EqualTo(Vector2.zero));
                Assert.That(Delta("Home"), Is.EqualTo(Vector2.zero));
                Debug.Log("USG-TEST Nested GraphView groups moved together, cycle rejected, undo restored both");
            }
            finally
            {
                if (window.rootVisualElement.panel != null) window.Close();
                else Object.DestroyImmediate(window);
            }
        }

        [Test]
        public void EditorOnlyViewIsRejectedBeforeChangingTheCatalogOrWritingPlayerCode()
        {
            var script = AssetDatabase.LoadAssetAtPath<MonoScript>("Assets/Tests/Editor/EditorOnlyView.cs");
            Assert.That(script.GetClass(), Is.EqualTo(typeof(EditorOnlyView)));
            var edit = new NavigationGraphAuthoring(_asset);
            var screen = _asset.screens.Single(s => s.id == "Home");
            Assert.Throws<ArgumentException>(() => edit.SetView("Home", script));
            Assert.That(screen.viewScript, Is.Null);
            screen.viewScript = script;
            Assert.Throws<ArgumentException>(() => new SceneBindingSource("Fixture.Invalid").Screen(screen));
        }

        [Test]
        public void MonoScriptAssignmentIsTypedReusableAndDoesNotOverrideTheUsersFactory()
        {
            var script = AssetDatabase.LoadAssetAtPath<MonoScript>("Assets/Fixtures/SharedTaskView.cs");
            Assert.That(script.GetClass(), Is.EqualTo(typeof(SharedTaskView)));
            var edit = new NavigationGraphAuthoring(_asset);
            edit.SetView("Home", script);
            edit.SetView("Party", script);
            Assert.Throws<ArgumentException>(() => edit.SetView("Confirm", script));
            var writer = new SceneBindingSource("Fixture.Shared");
            foreach (var screen in _asset.screens) writer.Screen(screen);
            var code = writer.Build(Paths.Catalog());
            Assert.That(code, Does.Contain("if (!bindings.HasScreen(Nav_Home.Id))"));
            Assert.That(code, Does.Contain("if (!bindings.HasScreen(Nav_Party.Id))"));
            Assert.That(code.Split(new[] { "new global::@USceneGraph.@Fixtures.@SharedTaskView(" },
                StringSplitOptions.None).Length, Is.EqualTo(3));
            Assert.That(_asset.screens.Single(s => s.id == "Confirm").viewScript, Is.Null);
            Undo.FlushUndoRecordObjects();
            Undo.IncrementCurrentGroup();
            edit.SetView("Party", null);
            Undo.FlushUndoRecordObjects();
            Assert.That(!_asset.screens.Single(s => s.id == "Party").viewScript);
            Undo.PerformUndo();
            Assert.That(_asset.screens.Single(s => s.id == "Party").viewScript, Is.SameAs(script));
        }

        [UnityTest]
        public IEnumerator MovingASessionIntoAnotherGroupReparentsOnlyTheSubtree()
        {
            var edit = new NavigationGraphAuthoring(_asset);
            edit.AddSession("Popup", "", new[] { "Confirm" });
            edit.AutoLayout();
            var window = ScriptableObject.CreateInstance<NavigationGraphWindow>();
            try
            {
                if (GraphCapture.NativeWindows)
                {
                    window.Show();
                    window.position = new Rect(10, 10, 1290, 820);
                }
                window.Use(_asset);
                var graph = window.rootVisualElement.Q<NavigationCanvas>();
                var groups = graph.graphElements.ToList().OfType<Group>().ToDictionary(g => (string)g.userData);
                var target = groups["Lobby"];
                var moved = groups["Popup"];
                if (GraphCapture.NativeWindows)
                {
                    yield return GraphWindowTests.Until(() => moved.worldBound.width > 200 && target.worldBound.width > 500, "groups");
                    for (int frame = 0; frame < 5; ++frame) yield return null;
                }
                Undo.FlushUndoRecordObjects();
                Undo.IncrementCurrentGroup();
                if (GraphCapture.NativeWindows)
                    yield return GraphWindowTests.Drag(moved, moved.Q<Label>("titleLabel").worldBound.center,
                        target.worldBound.center + new Vector2(0, 30));
                else target.AddElement(moved);
                Undo.FlushUndoRecordObjects();
                Assert.That(_asset.sessions.Single(s => s.id == "Popup").parent, Is.EqualTo("Lobby"));
                Assert.That(_asset.screens.Single(s => s.id == "Confirm").session, Is.EqualTo("Popup"));
                Undo.PerformUndo();
                Assert.That(_asset.sessions.Single(s => s.id == "Popup").parent, Is.Empty);
                Assert.That(_asset.screens.Single(s => s.id == "Confirm").session, Is.EqualTo("Popup"));
                Debug.Log("USG-TEST Session group drop and undo preserved screen membership");
            }
            finally
            {
                if (window.rootVisualElement.panel != null) window.Close();
                else Object.DestroyImmediate(window);
            }
        }
    }
}
