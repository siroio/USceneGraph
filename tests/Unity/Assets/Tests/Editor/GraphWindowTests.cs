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
using UnityEngine.Rendering;

namespace USceneGraph.Tests
{
    public sealed class GraphWindowTests
    {
        // Batch verification has no native window in -nographics. Exercise the same visual tree
        // and EditorApplication callbacks in both configurations.
        private static SceneGraphWindow ShowGraph()
        {
            var window = ScriptableObject.CreateInstance<SceneGraphWindow>();
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) window.CreateGUI();
            else window.Show();
            return window;
        }

        private static void CloseGraph(SceneGraphWindow window)
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) UnityEngine.Object.DestroyImmediate(window);
            else window.Close();
        }

        private static IEnumerator Until(Func<bool> found, string description)
        {
            double end = EditorApplication.timeSinceStartup + 10;
            while (!found() && EditorApplication.timeSinceStartup < end) yield return null;
            Assert.That(found(), Is.True, description);
        }

        [UnityTest]
        public IEnumerator EditWindowInspectsRealAssetAndCanNavigateWithoutOpeningAuthoredScenes()
        {
            var window = ShowGraph();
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
            var window = ShowGraph();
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
            var window = ShowGraph();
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
                if (picker.panel != null)
                {
                    picker.index = 1;
                    yield return Until(() => Current()?.Sample?.RuntimeId == second.Runtime.RuntimeId, "switch via dropdown");
                    Assert.That(Current().Scenes.Count, Is.EqualTo(7));
                }
                var stop = second.DisposeAsync().AsTask();
                yield return Until(() => stop.IsCompleted && Current()?.Sample?.RuntimeId == first.Runtime.RuntimeId,
                    "fallback when a host ends");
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
        public IEnumerator OpenWindowFollowsAcquisitionsAndReleasesWithoutManualRefreshOrNewOwners()
        {
            yield return new EnterPlayMode();
            var window = ShowGraph();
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
                yield return GraphCapture.Save(panel.Document, "scene/Terrain", "live");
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
                returning = quest.DisposeAsync().AsTask();
                yield return Until(() => returning.IsCompleted, "Quest cleanup timed out");
                returning.GetAwaiter().GetResult();
                yield return Until(() => panel.Document.Scenes["Terrain"].State.Phase == ScenePhase.Absent,
                    "all owners have gone away");
                Assert.That(root.Q<Label>(className: "reason-path"), Is.Null);
                Assert.That(panel.Document.Scenes["A"].State.ObserverCount, Is.EqualTo(1));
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
                Assert.That(root.Query<Label>().ToList().Any(l => l.text?.Contains("Injected: deactivate") == true));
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
