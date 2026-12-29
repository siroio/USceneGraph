using System;
using System.Collections;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using USceneGraph.Fixtures;
using USceneGraph.Unity;
using USceneGraph.Unity.Editor;

namespace USceneGraph.Tests
{
    public sealed class PreviewTests
    {
        private static IEnumerator Await(Task task)
        {
            double until = EditorApplication.timeSinceStartup + 15;
            while (!task.IsCompleted && EditorApplication.timeSinceStartup < until) yield return null;
            Assert.That(task.IsCompleted, Is.True, "Graph preview timed out");
            task.GetAwaiter().GetResult();
        }

        [UnityTest]
        public IEnumerator OverlayOutsideTheBuildListBorrowsTheLiveHostAndOnlyReturnsItsOwnDemand()
        {
            yield return new EnterPlayMode();
            yield return ExerciseDebugScene();
            yield return new ExitPlayMode();
        }

        private static IEnumerator ExerciseDebugScene()
        {
            var asset = AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>(Paths.JourneyCatalog);
            var debug = "DebugOverlay";
            Assert.That(SceneUtility.GetBuildIndexByScenePath(Paths.Debug), Is.LessThan(0));
            Assert.That(asset.Build(false).Contains(debug), Is.False);
            Assert.That(USceneGraph.Fixtures.Generated.SceneBindings.CreateCatalog().Contains(debug), Is.False);
            var game = new UnitySceneHost(asset.Build());
            var live = new LiveGraph();
            var panel = new GraphPanel(_ => { }, _ => { }, () => { });
            panel.Mode(true, asset);
            try
            {
                var run = game.Runtime.Root.AcquireAsync("A", SceneMode.Run, "Walking");
                yield return Await(run);
                var initial = SceneManager.sceneCount;
                var terrain = game.Runtime.Explain("Terrain").InstanceId;
                live.Poll(game.Runtime.RuntimeId);
                panel.Display(live.Document, true);
                panel.Select("scene/A");
                Assert.That(panel.Q<Button>("debug-scene"), Is.Null, "game-owned scene");
                panel.Select("scene/" + debug);
                Assert.That(panel.Q<Button>("debug-scene")?.text, Is.EqualTo("デバッグ追加"));
                Assert.That(game.Runtime.Explain(debug).Owners, Is.Empty, "inspection cannot load");
                yield return Await(panel.Preview.ToggleDebugAsync(live.Document.Sample.RuntimeId, debug));
                Assert.That(SceneManager.GetSceneByPath(Paths.Debug).isLoaded);
                Assert.That(SceneManager.sceneCount, Is.EqualTo(initial + 1));
                Assert.That(game.Runtime.Explain("Terrain").Owners.Count, Is.EqualTo(2));
                live.Poll();
                panel.Display(live.Document, false);
                Assert.That(panel.Q<Button>("debug-scene")?.text, Is.EqualTo("デバッグ解除"));
                Assert.That(live.Document.Scenes[debug].Reasons.Any(r => r.Origin.Key == "EditorDebug"));
                yield return Await(panel.Preview.ToggleDebugAsync(game.Runtime.RuntimeId, debug));
                Assert.That(SceneManager.sceneCount, Is.EqualTo(initial));
                Assert.That(game.Runtime.Explain("Terrain").InstanceId, Is.EqualTo(terrain));
                Assert.That(run.Result.IsValid);
                yield return Await(panel.Preview.ToggleDebugAsync(game.Runtime.RuntimeId, debug));
                yield return Await(panel.Preview.StopAsync());
                Assert.That(game.Runtime.Explain(debug).Owners, Is.Empty);
                Assert.That(run.Result.IsValid);
                Assert.That(game.Runtime.Root.IsOpen);
                Assert.That(SceneManager.sceneCount, Is.EqualTo(initial));
                Debug.Log("USG-TEST off-list Editor scene opened twice, release and window close preserved game and Terrain");
            }
            finally
            {
                _ = panel.Preview.StopAsync();
                _ = game.DisposeAsync();
            }
            yield return Await(game.DisposeAsync().AsTask());
        }

