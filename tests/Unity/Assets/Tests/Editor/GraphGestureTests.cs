using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Experimental.GraphView;
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using USceneGraph.Fixtures;
using USceneGraph.Unity;
using USceneGraph.Unity.Editor;

namespace USceneGraph.Tests
{
    public sealed partial class GraphWindowTests
    {
        [UnityTest]
        public IEnumerator OneShotGraphLaunchIsConsumedEvenWithDomainReloadDisabled()
        {
            var window = CreateTestGraph();
            var oldEnabled = EditorSettings.enterPlayModeOptionsEnabled;
            var oldOptions = EditorSettings.enterPlayModeOptions;
            try
            {
                EditorSettings.enterPlayModeOptionsEnabled = true;
                EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload;
                var catalog = AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>(Paths.PreloadCatalog);
                window.UseCatalog(catalog);
                var root = window.rootVisualElement;
                GraphPanel Panel() => root.Q<GraphPanel>();
                yield return Until(() => Panel()?.Document?.Catalog?.PreloadLimits.Depth == 2, "selected catalog");
                Panel().Edit(true);
                Panel().Select("scene/B");
                window.QueueTest("A");
                yield return new EnterPlayMode(false);
                yield return Until(() => Panel()?.Preview.Current == "A" &&
                    Panel()?.Document?.Scenes["B"].State.Preload?.State == ScenePreloadState.Held,
                    "one-off trigger issued a Run and an automatic Hold");
                Assert.That(root.Q<Label>("selection").text, Is.EqualTo("A"));
                Assert.That(root.Q<Toolbar>("preview").style.display.value, Is.EqualTo(DisplayStyle.Flex));
                yield return new ExitPlayMode();
                yield return Until(() => Panel()?.Document?.Sample == null && Panel()?.Document?.Scenes.Count == 4,
                    "editing resumed");
                Assert.That(root.Q<ToolbarToggle>("edit").value, Is.True);
                Assert.That(root.Q<GraphInspector>().Q<TextField>("key").value, Is.EqualTo("B"));
                yield return new EnterPlayMode(false);
                for (int i = 0; i < 5; i++) yield return null;
                Assert.That(Panel().Preview.Runtime, Is.Null);
                Assert.That(Panel().Document, Is.Null, "the next normal Play must never reuse the test request");
                yield return new ExitPlayMode();
            }
            finally
            {
                EditorSettings.enterPlayModeOptions = oldOptions;
                EditorSettings.enterPlayModeOptionsEnabled = oldEnabled;
                if (window) CloseGraph(window);
            }
        }

