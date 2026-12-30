using System;
using System.Collections;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEditor.Experimental.GraphView;
using UnityEditor.SceneManagement;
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
        internal static SceneGraphWindow CreateTestGraph()
        {
            var window = ScriptableObject.CreateInstance<SceneGraphWindow>();
            if (GraphCapture.NativeWindows) window.Show();
            else window.CreateGUI();
            return window;
        }

        internal static void CloseGraph(SceneGraphWindow window)
        {
            if (window.rootVisualElement.panel != null) window.Close();
            else UnityEngine.Object.DestroyImmediate(window);
        }

        [Test]
        public void OrdinaryTestsDoNotCreateDesktopWindows()
        {
            if (Environment.GetCommandLineArgs().Contains("-usgTestDesktop"))
            {
                Assert.That(TestDesktop.IsolatedRun(), Is.True, "Editor is not on the requested non-input desktop");
                if (GraphCapture.Requested)
                    Assert.That(GraphCapture.NativeWindows, Is.True, "capture requires isolated window tests");
                Debug.Log("USG-TEST Editor verified non-input desktop");
            }
            var window = CreateTestGraph();
            try
            {
                Assert.That(window.rootVisualElement.Q<GraphPanel>(), Is.Not.Null);
                if (!GraphCapture.NativeWindows)
                    Assert.That(window.rootVisualElement.panel, Is.Null, "the visual tree must stay detached");
            }
            finally { CloseGraph(window); }
        }

        internal static IEnumerator Until(Func<bool> found, string description)
        {
            double end = EditorApplication.timeSinceStartup + 10;
            while (!found() && EditorApplication.timeSinceStartup < end) yield return null;
            Assert.That(found(), Is.True, description);
        }

        [UnityTest]
        public IEnumerator EditWindowInspectsRealAssetAndCanNavigateWithoutOpeningAuthoredScenes()
        {
            var window = CreateTestGraph();
            var count = UnityEngine.SceneManagement.SceneManager.sceneCount;
            try
            {
                var root = window.rootVisualElement;
                yield return Until(() => root.Q("scene/Terrain") != null, "Town catalog was not drawn");
                var panel = root.Q<GraphPanel>();
                var graph = root.Q<GraphView>();
                Assert.That(graph, Is.Not.Null, "Unity GraphView is the editor surface");
                Assert.That(graph.nodes.ToList().Count, Is.EqualTo(4));
                Assert.That(graph.edges.ToList().Count, Is.EqualTo(3));
                Assert.That(graph.edges.ToList().All(e => e.input.connected && e.output.connected), Is.True);
                Assert.That(graph.graphElements.ToList().All(e => (e.capabilities & Capabilities.Deletable) == 0));
                Assert.That(panel.Document.Edges.Count, Is.EqualTo(3));
                Assert.That(panel.Document.Issues, Is.Empty);
                panel.Select("scene/A");
                Assert.That(root.Q<Label>("selection").text, Is.EqualTo("A"));
                Assert.That(graph.selection.Single(), Is.SameAs(graph.Q<Node>("scene/A")));
                graph.ClearSelection();
                graph.AddToSelection(graph.Q<Node>("scene/B"));
                yield return null;
                Assert.That(root.Q<Label>("selection").text, Is.EqualTo("B"));
                panel.Select("scene/A");
                Assert.That(root.Query<Label>().ToList().Any(l => l.text?.Contains("DoorLink.destination") == true));
                var search = root.Q<ToolbarSearchField>("search");
                void Search(string input)
                {
                    if (search.panel == null) panel.Search(input);
                    else search.value = input;
                }
                panel.Select("scene/Terrain");
                Search("B");
                Assert.That(root.Q<Label>("selection").text, Is.EqualTo("B"), "a matching key should win over its neighbors");
                Search("not-in-this-town");
                Assert.That(root.Q<Label>("selection"), Is.Null);
                Search("Audio");
                Assert.That(root.Q("scene/Audio"), Is.Not.Null);
                Assert.That(root.Q("scene/Terrain"), Is.Null);
                Search("");
                Assert.That(root.Q("scene/Terrain"), Is.Not.Null);
                Assert.That(UnityEngine.SceneManagement.SceneManager.sceneCount, Is.EqualTo(count));
                Assert.That(UnityEditor.SceneManagement.EditorSceneManager.previewSceneCount, Is.Zero);
            }
            finally { CloseGraph(window); }
        }

        [Test]
        public void OpenWithDependenciesUsesOnlyRequiredScenesAndPreservesTheActiveScene()
        {
            var asset = AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>(Paths.GraphCatalog);
            var doc = GraphDocument.Authoring(asset, new System.Collections.Generic.Dictionary<string, IndexedScene>
                { [Paths.East] = new SceneIndex().Read(Paths.East) });
            var active = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            var count = UnityEngine.SceneManagement.SceneManager.sceneCount;
            var original = EditorSceneManager.GetSceneManagerSetup();
            try
            {
                Assert.That(SceneNavigation.OpenRequired(doc.Scenes["A"]), Is.True);
                Assert.That(SceneNavigation.OpenRequired(doc.Scenes["A"]), Is.True);
                Assert.That(UnityEngine.SceneManagement.SceneManager.GetActiveScene(), Is.EqualTo(active));
                Assert.That(UnityEngine.SceneManagement.SceneManager.sceneCount, Is.EqualTo(count + 2));
                Assert.That(UnityEngine.SceneManagement.SceneManager.GetSceneByPath(Paths.East).isLoaded, Is.True);
                Assert.That(UnityEngine.SceneManagement.SceneManager.GetSceneByPath(Paths.Terrain).isLoaded, Is.True);
                Assert.That(UnityEngine.SceneManagement.SceneManager.GetSceneByPath(Paths.West).isLoaded, Is.False);
                doc.Scenes["Terrain"].Path = "Assets/Missing.unity";
                Assert.That(SceneNavigation.OpenRequired(doc.Scenes["A"]), Is.False);
            }
            finally
            {
                foreach (string path in new[] { Paths.East, Paths.Terrain, Paths.West })
                {
                    var scene = UnityEngine.SceneManagement.SceneManager.GetSceneByPath(path);
                    if (scene.IsValid() && original.All(s => s.path != path)) EditorSceneManager.CloseScene(scene, true);
                }
            }
        }

        [UnityTest]
        public IEnumerator ClosingADirtySceneDiscardsItsDraftLinksInTheOpenWindow()
        {
            var window = CreateTestGraph();
            var scene = EditorSceneManager.OpenScene(Paths.East, OpenSceneMode.Additive);
            try
            {
                var panel = window.rootVisualElement.Q<GraphPanel>();
                yield return Until(() => panel?.Document?.Scenes["A"].Index != null, "saved data");
                var source = scene.GetRootGameObjects().Single().GetComponentInChildren<DoorLink>(true);
                using var data = new SerializedObject(source);
                data.FindProperty("destination.exportId").stringValue = "Changed";
                data.ApplyModifiedPropertiesWithoutUndo();
                EditorSceneManager.MarkSceneDirty(scene);
                yield return Until(() => panel.Document.Scenes["A"].Index.Unsaved, "unsaved data");
                Assert.That(panel.Document.Scenes["A"].Index.References.Single().Id, Is.EqualTo("Changed"));
                data.FindProperty("destination.exportId").stringValue = "EditedAgain";
                data.ApplyModifiedProperties();
                Undo.FlushUndoRecordObjects();
                yield return Until(() => panel.Document.Scenes["A"].Index.References.Single().Id == "EditedAgain",
                    "editing while already dirty");
                EditorSceneManager.CloseScene(scene, true);
                yield return Until(() => panel.Document.Scenes["A"].Index.References.Single().Id == "Door",
                    "discarded draft must not stay visible");
            }
            finally
            {
                CloseGraph(window);
                if (scene.IsValid()) EditorSceneManager.CloseScene(scene, true);
            }
        }

        [UnityTest]
        public IEnumerator WindowAlreadyOpenWhenPlayStartsDropsRuntimeDataOnExit()
        {
            bool wasEnabled = EditorSettings.enterPlayModeOptionsEnabled;
            var original = EditorSettings.enterPlayModeOptions;
            var window = CreateTestGraph();
            try
            {
                EditorSettings.enterPlayModeOptionsEnabled = true;
                EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload;
                var root = window.rootVisualElement;
                GraphDocument Current() => root.Q<GraphPanel>()?.Document;
                yield return Until(() => Current()?.Scenes.Count == 4, "edit mode before play");
                yield return new EnterPlayMode(false);
                var asset = AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>(Paths.GraphCatalog);
                var first = new UnitySceneHost(asset.Build());
                var second = new UnitySceneHost(Paths.Catalog());
                yield return Until(() => Current()?.Sample?.RuntimeId == first.Runtime.RuntimeId, "first running host");
                var picker = root.Q<DropdownField>("hosts");
                Assert.That(picker.choices.Count, Is.EqualTo(2));
                Assert.That(picker.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                if (GraphCapture.NativeWindows && picker.panel != null)
                {
                    window.position = new Rect(10, 10, 840, 440);
                    yield return null;
                    yield return null;
                    GraphCapture.CheckTools(root, "commands", "view-options", "navigation");
                    picker.index = 1;
                    yield return Until(() => Current()?.Sample?.RuntimeId == second.Runtime.RuntimeId, "switch via dropdown");
                    Assert.That(Current().Scenes.Count, Is.EqualTo(7));
                }
                var stop = second.DisposeAsync().AsTask();
                // In a detached test the first host stays selected. Wait for
                // the next host list sample even if its selected ID is unchanged.
                yield return Until(() => stop.IsCompleted && picker.choices.Count == 1 &&
                    Current()?.Sample?.RuntimeId == first.Runtime.RuntimeId, "fallback when a host ends");
                Assert.That(picker.style.display.value, Is.EqualTo(DisplayStyle.None));
                stop.GetAwaiter().GetResult();
                var acquire = first.Runtime.Root.AcquireAsync("Audio", SceneMode.Run, "session");
                yield return Until(() => acquire.IsCompleted && Current()?.Scenes["Audio"].State.Phase == ScenePhase.Active,
                    "audio was loaded");
                acquire.GetAwaiter().GetResult();
                stop = first.DisposeAsync().AsTask();
                yield return Until(() => stop.IsCompleted && Current() == null, "last host retired");
                stop.GetAwaiter().GetResult();
                yield return new ExitPlayMode();
                yield return Until(() => Current()?.Scenes.Count == 4 && Current().Sample == null, "editing again");
                Assert.That(Current().Scopes, Is.Empty);
            }
            finally
            {
                EditorSettings.enterPlayModeOptions = original;
                EditorSettings.enterPlayModeOptionsEnabled = wasEnabled;
                if (window) CloseGraph(window);
            }
        }

        [UnityTest]
        public IEnumerator WorldTracksOnlyGrantedRunsAndReportsAutomaticHoldAndConsumption()
        {
            var reader = new SceneIndex();
            foreach (var e in AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>(Paths.PreloadCatalog).scenes)
                reader.Read(e.assetPath);
            yield return new EnterPlayMode();
            var asset = AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>(Paths.PreloadCatalog);
            var window = CreateTestGraph();
            var host = new UnitySceneHost(asset.Build());
            try
            {
                var root = window.rootVisualElement;
                var panel = root.Q<GraphPanel>();
                var world = host.Runtime.Root.CreateChild("World");
                var east = world.AcquireAsync("A", SceneMode.Run, "visit east");
                yield return Until(() => east.IsCompleted && panel.Document?.Scenes["Audio"].State.Preload?.State ==
                    ScenePreloadState.Held, "automatic Hold in the second ring");
                Assert.That(panel.Document.Scenes["B"].State.Phase, Is.EqualTo(ScenePhase.Held));
                Assert.That(panel.Document.Scenes["B"].State.Owners.Single().OwnerPath, Is.EqualTo("App/AutoPreload"));
                var heldList = new GraphTable(true, _ => { }, () => { }) { Filter = GraphRowFilter.Preloaded };
                heldList.Display(panel.Document, "", null, true, false);
                Assert.That(heldList.itemsSource.Cast<GraphNode>().Select(n => n.Key), Is.EquivalentTo(new[] { "B", "Audio" }));
                var inherited = Retention.Explain(panel.Document.Scenes["Terrain"])
                    .Single(reason => reason.Path == "App/AutoPreload → B → Terrain");
                Assert.That(inherited.Text, Does.Contain("A から 1 段"));
                Assert.That(root.Q<Label>("selection").text, Is.EqualTo("A"));
                Assert.That(root.Q<ToolbarButton>("current").text, Does.Contain("App/World"));
                Assert.That(root.Q<ToolbarToggle>("tracking").value, Is.True);
                Assert.That(root.Query<Group>().ToList().Count, Is.EqualTo(2));
                Assert.That(root.Q<IntegerField>("estimate"), Is.Null);
                Assert.That(root.Q<GraphView>().edges.ToList().All(e => (e.capabilities & Capabilities.Deletable) == 0));
                var index = new SceneIndex();
                var entries = asset.scenes.ToDictionary(e => e.assetPath,
                    e => index.Cached(e.assetPath) ?? panel.Document.Scenes[e.key].Index);
                yield return GraphCapture.Save(GraphDocument.Authoring(asset, entries), "scene/A", "authoring", asset, panel.StartTest);
                yield return GraphCapture.Save(GraphDocument.Authoring(asset, entries), "scene/A", "docked", asset, panel.StartTest);
                yield return GraphCapture.Save(panel.Document, "scene/B", "preload", asset);
                var west = world.AcquireAsync("B", SceneMode.Run, "visit west");
                yield return Until(() => west.IsCompleted && root.Q<Label>("selection")?.text == "B",
                    "tracking followed a new direct Run");
                var detail = new GraphInspector(_ => { });
                string[] Sources()
                {
                    detail.Show(panel.Document, panel.Document.Scenes["Audio"]);
                    return detail.Query<Label>(className: "preload-route").ToList().Select(l => l.text).ToArray();
                }
                var hold = panel.Document.Scenes["Audio"].State.Owners.Single().LeaseId;
                Assert.That(Sources(), Is.EquivalentTo(new[]
                    { "App/World → A → B → Audio", "App/World → B → Audio" }));
                var doc = panel.Document;
                var layout = new GraphLayout(doc, new GraphQuery(), doc.Scenes["Audio"]);
                var owner = doc.Scopes.Values.Single(s => s.Path == "App/World");
                var worldY = layout.Boxes[owner].center.y;
                var first = doc.Scenes["A"];
                Assert.That(worldY, Is.InRange(first.Layout.position.y + layout.Boxes[first].height,
                    doc.Scenes["B"].Layout.position.y), "the shared owner fits between both targets");
                yield return GraphCapture.Save(panel.Document, "scene/Audio", "sources", asset);
                var lower = host.Runtime.SetPreloadLimitsAsync(new ScenePreloadLimits(1, 2, 16));
                yield return Until(() => lower.IsCompleted && panel.Document.Sample.PreloadLimits.Depth == 1,
                    "the live host changed its search radius");
                lower.GetAwaiter().GetResult();
                Assert.That(Sources(), Is.EqualTo(new[] { "App/World → B → Audio" }));
                Assert.That(panel.Document.Scenes["Audio"].State.Owners.Single().LeaseId, Is.EqualTo(hold));
                var release = east.GetAwaiter().GetResult().DisposeAsync().AsTask();
                yield return Until(() => release.IsCompleted && panel.Document.Scenes["A"].State.Phase == ScenePhase.Absent,
                    "previous area returned");
                release.GetAwaiter().GetResult();
                Assert.That(panel.Document.Scenes["B"].State.Preload.State, Is.EqualTo(ScenePreloadState.Consumed));
                yield return GraphCapture.Save(panel.Document, "scene/B", "tracking", asset);
                panel.Select("scene/Terrain");
                Assert.That(root.Q<ToolbarToggle>("tracking").value, Is.False);
                var sound = world.AcquireAsync("Audio", SceneMode.Run, "play audio");
                yield return Until(() => sound.IsCompleted && panel.Document.Scenes["Audio"].State.Phase == ScenePhase.Active,
                    "audio promoted");
                Assert.That(root.Q<Label>("selection").text, Is.EqualTo("Terrain"), "manual selection remains stable");
                var end = host.DisposeAsync().AsTask();
                yield return Until(() => end.IsCompleted && panel.Document == null, "preload demo released");
                end.GetAwaiter().GetResult();
            }
            finally
            {
                CloseGraph(window);
                _ = host.DisposeAsync();
            }
            yield return new ExitPlayMode();
        }

        [UnityTest]
        public IEnumerator OpenWindowFollowsAcquisitionsAndReleasesWithoutManualRefreshOrNewOwners()
        {
            yield return new EnterPlayMode();
            var window = CreateTestGraph();
            var host = new UnitySceneHost(AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>(Paths.GraphCatalog).Build());
            try
            {
                var app = host.Runtime.Root;
                var world = app.CreateChild("World");
                var quest = app.CreateChild("Quest");
                var hud = app.CreateChild("HUD");
                using var watch = hud.Observe(new SceneRef<GameObject>("A", "Door"), _ => { }, () => { });
                var map = app.CreateChild("Map");
                var work = Task.WhenAll(world.AcquireAsync("A", SceneMode.Run, "プレイヤーの現在地"),
                    quest.AcquireAsync("A", SceneMode.Hold, "クエスト 42 の帰還地点"),
                    map.AcquireAsync("B", SceneMode.Run, "マップを表示中"),
                    app.AcquireAsync("Audio", SceneMode.Run, "BGM"));
                yield return Until(() => work.IsCompleted, "acquires timed out");
                work.GetAwaiter().GetResult();
                var root = window.rootVisualElement;
                var panel = root.Q<GraphPanel>();
                yield return Until(() => panel?.Document?.Scenes["Terrain"].State.Owners.Count == 2 &&
                    panel.Document.Scenes["A"].State.Owners.Count == 2 &&
                    panel.Document.Scenes["B"].State.Phase == ScenePhase.Active &&
                    panel.Document.Scenes["Audio"].State.Phase == ScenePhase.Active, "all leases acquired");
                panel.Select("scene/Terrain");
                var routes = root.Query<Label>(className: "reason-path").ToList();
                Assert.That(routes.Select(l => l.text), Is.EquivalentTo(new[]
                    { "App/Quest → A → Terrain", "App/Map → B → Terrain", "App/World → A → Terrain" }));
                var view = root.Q<GraphCanvas>();
                Assert.That(view.edges.ToList().Count, Is.EqualTo(6), "only the four direct and two forwarded claims");
                Assert.That(root.Q<Button>("show-holders"), Is.Not.Null);
                Assert.That(root.Q<Label>("phase")?.text, Does.Contain("稼働中"));
                Assert.That(root.Q<Foldout>("history")?.value, Is.False, "keep events out of the way");
                var reasons = root.Query<Label>(className: "detail").ToList();
                var questReason = reasons.Single(r => r.text.Contains("クエスト 42"));
                Assert.That(questReason.text, Does.Contain("Hold").And.Not.Contain("Lease #"));
                Assert.That(questReason.tooltip, Does.Contain("Lease #"));
                yield return GraphCapture.Save(panel.Document, "scene/Terrain", "live", startTest: panel.StartTest);
                var trace = root.Q<Button>("show-holders");
                if (!GraphCapture.NativeWindows || root.panel == null)
                    panel.SetView(GraphArea.Owners);
                else
                {
                    yield return Until(() => trace.worldBound.width > 0, "trace button");
                    var center = trace.worldBound.center;
                    yield return Drag(trace, center, center);
                }
                Assert.That(view.nodes.ToList().Select(n => n.title), Has.No.Member("Audio"));
                Assert.That(view.edges.ToList().Count, Is.EqualTo(5));
                Assert.That(root.Q<Button>("show-holders")?.text, Does.Contain("解除"));
                yield return GraphCapture.Save(panel.Document, "scene/Terrain", "owners");
                Button QuestButton(string name) => root.Query<Label>(className: "reason-path").ToList()
                    .Single(l => l.text.StartsWith("App/Quest")).parent.Q<Button>(name);
                if (GraphCapture.NativeWindows)
                {
                    var route = QuestButton("reason-route");
                    yield return Until(() => route.worldBound.width > 0, "single route");
                    var at = route.worldBound.center;
                    yield return Drag(route, at, at);
                    Assert.That(panel.ActiveRoute?.Origin.Key, Is.EqualTo("Quest"));
                    Assert.That(root.Query<Label>(className: "detail").ToList()
                        .Single(r => r.text.Contains("クエスト 42")).text, Does.Contain("Lease #"));
                    Assert.That(view.edges.ToList().Count, Is.EqualTo(2));
                    var all = root.Q<Button>("show-holders");
                    yield return Until(() => all.worldBound.width > 0, "all owners");
                    at = all.worldBound.center;
                    yield return Drag(all, at, at);
                    Assert.That(panel.ActiveRoute, Is.Null);
                    Assert.That(view.edges.ToList().Count, Is.EqualTo(5));
                }
                var origin = QuestButton("reason-origin");
                if (!GraphCapture.NativeWindows || root.panel == null)
                {
                    panel.Navigate(panel.Document.Scopes.Values.Single(s => s.Key == "Quest").Id);
                    Assert.That(root.Q<Label>("selection")?.text, Is.EqualTo("Quest"));
                    yield return GraphCapture.Save(panel.Document, "scene/Terrain", "origin");
                    panel.ReturnTo(0);
                }
                else
                {
                    yield return Until(() => origin.worldBound.width > 0, "inspect quest origin");
                    var jump = origin.worldBound.center;
                    yield return Drag(origin, jump, jump);
                    Assert.That(root.Q<Label>("selection")?.text, Is.EqualTo("Quest"));
                    yield return GraphCapture.Save(panel.Document, "scene/Terrain", "origin");
                    var crumb = root.Q<ToolbarBreadcrumbs>().Query<Button>().ToList().First();
                    yield return Until(() => crumb.worldBound.width > 0, "return to Terrain");
                    var back = crumb.worldBound.center;
                    yield return Drag(crumb, back, back);
                }
                Assert.That(root.Q<Label>("selection")?.text, Is.EqualTo("Terrain"));
                Assert.That(view.edges.ToList().Count, Is.EqualTo(5), "restore actual routes only");
                Assert.That(root.Q<Button>("show-holders")?.text, Does.Contain("解除"));
                panel.SetView(GraphArea.All);
                Assert.That(view.nodes.ToList().Select(n => n.title), Has.Member("Audio"));
                var freeze = root.Q<ToolbarToggle>("freeze");
                freeze.value = true;
                var snapshot = panel.Document;
                var returning = Task.WhenAll(world.DisposeAsync().AsTask(), map.DisposeAsync().AsTask());
                yield return Until(() => returning.IsCompleted, "Map cleanup timed out");
                returning.GetAwaiter().GetResult();
                Assert.That(host.Runtime.Explain("Terrain").Phase, Is.EqualTo(ScenePhase.Held));
                double nextPoll = EditorApplication.timeSinceStartup + .25;
                while (EditorApplication.timeSinceStartup < nextPoll) yield return null;
                Assert.That(panel.Document, Is.SameAs(snapshot), "freeze affects the displayed data only");
                freeze.value = false;
                yield return Until(() => panel.Document.Scenes["Terrain"].State.Phase == ScenePhase.Held &&
                    root.Query<Label>(className: "reason-path").ToList().Count == 1,
                    "only quest remains");
                Assert.That(root.Q<Label>(className: "reason-path").text, Is.EqualTo("App/Quest → A → Terrain"));
                Assert.That(host.Runtime.Explain("Terrain").Owners.Count, Is.EqualTo(1));
                yield return GraphCapture.Save(panel.Document, "scene/Terrain", "held");
                var repeated = quest.AcquireAsync("A", SceneMode.Hold, "クエスト 42 の帰還地点");
                yield return Until(() => repeated.IsCompleted && panel.Document.Scenes["Terrain"].Reasons.Count == 2,
                    "two leases with identical paths");
                repeated.GetAwaiter().GetResult();
                var labels = root.Query<Label>(className: "detail").ToList()
                    .Where(r => r.text.Contains("クエスト 42")).Select(r => r.text).ToArray();
                Assert.That(labels.Distinct().Count(), Is.EqualTo(2));
                Assert.That(labels, Has.All.Contains("Lease #"));
                returning = quest.DisposeAsync().AsTask();
                yield return Until(() => returning.IsCompleted, "Quest cleanup timed out");
                returning.GetAwaiter().GetResult();
                yield return Until(() => panel.Document.Scenes["Terrain"].State.Phase == ScenePhase.Absent,
                    "all owners have gone away");
                Assert.That(root.Q<Label>(className: "reason-path"), Is.Null);
                Assert.That(panel.Document.Scenes["A"].State.ObserverCount, Is.EqualTo(1));
                panel.Search("HUD");
                Assert.That(root.Q<Label>("selection")?.text, Is.EqualTo("HUD"),
                    "search can find an observer even with reference lines turned off");
                Assert.That(root.Query<Label>().ToList().Any(l => l.text.Contains("解放を妨げません")));
                panel.Search("");
                panel.Select("scene/Terrain");
                yield return GraphCapture.Save(panel.Document, "scene/A", "released");
                var failing = app.AcquireAsync("A", SceneMode.Run, "停止障害の確認");
                yield return Until(() => failing.IsCompleted, "acquire for cleanup test");
                var lease = failing.GetAwaiter().GetResult();
                Assert.That(host.TryGetScene(lease.InstanceId, out var scene), Is.True);
                scene.GetRootGameObjects().Single().GetComponent<FixtureController>().FailOnceAt = "deactivate";
                var stop = lease.DisposeAsync().AsTask();
                yield return Until(() => stop.IsCompleted, "injected failure");
                Assert.Throws<SceneCleanupException>(() => stop.GetAwaiter().GetResult());
                yield return Until(() => panel.Document.Scenes["A"].State.CanRetryCleanup, "quarantined scene");
                Assert.That(root.Q<Label>(className: "reason-path").text, Is.EqualTo("A → Terrain"));
                Assert.That(root.Query<Label>().ToList().Any(l => l.text?.Contains("停止処理で中断") == true &&
                    l.text.Contains("回収の再試行が可能") && l.text.Contains("Injected: deactivate")));
                yield return GraphCapture.Save(panel.Document, "scene/Terrain", "blocked");
                var retry = host.Runtime.RetryCleanupAsync(lease.InstanceId);
                yield return Until(() => retry.IsCompleted, "retry cleanup");
                retry.GetAwaiter().GetResult();
                yield return Until(() => panel.Document.Scenes["Terrain"].State.Phase == ScenePhase.Absent,
                    "dependency is released after retry");

                var end = host.DisposeAsync().AsTask();
                yield return Until(() => end.IsCompleted && panel.Document == null, "disposed host disappeared");
                end.GetAwaiter().GetResult();
            }
            finally
            {
                CloseGraph(window);
                _ = host.DisposeAsync();
            }
            yield return new ExitPlayMode();
        }
    }
}