        [UnityTest]
        public IEnumerator PreviewSwitchAdoptsPreloadAndOnlyReturnsItsOwnPins()
        {
            yield return new EnterPlayMode();
            int count = SceneManager.sceneCount;
            var startScene = EditorSceneManager.playModeStartScene;
            var asset = AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>(Paths.PreloadCatalog);
            var preview = new GraphPreview();
            var live = new LiveGraph();
            try
            {
                yield return Await(preview.StartAsync(asset, "A"));
                yield return Await(preview.Runtime.WhenIdleAsync());
                live.Poll();
                var first = live.Document.Scenes["B"].State;
                Assert.That(first.Preload.State, Is.EqualTo(ScenePreloadState.Held));
                Assert.That(live.Document.LatestRun.To.Key, Is.EqualTo("A"));
                yield return Await(preview.TogglePinAsync("A"));
                yield return Await(preview.SwitchAsync("B"));
                yield return Await(preview.Runtime.WhenIdleAsync());
                live.Poll();
                Assert.That(live.Document.Scenes["B"].State.InstanceId, Is.EqualTo(first.InstanceId));
                Assert.That(live.Document.LatestRun.To.Key, Is.EqualTo("B"));
                Assert.That(live.Document.Scenes["A"].State.Phase, Is.EqualTo(ScenePhase.Held));
                Assert.That(preview.Pinned("A"), Is.True);
                yield return Await(preview.TogglePinAsync("A"));
                yield return Await(preview.Runtime.WhenIdleAsync());
                Assert.That(preview.Runtime.Explain("A").Phase, Is.EqualTo(ScenePhase.Absent));
                yield return Await(preview.StopAsync());
                live.Poll();
                Assert.That(live.Document, Is.Null);
                Assert.That(SceneManager.sceneCount, Is.EqualTo(count));
                Assert.That(EditorSceneManager.playModeStartScene, Is.SameAs(startScene));
            }
            finally { _ = preview.StopAsync(); }
            yield return new ExitPlayMode();
        }

        [UnityTest]
        public IEnumerator AGameHostPreventsPreviewAndFailedSwitchKeepsThePreviousRun()
        {
            yield return new EnterPlayMode();
            var asset = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>(Paths.PreloadCatalog));
            asset.scenes = asset.scenes.Append(new SceneCatalogAsset.Entry("Invalid", Paths.Missing)).ToArray();
            var game = new UnitySceneHost(asset.Build());
            var preview = new GraphPreview();
            try
            {
                var refused = preview.StartAsync(asset, "A");
                yield return null;
                Assert.Throws<InvalidOperationException>(() => refused.GetAwaiter().GetResult());
                Assert.That(preview.Runtime, Is.Null);
                Assert.That(game.Runtime.Root.IsOpen, Is.True);
                yield return Await(game.DisposeAsync().AsTask());
                yield return Await(preview.StartAsync(asset, "A"));
                var failed = preview.SwitchAsync("Invalid");
                double end = EditorApplication.timeSinceStartup + 15;
                while (!failed.IsCompleted && EditorApplication.timeSinceStartup < end) yield return null;
                Assert.That(failed.IsCompleted, Is.True);
                Assert.Throws<SceneOperationException>(() => failed.GetAwaiter().GetResult());
                Assert.That(preview.Current, Is.EqualTo("A"));
                Assert.That(preview.Runtime.Explain("A").Phase, Is.EqualTo(ScenePhase.Active));
                yield return Await(preview.StopAsync());
                Assert.That(preview.Runtime, Is.Null);
            }
            finally
            {
                _ = game.DisposeAsync();
                _ = preview.StopAsync();
                UnityEngine.Object.DestroyImmediate(asset);
            }
            yield return new ExitPlayMode();
        }

        [Test]
        public void OpeningAnAuthoredGroupIncludesHardDependenciesButNeverPreloadCandidates()
        {
            var asset = AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>(Paths.PreloadCatalog);
            var doc = GraphDocument.Authoring(asset, new System.Collections.Generic.Dictionary<string, IndexedScene>());
            var original = EditorSceneManager.GetSceneManagerSetup();
            var active = SceneManager.GetActiveScene();
            try
            {
                Assert.That(SceneNavigation.OpenGroup(doc, "World"), Is.True);
                Assert.That(SceneManager.GetSceneByPath(Paths.East).isLoaded);
                Assert.That(SceneManager.GetSceneByPath(Paths.West).isLoaded);
                Assert.That(SceneManager.GetSceneByPath(Paths.Terrain).isLoaded);
                Assert.That(SceneManager.GetSceneByPath(Paths.Audio).isLoaded, Is.False);
                Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(active));
            }
            finally
            {
                foreach (var item in new[] { Paths.West, Paths.East, Paths.Audio, Paths.Terrain })
                {
                    var scene = SceneManager.GetSceneByPath(item);
                    if (scene.IsValid() && original.All(s => s.path != item)) EditorSceneManager.CloseScene(scene, true);
                }
            }
        }
    }
}