        [UnityTest]
        public IEnumerator TestBootstrapRestoresTheEditSetAndAnyPreviousPlayOverride()
        {
            var original = EditorSceneManager.playModeStartScene;
            var active = SceneManager.GetActiveScene().path;
            var paths = new[] { Paths.East, Paths.West, Paths.Terrain };
            var opened = paths.Where(p => !SceneManager.GetSceneByPath(p).isLoaded).ToArray();
            var oldEnabled = EditorSettings.enterPlayModeOptionsEnabled;
            var oldOptions = EditorSettings.enterPlayModeOptions;
            var window = CreateTestGraph();
            try
            {
                foreach (var path in opened) EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
                var before = EditorSceneManager.GetSceneManagerSetup().Select(s => s.path).ToArray();
                var previous = AssetDatabase.LoadAssetAtPath<SceneAsset>(Paths.Plain);
                EditorSceneManager.playModeStartScene = previous;
                EditorSettings.enterPlayModeOptionsEnabled = true;
                EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload;
                var catalog = AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>(Paths.PreloadCatalog);
                window.UseCatalog(catalog);
                window.QueueTest("A");
                Assert.That(EditorSceneManager.playModeStartScene, Is.SameAs(catalog.testStartScene));
                yield return new EnterPlayMode(false);
                var panel = window.rootVisualElement.Q<GraphPanel>();
                yield return Until(() => panel?.Preview.Current == "A" &&
                    panel?.Document?.Scenes["B"].State.Preload?.State == ScenePreloadState.Held,
                    "test from a multi-scene edit session");
                Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(Paths.Bootstrap));
                Assert.That(EditorSceneManager.playModeStartScene, Is.SameAs(previous));
                yield return new ExitPlayMode();
                Assert.That(EditorSceneManager.GetSceneManagerSetup().Select(s => s.path), Is.EqualTo(before));
                Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(active));
                Assert.That(EditorSceneManager.playModeStartScene, Is.SameAs(previous));
            }
            finally
            {
                if (window) CloseGraph(window);
                EditorSceneManager.playModeStartScene = original;
                EditorSettings.enterPlayModeOptions = oldOptions;
                EditorSettings.enterPlayModeOptionsEnabled = oldEnabled;
                if (!EditorApplication.isPlaying)
                    foreach (var path in opened)
                    {
                        var scene = SceneManager.GetSceneByPath(path);
                        if (scene.isLoaded) EditorSceneManager.CloseScene(scene, true);
                    }
            }
        }

        [Test]
        public void TestBootstrapRestorationIsIdempotentAndDoesNotOverwriteALaterChoice()
        {
            var original = EditorSceneManager.playModeStartScene;
            var bootstrap = AssetDatabase.LoadAssetAtPath<SceneAsset>(Paths.Bootstrap);
            var another = AssetDatabase.LoadAssetAtPath<SceneAsset>(Paths.Plain);
            try
            {
                EditorSceneManager.playModeStartScene = null;
                TestStartScene.Apply(bootstrap);
                Assert.That(EditorSceneManager.playModeStartScene, Is.SameAs(bootstrap));
                TestStartScene.Restore();
                TestStartScene.Restore();
                Assert.That(EditorSceneManager.playModeStartScene, Is.Null);
                TestStartScene.Apply(bootstrap);
                EditorSceneManager.playModeStartScene = another;
                TestStartScene.Restore();
                Assert.That(EditorSceneManager.playModeStartScene, Is.SameAs(another));
            }
            finally
            {
                TestStartScene.Restore();
                EditorSceneManager.playModeStartScene = original;
            }
        }

        [UnityTest]
        public IEnumerator WindowReflectsPortDragMoveAndUndoOnTheSelectedAsset()
        {
            var window = CreateTestGraph();
            var asset = Object.Instantiate(AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>(Paths.GraphCatalog));
            try
            {
                var root = window.rootVisualElement;
                window.UseCatalog(asset);
                yield return Until(() => root.Q("scene/A") != null && root.Q<ObjectField>("catalog")?.value == asset,
                    "the chosen copy is visible");
                var graph = root.Q<GraphCanvas>();
                var panel = root.Q<GraphPanel>();
                if (root.panel == null) panel.Edit(true);
                else root.Q<ToolbarToggle>("edit").value = true;
                var from = graph.Q<Node>("scene/A").Q<Port>("out-preload");
                var to = graph.Q<Node>("scene/B").Q<Port>("in-preload");
                Assert.That(from, Is.Not.Null);
                Assert.That(graph.GetCompatiblePorts(from, null), Has.Member(to));
                Undo.IncrementCurrentGroup();
                if (GraphCapture.NativeWindows && root.panel != null)
                {
                    yield return Until(() => from.worldBound.width > 0 && to.worldBound.height > 0, "port layout");
                    for (int i = 0; i < 5; i++) yield return null;
                    var start = from.worldBound.center;
                    var end = to.worldBound.center;
                    Debug.Log($"USG-TEST native port drag {start} -> {end}");
                    yield return Drag(from, start, end);
                }
                else new SceneGraphAuthoring(asset).Connect("A", "B", SceneLink.Preload);
                Undo.FlushUndoRecordObjects();
                yield return Until(() => panel.Document.Edges.Any(e => e.Kind == Relation.Preload),
                    "creating a wire must update the open window");
                Assert.That(asset.Build()["A"].PreloadTargets.Single().Value, Is.EqualTo("B"));
                Assert.That(graph.edges.ToList().Count, Is.EqualTo(4));
                Undo.PerformUndo();
                yield return Until(() => panel.Document.Edges.All(e => e.Kind != Relation.Preload), "undid connector");
                Assert.That(asset.Build()["A"].PreloadTargets, Is.Empty);
                Assert.That(graph.edges.ToList().Count, Is.EqualTo(3));
                if (!GraphCapture.NativeWindows || root.panel == null) yield break;

                var node = graph.Q<Node>("scene/A");
                for (int i = 0; i < 5; i++) yield return null;
                var point = node.titleContainer.worldBound.center;
                var before = node.worldBound.center;
                yield return Drag(node, point, point + new Vector2(74, 25));
                yield return Until(() => panel.Document.Scenes["A"].Layout.positioned, "moved position saved");
                var stored = panel.Document.Scenes["A"].Layout.position;
                Assert.That(node.worldBound.center.x, Is.GreaterThan(before.x + 25));
                Assert.That(node.GetPosition().position.x, Is.EqualTo(stored.x).Within(1));
                Debug.Log($"USG-TEST native node drag {before} -> {node.worldBound.center} saved={stored}");
            }
            finally
            {
                CloseGraph(window);
                Undo.ClearUndo(asset);
                Object.DestroyImmediate(asset);
            }
        }

        [UnityTest]
        public IEnumerator EditingAfterTheInitialLayoutFramesTheLargerNodesAndGroups()
        {
            var window = CreateTestGraph();
            try
            {
                if (GraphCapture.NativeWindows)
                    window.position = new Rect(10, 10, 1460, 850);
                window.UseCatalog(AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>(Paths.PreloadCatalog));
                var root = window.rootVisualElement;
                var canvas = root.Q<GraphCanvas>();
                yield return Until(() => canvas.Query<Group>().ToList().Count == 2, "grouped layout");
                var panel = root.Q<GraphPanel>();
                Assert.That(panel.Editing, Is.True, "explicit catalog opens in edit mode");
                panel.Edit(false);
                for (int i = 0; i < 6; i++) yield return null;
                panel.Edit(true);
                Assert.That(canvas.Q<Port>("out-preload"), Is.Not.Null);
                if (!GraphCapture.NativeWindows || root.panel == null) yield break;
                yield return Until(() => canvas.graphElements.ToList().Where(e => e is Node or Group)
                    .All(e => canvas.worldBound.Contains(e.worldBound.min) && canvas.worldBound.Contains(e.worldBound.max)),
                    "layout includes all updated group bounds");
                for (int i = 0; i < 8; ++i) yield return null;
                foreach (var item in canvas.graphElements.ToList().Where(e => e is Node or Group))
                {
                    Assert.That(canvas.worldBound.Contains(item.worldBound.min), Is.True, $"{item} upper {item.worldBound}");
                    Assert.That(canvas.worldBound.Contains(item.worldBound.max), Is.True, $"{item} lower {item.worldBound}");
                }
                Debug.Log($"USG-TEST editor grouping scale={canvas.scale:P0}, all nodes and groups inside the viewport");
                var offset = new Vector3(50, 145, 0);
                canvas.UpdateViewTransform(offset, Vector3.one * .65f);
                window.position = new Rect(10, 10, 1280, 820);
                for (int i = 0; i < 6; ++i) yield return null;
                Assert.That(canvas.scale, Is.EqualTo(.65f).Within(.01f));
                Assert.That((canvas.contentViewContainer.resolvedStyle.translate - offset).magnitude, Is.LessThan(2));
            }
            finally { CloseGraph(window); }
        }

        [UnityTest]
        public IEnumerator DockedEditorDefaultsToReadableSelectionAndAllowsExplicitOverview()
        {
            var window = CreateTestGraph();
            try
            {
                if (GraphCapture.NativeWindows)
                    window.position = new Rect(20, 20, 840, 540);
                window.UseCatalog(AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>(Paths.PreloadCatalog));
                var panel = window.rootVisualElement.Q<GraphPanel>();
                yield return Until(() => panel?.Document?.Scenes.Count == 4, "World loaded");
                panel.Edit(true);
                panel.Select("scene/A");
                var canvas = panel.Q<GraphCanvas>();
                Assert.That(panel.Q<GraphInspector>().Q<TextField>("key").value, Is.EqualTo("A"));
                if (!GraphCapture.NativeWindows || panel.panel == null) yield break;
                for (int i = 0; i < 8; ++i) yield return null;
                var map = canvas.Q<MiniMap>();
                Assert.That(map?.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(canvas.scale, Is.GreaterThanOrEqualTo(.75f));
                var node = canvas.Q<Node>("scene/A");
                Assert.That(canvas.worldBound.Contains(node.worldBound.center), Is.True);
                Assert.That(map.worldBound.Overlaps(node.titleContainer.worldBound), Is.False);
                Assert.That(panel.Q<ToolbarToggle>("map").value, Is.True);
                canvas.Overview();
                yield return Until(() => canvas.scale < .75f && map.resolvedStyle.display == DisplayStyle.None,
                    "overview fit the entire graph after UI Toolkit layout");
                Assert.That(canvas.scale, Is.LessThan(.75f));
                Assert.That(map.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
                Assert.That(canvas.nodes.ToList().All(n => canvas.worldBound.Contains(n.worldBound.min) &&
                    canvas.worldBound.Contains(n.worldBound.max)), Is.True);
                canvas.ActualSize();
                yield return null;
                Assert.That(canvas.scale, Is.EqualTo(1f).Within(.01f));
                panel.Search("MatchesNoRealScene");
                yield return Until(() => map.resolvedStyle.display == DisplayStyle.None, "empty search hides map");
                Assert.That(panel.Q<ToolbarToggle>("map").value, Is.False);
                panel.Search("");
                yield return Until(() => map.resolvedStyle.display == DisplayStyle.Flex, "return to readable zoom");
            }
            finally { CloseGraph(window); }
        }

        [UnityTest]
        public IEnumerator InspectorSearchRevealsAHiddenPreloadWithoutRequiringWindowFocus()
        {
            var asset = Object.Instantiate(AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>(Paths.GraphCatalog));
            var window = CreateTestGraph();
            SceneGraphSearch detached = null;
            try
            {
                window.UseCatalog(asset);
                var root = window.rootVisualElement;
                var panel = root.Q<GraphPanel>();
                yield return Until(() => panel?.Document?.Scenes.Count == 4, "catalog opened");
                Assert.That(panel.Editing, Is.True);
                Assert.That(root.Q<Button>("test-play").enabledSelf, Is.True);
                panel.Select("scene/A");
                // Exercise the actual GraphView provider and selection callback. A SearchWindow
                // popup normally closes as soon as the OS sends a focus-loss notification.
                var filter = panel.Q<Toggle>("filter-Preload");
                var add = panel.Q<Button>("add-preload");
                Assert.That(add, Is.Not.Null);
                ISearchWindowProvider picker = null;
                var context = new SearchWindowContext(Vector2.zero);
                panel.PresentSearch = (request, provider) => { context = request; picker = provider; };
                if (GraphCapture.NativeWindows && root.panel != null)
                {
                    filter.value = false;
                    Assert.That(root.Q<Port>("out-preload"), Is.Null);
                    add = panel.Q<Button>("add-preload");
                    yield return Until(() => add.worldBound.width > 0, "inspector button");
                    var center = add.worldBound.center;
                    yield return Drag(add, center, center);
                    Assert.That(picker, Is.InstanceOf<SceneGraphSearch>(), "the inspector requested scene search");
                }
                else
                {
                    detached = ScriptableObject.CreateInstance<SceneGraphSearch>();
                    panel.PopulateSearch(detached, "A", SceneLink.Preload, Vector2.zero);
                    picker = detached;
                }
                var west = picker.CreateSearchTree(context).Single(e => e.content.tooltip == Paths.West);
                Assert.That(picker.OnSelectEntry(west, context), Is.True);
                yield return Until(() => panel.Q<Button>("remove-preload-B") != null, "new connection appears");
                Assert.That(filter.value, Is.True);
                Assert.That(panel.Q<GraphCanvas>().edges.ToList().Any(e => e.output.name == "out-preload"));
                var remove = panel.Q<Button>("remove-preload-B");
                if (detached)
                    new SceneGraphAuthoring(asset).Disconnect("A", "B", SceneLink.Preload);
                else
                {
                    yield return Until(() => remove.worldBound.width > 0, "inspector remove");
                    var at = remove.worldBound.center;
                    Assert.That(root.panel.Pick(at), Is.SameAs(remove));
                    yield return Drag(remove, at, at, () => panel.Display(panel.Document, false));
                }
                yield return Until(() => panel.Q<Button>("remove-preload-B") == null, "removed from inspector");
                Assert.That(asset.Build()["A"].PreloadTargets, Is.Empty);
                Debug.Log("USG-TEST GraphView search connected A to B and removed the link without a popup");
            }
            finally
            {
                if (detached) Object.DestroyImmediate(detached);
                CloseGraph(window);
                Undo.ClearUndo(asset);
                Object.DestroyImmediate(asset);
            }
        }

        [UnityTest]
        public IEnumerator PanelSearchNavigatesToTheListAndAcceptsTheMatchingRow()
        {
            var window = CreateTestGraph();
            try
            {
                var panel = window.rootVisualElement.Q<GraphPanel>();
                window.UseCatalog(AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>(Paths.PreloadCatalog));
                yield return Until(() => panel?.Document?.Scenes.Count == 4, "searchable catalog");
                if (!GraphCapture.NativeWindows)
                {
                    panel.Search("West/Area");
                    panel.Browse(true);
                    panel.RevealRow();
                }
                else
                {
                    var search = panel.Q<ToolbarSearchField>("search");
                    yield return Until(() => search.worldBound.width > 0, "search field");
                    VisualElement Focused() => panel.panel.focusController.focusedElement as VisualElement;
                    void Key(VisualElement target, KeyCode code, EventModifiers modifiers = EventModifiers.None)
                    {
                        var key = new Event { type = EventType.KeyDown, keyCode = code, modifiers = modifiers };
                        using var down = KeyDownEvent.GetPooled(key);
                        down.target = target;
                        target.SendEvent(down);
                    }
                    Key(panel, KeyCode.F, Application.platform == RuntimePlatform.OSXEditor
                        ? EventModifiers.Command : EventModifiers.Control);
                    yield return null;
                    Assert.That(Focused() == search || Focused() != null && search.Contains(Focused()),
                        "Ctrl/Cmd+F focuses only this search field");
                    search.value = "Area.unity";
                    string first = panel.SelectionId;
                    Key(search.Q<TextField>(), KeyCode.F3);
                    Assert.That(panel.SelectionId, Is.Not.EqualTo(first));
                    Key(search.Q<TextField>(), KeyCode.F3, EventModifiers.Shift);
                    Assert.That(panel.SelectionId, Is.EqualTo(first));
                    Assert.That(search.value, Is.EqualTo("Area.unity"));
                    Key(search.Q<TextField>(), KeyCode.DownArrow);
                    yield return null;
                    var list = panel.Q<GraphTable>();
                    Assert.That(list?.Count, Is.EqualTo(2), "Down opens the list");
                    Assert.That(Focused() == list || Focused() != null && list.Contains(Focused()),
                        "keyboard focus moved to the list");
                    // focusController.focusedElement is retargeted to the composite root.
                    // The native keyboard manipulator receives events on the scroll content.
                    var content = list.Q<ScrollView>().contentContainer;
                    Assert.That(panel.SelectionId, Is.EqualTo("scene/A"));
                    using (var move = NavigationMoveEvent.GetPooled(Vector2.down))
                    {
                        move.target = content;
                        content.SendEvent(move);
                    }
                    Assert.That(panel.SelectionId, Is.EqualTo("scene/B"), "Unity moved the highlighted row");
                    using var submit = NavigationSubmitEvent.GetPooled();
                    submit.target = content;
                    content.SendEvent(submit);
                    yield return null;
                }
                Assert.That(panel.Q<ToolbarToggle>("browse").value, Is.False);
                Assert.That(panel.SelectionId, Is.EqualTo("scene/B"));
                Assert.That(panel.Q<GraphCanvas>().selection.Single(), Is.SameAs(panel.Q<Node>("scene/B")));
                Debug.Log("USG-TEST panel search, list and submit revealed West");
            }
            finally { CloseGraph(window); }
        }

        [UnityTest]
        public IEnumerator DoubleNamedSceneCanBeChosenAfterSortingAndThenOpenedInGraphView()
        {
            var window = CreateTestGraph();
            try
            {
                var asset = AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>(Paths.PreloadCatalog);
                window.UseCatalog(asset);
                var root = window.rootVisualElement;
                var panel = root.Q<GraphPanel>();
                yield return Until(() => panel?.Document?.Scenes.Count == 4, "World catalog");
                if (!GraphCapture.NativeWindows)
                {
                    panel.Browse(true);
                    panel.Search("Area.unity");
                    var table = panel.Q<GraphTable>();
                    Assert.That(table.Count, Is.EqualTo(2));
                    table.SetSelection(1);
                }
                else
                {
                    window.position = new Rect(12, 12, 840, 540);
                    var toggle = panel.Q<ToolbarToggle>("browse");
                    yield return Until(() => toggle.worldBound.width > 0, "list toggle");
                    var click = toggle.worldBound.center;
                    yield return Drag(toggle, click, click);
                    var table = panel.Q<GraphTable>();
                    Assert.That(table, Is.Not.Null);
                    panel.Q<ToolbarSearchField>("search").value = "Area.unity";
                    yield return Until(() => table.Count == 2 && table.worldBound.width > 0, "two areas");
                    table.sortColumnDescriptions.Add(new SortColumnDescription("key", SortDirection.Descending));
                    Label Cell(string key) => table.Query<Label>().ToList().FirstOrDefault(l => l.text == key);
                    yield return Until(() => Cell("B")?.worldBound.yMin < Cell("A")?.worldBound.yMin, "descending key sort");
                    click = Cell("B").worldBound.center;
                    yield return Drag(root.panel.Pick(click), click, click);
                    Assert.That(panel.SelectionId, Is.EqualTo("scene/B"), "visual row B is the western area");
                    panel.Display(panel.Document, false);
                    yield return null;
                    Assert.That(((GraphNode)table.selectedItem).Key, Is.EqualTo("B"), "sorting survives a live refresh");
                    panel.Search("West/Area");
                    panel.Search("Area.unity");
                    Assert.That(table.selectedIndex, Is.EqualTo(0), "search selects the top visible row");
                    Assert.That(panel.SelectionId, Is.EqualTo("scene/B"), "the top row follows the native sort");
                    Assert.That(panel.Q<ToolbarSearchField>("search").value, Is.EqualTo("Area.unity"));
                }
                Assert.That(panel.Q<GraphInspector>().Q<TextField>("key").value, Is.EqualTo("B"));
                if (GraphCapture.NativeWindows)
                {
                    var jump = root.Q<ToolbarButton>("reveal-row");
                    var point = jump.worldBound.center;
                    yield return Drag(jump, point, point);
                }
                else panel.RevealRow();
                Assert.That(panel.Q<ToolbarToggle>("browse").value, Is.False);
                Assert.That(panel.Q<GraphCanvas>().selection.Single(), Is.SameAs(panel.Q<Node>("scene/B")));
                Assert.That(panel.Q<Button>("test-play").enabledSelf, Is.True);
                Debug.Log("USG-TEST selected West/Area from the list and revealed B in GraphView");
            }
            finally { CloseGraph(window); }
        }

        internal static IEnumerator Drag(VisualElement target, Vector2 start, Vector2 end, System.Action whilePressed = null)
        {
            var pointer = new Event { type = EventType.MouseDown, button = 0, clickCount = 1, mousePosition = start };
            using (var down = PointerDownEvent.GetPooled(pointer))
            {
                down.target = target;
                target.SendEvent(down);
            }
            whilePressed?.Invoke();
            yield return null;
            for (int i = 1; i <= 4; i++)
            {
                pointer.type = EventType.MouseDrag;
                pointer.mousePosition = Vector2.Lerp(start, end, i / 4f);
                using (var move = PointerMoveEvent.GetPooled(pointer))
                {
                    move.target = target;
                    target.SendEvent(move);
                }
                yield return null;
            }
            pointer.type = EventType.MouseUp;
            using var up = PointerUpEvent.GetPooled(pointer);
            up.target = target;
            target.SendEvent(up);
            yield return null;
        }
    }
}
