#if !UNITY_EDITOR
using System;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.SceneManagement;
using USceneGraph.Unity;

namespace USceneGraph.Fixtures
{
    // Runs only in a built player of this test project when explicitly requested.
    internal static class PlayerSmoke
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static async void Start()
        {
            if (!Environment.GetCommandLineArgs().Contains("-usgSmoke")) return;
            try
            {
                Check(Application.isBatchMode && SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null,
                    "The smoke test must run in batch mode without graphics.");
                if (Application.platform == RuntimePlatform.WindowsPlayer)
                {
                    Check(TestDesktop.IsolatedRun(), "The smoke Player must run on its own non-input desktop.");
                    Debug.Log("USG-TEST Windows Player verified non-input desktop");
                }
#if ENABLE_IL2CPP
                Debug.Log("USG-TEST Backend IL2CPP");
#else
                Debug.Log("USG-TEST Backend Mono");
#endif
                var run = VerifyAsync();
                if (await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(75))) != run)
                    throw new TimeoutException("Scene cycle did not finish");
                await run;
                Debug.Log($"USG-TEST PASS Unity {Application.unityVersion} {Application.platform}");
                Application.Quit(0);
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                Application.Quit(1);
            }
        }

        private static async Task VerifyAsync()
        {
            var bootstrap = SceneManager.GetActiveScene();
            Check(bootstrap.path == Paths.Bootstrap && SceneManager.sceneCount == 1, "Bootstrap");
            Check(SceneUtility.GetBuildIndexByScenePath(Paths.Debug) < 0 &&
                !Generated.SceneBindings.CreateCatalog().Contains("DebugOverlay"), "Debug scene leaked into the build");
            Debug.Log("USG-TEST DebugOverlay absent from Player scene list and generated catalog");
            await using var host = new UnitySceneHost(Paths.Catalog(), new SceneRuntimeOptions { TrackDependencyReads = true });
            var app = host.Runtime.Root;
            var world = app.CreateChild("World");
            var quest = app.CreateChild("Quest");
            var audio = await app.AcquireAsync("Audio", SceneMode.Run, "session");
            var pin = await quest.AcquireAsync("A", SceneMode.Hold, "quest");
            var east = SceneManager.GetSceneByPath(Paths.East);
            var terrain = SceneManager.GetSceneByPath(Paths.Terrain);
            var entry = east.GetRootGameObjects().Single().GetComponent<SceneEntry>();
            var probe = entry.ContentRoot.GetComponent<ContentProbe>();
            Check(terrain.isLoaded && !entry.ContentRoot.activeSelf && probe.Awakes == 0, "Cold Hold");
            Debug.Log($"USG-TEST Hold scenes={SceneManager.sceneCount} awake={probe.Awakes}");

            var a = world.AcquireAsync("A", SceneMode.Run, "player");
            var a2 = app.AcquireAsync("A", SceneMode.Run, "debug");
            var b = world.AcquireAsync("B", SceneMode.Run, "neighbor");
            await Task.WhenAll(a, a2, b);
            var west = SceneManager.GetSceneByPath(Paths.West);
            Check(east != west && east.name == west.name && SceneManager.sceneCount == 5, "Two additive areas");
            Check((await a).InstanceId == pin.InstanceId && probe.Awakes == 1, "Reuse held instance");
            var left = entry.GetComponent<FixtureController>();
            var right = west.GetRootGameObjects().Single().GetComponent<FixtureController>();
            Check(left.Terrain.TryGet(out var service) && right.Terrain.TryGet(out var other)
                && ReferenceEquals(service, other), "Shared terrain service");
            var old = (await a).Require<GameObject>("Door");
            var debug = (await a2).Require<GameObject>("Door");
            Check(old.TryGet(out var door) && debug.TryGet(out var copy) && door == copy, "Shared door");
#if DEVELOPMENT_BUILD
            PlayerAllocations.CheckReferences(host, await a, left.Activation);
            await PlayerAllocations.CheckPredictionsAsync(host);
#endif
            Debug.Log($"USG-TEST Run scenes={SceneManager.sceneCount} awake={probe.Awakes} " +
                $"A={east.handle} B={west.handle} Terrain={terrain.handle} door={door.name}");

            await world.DisposeAsync();
            Check(!old.TryGet(out _) && debug.TryGet(out _) && terrain.isLoaded && !west.isLoaded, "Owner exit");
            await (await a2).DisposeAsync();
            Check(!debug.TryGet(out _) && !entry.ContentRoot.activeSelf && terrain.isLoaded, "Demote");
            var again = await app.AcquireAsync("A", SceneMode.Run, "return");
            Check(again.InstanceId == pin.InstanceId && !debug.TryGet(out _) && probe.Awakes == 1
                && probe.Enables == 2, "Reactivate");
            await quest.DisposeAsync();
            Check(again.Require<GameObject>("Door").TryGet(out _), "Release pin");
            await again.DisposeAsync();
            Check(!terrain.isLoaded && !east.isLoaded && door == null, "Last release");
            Check(audio.Require<AudioSource>("Mixer").TryGet(out _) && SceneManager.sceneCount == 2, "Audio survives");
            await host.DisposeAsync();
            Check(SceneManager.GetActiveScene() == bootstrap && SceneManager.sceneCount == 1, "No scene leaks");
            Debug.Log($"USG-TEST Released scenes={SceneManager.sceneCount} active={bootstrap.path}");
            var generated = Resources.Load<PlayerGraph>("USceneGraphPlayerProbe");
            Check(generated && generated.catalog, "Missing test graph. Run Verify.ps1 -PrepareDemo.");
            await generated.VerifyAsync();
            Check(SceneManager.sceneCount == 1 && SceneManager.GetActiveScene() == bootstrap, "Generated program leaked");
            await PreloadAsync();
            await using (var journey = new UnitySceneHost(Paths.Catalog()))
                await JourneySmoke.RunAsync(journey, 12);
            await PlayerSoak.RunAsync();
            await LastSceneAsync(bootstrap);
        }

        private static async Task PreloadAsync()
        {
            var catalog = new SceneCatalog(new[]
            {
                SceneDefinition.ForAsset("A", Paths.East, "Terrain").WithPreload(10, 0, "B"),
                SceneDefinition.ForAsset("B", Paths.West, "Terrain").WithPreload(8, 1, "Audio"),
                SceneDefinition.ForAsset("Terrain", Paths.Terrain).WithPreload(40),
                SceneDefinition.ForAsset("Audio", Paths.Audio).WithPreload(5)
            }, new ScenePreloadLimits(2, 2, 13));
            await using var host = new UnitySceneHost(catalog);
            var runtime = host.Runtime;
            var a = await runtime.Root.AcquireAsync("A", SceneMode.Run, "enter");
            await runtime.WhenIdleAsync();
            var next = runtime.Explain("B");
            Check(next.Preload?.State == ScenePreloadState.Held &&
                runtime.Explain("Audio").Preload?.Distance == 2, "Automatic preload");
            Check(host.TryGetScene(next.InstanceId, out var scene) && SceneManager.sceneCount == 5, "Additive preload");
            var entry = scene.GetRootGameObjects().Single().GetComponent<SceneEntry>();
            var probe = entry.ContentRoot.GetComponent<ContentProbe>();
            Check(probe.Awakes == 0, "Preload must not activate content");
            var b = await runtime.Root.AcquireAsync("B", SceneMode.Run, "travel");
            await a.DisposeAsync();
            await runtime.SetPreloadLimitsAsync(ScenePreloadLimits.Disabled);
            await runtime.WhenIdleAsync();
            Check(next.InstanceId == b.InstanceId && probe.Awakes == 1 && b.IsValid &&
                runtime.Explain("B").Preload?.State == ScenePreloadState.Consumed, "Preload promotion");
            Check(SceneManager.sceneCount == 3 && runtime.Explain("Audio").Phase == ScenePhase.Absent, "Eviction");
            await b.DisposeAsync();
            await host.DisposeAsync();
            Check(SceneManager.sceneCount == 1, "Preload teardown");
            Debug.Log("USG-TEST AutoPreload 2 hops, shared physical B, 0 -> 1 Awake, returned to Bootstrap");
        }

        private static async Task LastSceneAsync(Scene bootstrap)
        {
            // Only the isolated test player can remove its own bootstrap scene safely.
            await using var host = new UnitySceneHost(Paths.Catalog());
            var terrain = await host.Runtime.Root.AcquireAsync("Terrain", SceneMode.Hold, "last scene");
            await SceneManager.UnloadSceneAsync(bootstrap);
            Check(SceneManager.sceneCount == 1, "Removed test bootstrap");
            try
            {
                await terrain.DisposeAsync();
                throw new InvalidOperationException("Missing last-scene guard");
            }
            catch (SceneCleanupException ex)
            {
                var failure = ex.Failures.Single();
                Check(failure.Phase == ScenePhase.Unloading &&
                    failure.InnerException.Message.Contains("last loaded scene"), "Expected last-scene guard");
            }
            var state = host.Runtime.Explain("Terrain");
            Check(state.CanRetryCleanup && state.Phase == ScenePhase.Quarantined, "Quarantine");
            Check(host.TryGetScene(terrain.InstanceId, out var real) && real.isLoaded, "Keep blocked instance");
            await SceneManager.LoadSceneAsync(Paths.Bootstrap, LoadSceneMode.Additive);
            await host.Runtime.RetryCleanupAsync(terrain.InstanceId);
            Check(!real.isLoaded && SceneManager.GetActiveScene().path == Paths.Bootstrap, "Recovery");
            Debug.Log("USG-TEST Unload rejected while last scene, recovered after restoring Bootstrap");
        }

        private static void Check(bool passed, string message)
        {
            if (!passed) throw new InvalidOperationException(message);
        }
    }
}
#endif
