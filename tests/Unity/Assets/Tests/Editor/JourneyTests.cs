using System;
using System.Collections;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using USceneGraph.Fixtures;
using USceneGraph.Navigation;
using USceneGraph.Unity;
using USceneGraph.Unity.Editor;
using Object = UnityEngine.Object;

namespace USceneGraph.Tests
{
    public sealed class JourneyTests
    {
        private static SceneCatalogAsset Catalog() =>
            AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>(Paths.JourneyCatalog);

        [Test]
        public void CatalogCatchesSessionCyclesUnreachableNodesAndUnknownSceneKeys()
        {
            var catalog = Catalog();
            var scenes = catalog.Build();
            var nav = Object.Instantiate(catalog.navigation);
            try
            {
                nav.Validate(scenes);
                nav.sessions[0].parent = "Lobby";
                Assert.Throws<ArgumentException>(() => nav.Validate(scenes));
                nav.sessions[0].parent = "";
                nav.sessions[0].scenes = new[] { "Unknown" };
                Assert.Throws<ArgumentException>(() => nav.Validate(scenes));
                nav.sessions[0].scenes = Array.Empty<string>();
                nav.routes = Array.Empty<NavigationCatalogAsset.Link>();
                Assert.Throws<ArgumentException>(() => nav.Validate(scenes));
            }
            finally { Object.DestroyImmediate(nav); }
        }

        [Test]
        public void ServicesProduceOneEdgeAndRenamingUpdatesRelatedAssetsInASingleUndoGroup()
        {
            var source = Catalog();
            var catalog = Object.Instantiate(source);
            var nav = catalog.navigation = Object.Instantiate(source.navigation);
            var world = catalog.world = Object.Instantiate(source.world);
            try
            {
                var edit = new SceneGraphAuthoring(catalog);
                var index = new System.Collections.Generic.Dictionary<string, IndexedScene>();
                var doc = GraphDocument.Authoring(catalog, index);
                Assert.That(doc.Scenes["DebugOverlay"].DebugOnly);
                Assert.That(doc.Scenes["DebugOverlay"].Problems, Is.Empty);
                Assert.That(doc.Scenes["Terrain"].Incoming.Count(e => e.Kind == Relation.Dependency), Is.EqualTo(3));
                var player = GraphDocument.Authoring(catalog, index, false);
                Assert.That(player.Scenes.ContainsKey("DebugOverlay"), Is.False);
                var links = player.Scenes["Terrain"].Incoming.Where(e => e.Kind == Relation.Dependency).ToList();
                Assert.That(links.Count, Is.EqualTo(2));
                Assert.That(links.All(e => e.Service == "Ground"));
                Assert.Throws<ArgumentException>(() => edit.Connect("Terrain", "B", SceneLink.Required));
                Assert.Throws<InvalidOperationException>(() => edit.Disconnect("B", "Terrain", SceneLink.Required));
                Assert.Throws<InvalidOperationException>(() => edit.RemoveScenes(new[] { "B" }));
                Undo.IncrementCurrentGroup();
                edit.Rename("B", "West");
                Assert.That(nav.screens.Single(s => s.id == "Battle").scenes, Does.Contain("West"));
                Assert.That(world.areas.Single(a => a.key == "West").bounds.width, Is.GreaterThan(0));
                Assert.That(catalog.Build().Service("Ground").RequiredBy, Does.Contain(new SceneKey("West")));
                Undo.FlushUndoRecordObjects();
                Undo.PerformUndo();
                Assert.That(catalog.Build().Contains("B"));
                Assert.That(world.areas[1].key, Is.EqualTo("B"));
                Assert.That(nav.screens.Single(s => s.id == "Battle").scenes, Does.Contain("B"));
            }
            finally
            {
                foreach (var item in new Object[] { catalog, nav, world })
                {
                    Undo.ClearUndo(item);
                    Object.DestroyImmediate(item);
                }
            }
        }

        [UnityTest]
        public IEnumerator LiveGraphTracksNavigationIndependentlyOfTheSceneLedger()
        {
            yield return new EnterPlayMode();
            yield return Run();
            yield return new ExitPlayMode();
        }

        private static IEnumerator Await(Task task)
        {
            var until = EditorApplication.timeSinceStartup + 15;
            while (!task.IsCompleted && EditorApplication.timeSinceStartup < until) yield return null;
            Assert.That(task.IsCompleted, Is.True, "Journey operation timed out");
            task.GetAwaiter().GetResult();
        }

        [UnityTest]
        public IEnumerator JourneyWindowStartsOnceAndClosingWhileBusyReleasesItsHost()
        {
            if (!GraphCapture.NativeWindows) yield break;
            yield return new EnterPlayMode();
            yield return CheckDemo();
            yield return new ExitPlayMode();
        }

        private static IEnumerator CheckDemo()
        {
            // The project demo lives in Assembly-CSharp-Editor, outside the package test asmdef.
            var type = TypeCache.GetTypesDerivedFrom<EditorWindow>().Single(t => t.FullName == "USceneGraph.Tests.JourneyDemo");
            var live = new LiveGraph();
            var before = UnityEngine.SceneManagement.SceneManager.sceneCount;
            for (int i = 0; i < 2; ++i)
            {
                var window = (EditorWindow)ScriptableObject.CreateInstance(type);
                try
                {
                    window.Show();
                    var root = window.rootVisualElement;
                    Button Find(string caption) => root.Query<Button>().ToList().FirstOrDefault(b => b.text == caption);
                    void Submit(Button button)
                    {
                        using var submit = NavigationSubmitEvent.GetPooled();
                        submit.target = button;
                        button.SendEvent(submit);
                    }
                    yield return GraphWindowTests.Until(() => Find("デモ開始")?.worldBound.width > 0, "Journey command");
                    var start = Find("デモ開始");
                    Assert.That(Find("Scene Graph を開く"), Is.Not.Null);
                    Assert.That(Find("Navigation Graph を開く"), Is.Not.Null);
                    Assert.That(root.Q<ScrollView>(), Is.Not.Null);
                    Assert.That(Find("東区画へ").style.display.value, Is.EqualTo(DisplayStyle.None));
                    Submit(start);
                    Assert.That(start.enabledSelf, Is.False, "block double submit in the same frame");
                    Submit(start);
                    live.Poll();
                    Assert.That(live.RuntimeIds.Count, Is.EqualTo(1));
                    if (i == 1)
                    {
                        yield return GraphWindowTests.Until(() => Find("東区画へ").enabledSelf, "started");
                        Assert.That(start.style.display.value, Is.EqualTo(DisplayStyle.None));
                        Assert.That(Find("西区画へ").style.display.value, Is.EqualTo(DisplayStyle.Flex));
                        Submit(Find("編成へ"));
                        yield return GraphWindowTests.Until(() => Find("出撃を確認")?.enabledInHierarchy == true, "Party");
                        root.Q<IntegerField>().value = 23;
                        Submit(Find("出撃を確認"));
                        yield return GraphWindowTests.Until(() => Find("出撃")?.enabledInHierarchy == true, "Confirm");
                        Submit(Find("西区画へ"));
                        yield return GraphWindowTests.Until(() => Find("東区画へ").enabledSelf, "transfer");
                        Submit(Find("出撃"));
                        yield return GraphWindowTests.Until(() => Find("編成に戻る")?.enabledInHierarchy == true, "Battle");
                        Submit(Find("編成に戻る"));
                        yield return GraphWindowTests.Until(() => Find("出撃を確認")?.enabledInHierarchy == true, "restored Party");
                        Assert.That(root.Q<IntegerField>().value, Is.EqualTo(23));
                        Submit(Find("終了して解放"));
                        yield return GraphWindowTests.Until(() => start.enabledSelf, "released");
                        Assert.That(start.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                        Assert.That(Find("終了して解放").style.display.value, Is.EqualTo(DisplayStyle.None));
                    }
                }
                finally { window.Close(); }
                yield return GraphWindowTests.Until(() =>
                {
                    live.Poll();
                    return live.RuntimeIds.Count == 0 && UnityEngine.SceneManagement.SceneManager.sceneCount == before;
                }, "Demo left no hosts or loaded scenes");
            }
            Debug.Log("USG-TEST native Journey closed during start, reopened, restored slot 23, released all scenes");
        }

        private static IEnumerator Run()
        {
            var live = new LiveGraph();
            var root = new VisualElement();
            var demo = new JourneySession(Catalog(), root);
            var graph = new GraphPanel(_ => { }, _ => { }, () => { });
            var host = demo.Host;
            var nav = host.Navigation;
            yield return Await(demo.StartAsync());
            yield return Await(demo.PartyAsync());
            yield return Await(host.Runtime.WhenIdleAsync());
            root.Q<IntegerField>().value = 6;
            Assert.That(host.Runtime.Explain("B").Phase, Is.EqualTo(ScenePhase.Held), "Party route preloads Battle");
            live.Poll(host.Runtime.RuntimeId);
            Assert.That(live.Navigation.Entries.Single(e => e.HasInput).Screen, Is.EqualTo("Party"));
            var question = demo.AskAsync();
            yield return Await(question);
            Assert.That(question.Result.Change.Succeeded);
            live.Poll(host.Runtime.RuntimeId);
            Assert.That(live.Navigation.Entries.Single(e => e.HasInput).Screen, Is.EqualTo("Confirm"));
            Assert.That(live.Navigation.Entries.Last().OwnerScopeId, Is.EqualTo(demo.Quest.ScopeId));
            graph.Mode(true, Catalog());
            graph.Display(live.Document, true);
            graph.ShowActivities(live.Navigation, live.World);
            Assert.That(graph.Q<Label>("stack-summary").text, Does.Contain(live.Navigation.Tab));
            Assert.That(graph.Q<ListView>("stack-list").itemsSource[0].ToString(), Does.Contain("入力中　Confirm"));
            Assert.That(graph.Q<ListView>("stream-list").itemsSource.Count, Is.EqualTo(1));
            var tabs = graph.Q<TabView>("detail-tabs");
            tabs.activeTab = graph.Q<Tab>("stack-tab");
            yield return GraphCapture.Save(live.Document, "scene/A", "stack", activity: live, runtime: host.Runtime);
            yield return Await(demo.TravelAsync(JourneySession.West));
            live.Poll(host.Runtime.RuntimeId);
            graph.Display(live.Document, false);
            graph.ShowActivities(live.Navigation, live.World);
            Assert.That(tabs.activeTab.name, Is.EqualTo("stack-tab"));
            Assert.That(host.Runtime.Explain("A").Phase, Is.EqualTo(ScenePhase.Held));
            Assert.That(host.Runtime.Explain("B").Phase, Is.EqualTo(ScenePhase.Active));
            yield return GraphCapture.Save(live.Document, "scene/B", "stream", activity: live);
            yield return Await(question.Result.Ticket.ResolveAsync(true));
            var battle = nav.PushAsync(demo.Program.Screen<int>("Battle"), 1);
            yield return Await(battle);
            Assert.That(battle.Result.Succeeded, Is.True, battle.Result.ToString());
            Assert.That(nav.Inspect().History.Last(e => e.Outcome.HasValue).Target, Is.EqualTo("Battle"));
            var back = nav.BackAsync();
            yield return Await(back);
            Assert.That(back.Result.Succeeded, Is.True, back.Result.ToString());
            Assert.That(root.Q<IntegerField>().value, Is.EqualTo(6));
            yield return Await(demo.DisposeAsync().AsTask());
            live.Poll();
            graph.ShowActivities(live.Navigation, live.World);
            Assert.That(graph.Q<Tab>("stack-tab"), Is.Null);
            Assert.That(graph.Q<Tab>("stream-tab"), Is.Null);
            graph.Mode(false, Catalog());
            Assert.That(graph.Q<Tab>("workset-tab"), Is.Not.Null);
            Assert.That(root.childCount, Is.Zero);
            Debug.Log("USG-TEST live UI + world tabs, route preload, restored slot 6, no retained views");
        }
    }
}
