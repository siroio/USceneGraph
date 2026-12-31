using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.SceneManagement;
using USceneGraph.Fixtures;
using USceneGraph.Fixtures.Generated;
using USceneGraph.Unity;
using USceneGraph.Streaming;
using Addresses = UnityEngine.AddressableAssets.Addressables;

namespace USceneGraph.PackageProbe
{
    // Compiled only into the separate Player with actual local scene bundles.
    internal static class DeliveryPlayer
    {
        private static void Expect(bool condition, string label)
        {
            if (!condition) throw new InvalidOperationException(label);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static async void Start()
        {
            if (!Environment.GetCommandLineArgs().Contains("-usgAddressables")) return;
            try
            {
                Expect(TestDesktop.IsolatedRun() && Application.isBatchMode, "isolated desktop");
                Debug.Log("USG-TEST Addressables Player verified non-input desktop");
                var run = Verify();
                Expect(await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(150))) == run, "delivery timeout");
                await run;
                Debug.Log("USG-TEST PASS Addressables " + Application.unityVersion);
                Application.Quit(0);
            }
            catch (Exception error)
            {
                Debug.LogException(error);
                Application.Quit(1);
            }
        }

        private static int BundleCount() => AssetBundle.GetAllLoadedAssetBundles().Count();

        private static WorldPoint Center(int step)
        {
            int row = step / 8, offset = step % 8;
            return new WorldPoint((row % 2 == 0 ? offset : 7 - offset) * 100 + 50, row * 100 + 50);
        }

        private static void CheckMovement(WorldStream world, WorldPoint[] points)
        {
            const int samples = 1000;
            for (int i = 0; i < samples; i++)
            {
                points[0] = new WorldPoint(50 + .001 * i, 50);
                Expect(world.UpdateAsync(points, i * .0001).IsCompletedSuccessfully &&
                    world.IsAreaReady(points[0]), "unexpected load inside cell");
            }
            Debug.Log($"USG-TEST Player movement+readiness steps={samples}");
        }

        /// <summary>初期化が完了した区画で、位置に対応する固有の地形と描画オブジェクトを検査する。</summary>
        private static int CheckContent(UnitySceneHost host, WorldPoint point)
        {
            int index = (int)(point.Z / 100) * 8 + (int)(point.X / 100);
            var state = host.Runtime.Explain("Cell" + index);
            Expect(host.TryGetScene(state.InstanceId, out var scene), "missing cell " + index);
            var entry = scene.GetRootGameObjects().Single().GetComponent<SceneEntry>();
            var patch = entry.ContentRoot.transform.Find("Ground");
            Expect(patch && patch.gameObject.activeInHierarchy && patch.childCount == 128, "missing props " + index);
            var mesh = patch.GetComponent<MeshFilter>().sharedMesh;
            var texture = patch.GetComponent<MeshRenderer>().sharedMaterial.mainTexture;
            Expect(mesh && texture, "missing mesh or texture in cell " + index);
            Expect(mesh.name == "ProbeSurface" + index && mesh.vertexCount == 97 * 97,
                $"wrong mesh in cell {index}: {mesh.name} / {mesh.vertexCount}");
            Expect(texture.name == "ProbeGround" + index && texture.width == 512 && texture.height == 512,
                $"wrong texture in cell {index}: {texture.name} / {texture.width} x {texture.height}");
            return index;
        }

        /// <summary>各移動が確定した時点のメモリと、区画とバンドルを手放した後のメモリを分けて測る。</summary>
        private sealed class MemorySamples
        {
            private readonly long _managedStart = GC.GetTotalMemory(false);
            private readonly long _unityStart = Profiler.GetTotalAllocatedMemoryLong();
            private long _managedHigh;
            private long _unityHigh;

            internal void Record()
            {
                _managedHigh = Math.Max(_managedHigh, GC.GetTotalMemory(false));
                _unityHigh = Math.Max(_unityHigh, Profiler.GetTotalAllocatedMemoryLong());
            }

            internal void Report()
            {
                Debug.Log($"USG-TEST settledMemory samples=64 managedStart={_managedStart} managedHigh={_managedHigh} " +
                    $"managedEnd={GC.GetTotalMemory(false)} unityStart={_unityStart} unityHigh={_unityHigh} " +
                    $"unityEnd={Profiler.GetTotalAllocatedMemoryLong()}");
            }
        }

        private static async Task WalkMap(UnitySceneHost host, int start, int bundles, MemorySamples memory)
        {
            var cells = Enumerable.Range(0, 64).Select(i =>
                new WorldArea("Cell" + i, i % 8 * 100, i / 8 * 100, i % 8 * 100 + 100, i / 8 * 100 + 100));
            await using var world = host.StartWorld(new WorldIndex(cells), new WorldOptions
            {
                EnterRadius = 14, ExitRadius = 24, ExitGraceSeconds = .25, PreloadRadius = 110,
                MaxResidentMiB = 64, ConcurrentRequests = 4
            });
            var runtime = host.Runtime;
            var pin = await world.PinAsync(runtime.Root, "Cell0", SceneMode.Hold, "Quest");
            var terrain = runtime.Explain("Terrain").InstanceId;
            var points = new WorldPoint[2];
            var millis = new double[64];
            var visited = new bool[millis.Length];
            int scenes = 0, peakBundles = 0, inspected = 0;
            for (int i = 0; i < millis.Length; i++)
            {
                points[0] = Center(i);
                points[1] = i % 8 == 0 ? points[0] : Center(i - 1);
                double begin = Time.realtimeSinceStartupAsDouble;
                await world.UpdateAsync(points, i * .5);
                millis[i] = (Time.realtimeSinceStartupAsDouble - begin) * 1000;
                if (i == 0) CheckMovement(world, points);
                var view = world.Inspect();
                Expect(!view.Busy && view.LastError == null &&
                       view.Areas.All(a => a.State == AreaState.Held || a.State == AreaState.Active ||
                           a.State == AreaState.Grace), "cell failed " + i + " " + view.LastError);
                Expect(world.IsAreaReady(points[0]) && world.IsAreaReady(points[1]), "unavailable floor " + i);
                visited[CheckContent(host, points[0])] = true;
                memory.Record();
                if (i % 8 == 0) Expect(view.Areas.Single(a => a.Visible).Observers == 2, "observer sharing");
                int unique = view.Areas.Count + (view.Areas.Any(a => a.Key == pin.InstanceId.Key) ? 0 : 1);
                Expect(runtime.Explain("Terrain").InstanceId == terrain && pin.IsValid, "lost pin or terrain");
                Expect(SceneManager.sceneCount == start + unique + 1, "unexpected resident count " + i);
                scenes = Math.Max(scenes, SceneManager.sceneCount - start);
                peakBundles = Math.Max(peakBundles, BundleCount() - bundles);
                inspected = Math.Max(inspected, view.Inspected);
            }
            Expect(scenes <= 18 && inspected <= 40, "unbounded residency or candidate set");
            Expect(visited.All(cell => cell), "not all cells were visited");
            Debug.Log("USG-TEST content=64 meshes=64 textures=64 props=8192");
            var first = world.TransferAsync(0, Center(23), 1, _ => throw new InvalidOperationException("stale move"));
            var second = world.TransferAsync(0, Center(0), 1, p => world.IsAreaReady(points[0]) && world.IsAreaReady(p));
            Expect((await first).Status == TransferStatus.Superseded && (await second).Arrived, "transfer supersession");
            await world.WhenIdleAsync();
            Expect(world.IsAreaReady(Center(0)) && runtime.Explain(pin.InstanceId.Key).InstanceId == pin.InstanceId, "return to pin");
            await world.UpdateAsync(Array.Empty<WorldPoint>(), 35);
            Expect(pin.IsValid && SceneManager.sceneCount == start + 2, "quest owns the only remaining cell");
            await pin.DisposeAsync();
            Array.Sort(millis);
            Debug.Log($"USG-TEST streamed=64 observers=2 maxChecked={inspected} maxSettledScenes={scenes} " +
                $"maxSettledBundles={peakBundles} p95ms={millis[60]:F2} transfers=superseded,arrived");
        }

        private static async Task Verify()
        {
            var catalog = SceneBindings.CreateCatalog();
            var east = SceneBindings.Scene_PackEast;
            var west = SceneBindings.Scene_PackWest;
            Expect(SceneUtility.GetBuildIndexByScenePath(catalog[east].AssetId) < 0 &&
                   SceneUtility.GetBuildIndexByScenePath(catalog[west].AssetId) < 0, "unexpected build entry");
            await Addresses.InitializeAsync().Task;
            int start = SceneManager.sceneCount;
            int bundles = BundleCount();
            await using (var invalid = new UnitySceneHost(new SceneCatalog(new[]
            {
                SceneDefinition.ForLocation("Wrong", catalog[west].AssetId, catalog[east].LocationKey)
            })))
            {
                try
                {
                    var unexpected = await invalid.Runtime.Root.AcquireAsync("Wrong", SceneMode.Run, "stale manifest");
                    await unexpected.DisposeAsync();
                    throw new InvalidOperationException("mismatched address succeeded");
                }
                catch (SceneOperationException error) when (error.InnerException.Message.Contains("different asset")) { }
                await invalid.Runtime.WhenIdleAsync();
                Expect(SceneManager.sceneCount == start, "mismatched asset rollback");
            }
            Debug.Log("USG-TEST wrong GUID rolled back");
            await using var host = new UnitySceneHost(catalog);
            var runtime = host.Runtime;
            var app = runtime.Root;
            var quest = app.CreateChild("Quest");
            var pin = await quest.AcquireAsync(east, SceneMode.Hold, "return");
            Expect(host.TryGetScene(pin.InstanceId, out var one) && one.path == catalog[east].AssetId, "east identity");
            var entry = one.GetRootGameObjects().Single().GetComponent<SceneEntry>();
            var content = entry.ContentRoot.GetComponent<ContentProbe>();
            Expect(!entry.ContentRoot.activeSelf && content.Awakes == 0 && BundleCount() > bundles, "cold Hold");
            var left = app.AcquireAsync(east, SceneMode.Run, "world");
            var again = app.AcquireAsync(east, SceneMode.Run, "debug");
            var right = app.AcquireAsync(west, SceneMode.Run, "neighbor");
            await Task.WhenAll(left, again, right);
            Expect(left.Result.InstanceId == pin.InstanceId && again.Result.InstanceId == pin.InstanceId &&
                   content.Awakes == 1 && runtime.Explain(east).Owners.Count == 3, "shared instance");
            Expect(host.TryGetScene(right.Result.InstanceId, out var other) &&
                   other.path == catalog[west].AssetId && one != other && one.name == other.name, "same file name");
            var door = left.Result.Require<GameObject>("Door");
            var shared = again.Result.Require<GameObject>("Door");
            Expect(door.TryGet(out var first) && shared.TryGet(out var second) && first == second, "shared object");
            Expect(runtime.Explain("Terrain").Owners.Count == 2 && SceneManager.sceneCount == start + 3, "shared dependency");
            Debug.Log($"USG-TEST Mixed Scene List + Addressables bundles={BundleCount() - bundles} owners=3/2 Awake=0->1");
            await left.Result.DisposeAsync();
            Expect(!door.TryGet(out _) && shared.TryGet(out _), "owner invalidation");
            await again.Result.DisposeAsync();
            Expect(!shared.TryGet(out _) && !entry.ContentRoot.activeSelf && one.isLoaded, "back to Hold");
            await quest.DisposeAsync();
            Expect(!one.isLoaded && other.isLoaded && runtime.Explain("Terrain").Phase == ScenePhase.Active, "selective release");
            var previous = right.Result.InstanceId;
            var unload = SceneManager.UnloadSceneAsync(other);
            while (!unload.isDone) await Task.Yield();
            await runtime.WhenIdleAsync();
            Expect(!right.Result.IsValid, "external unload");
            await right.Result.DisposeAsync();
            var retry = await app.AcquireAsync(west, SceneMode.Run, "recovery");
            Expect(retry.InstanceId != previous, "fresh generation");
            await retry.DisposeAsync();
            Debug.Log("USG-TEST External bundle unload invalidated references and recovered");

            for (int i = 0; i < 4; i++)
            {
                using var cancel = new CancellationTokenSource();
                var loading = app.AcquireAsync(east, SceneMode.Run, "cancel", cancel.Token);
                var keeper = app.AcquireAsync(east, SceneMode.Hold, "keeper");
                cancel.Cancel();
                try { await loading; throw new InvalidOperationException("expected cancelled request"); }
                catch (OperationCanceledException) { }
                await (await keeper).DisposeAsync();
                await runtime.WhenIdleAsync();
                Expect(SceneManager.sceneCount == start, "cancel cleanup");
            }

            var memory = new MemorySamples();
            await WalkMap(host, start, bundles, memory);
            await runtime.WhenIdleAsync();
            for (int i = 0; i < 240 && BundleCount() != bundles; i++) await Task.Yield();
            Expect(SceneManager.sceneCount == start, "scene balance");
            Expect(BundleCount() == bundles, "scene bundle balance " + BundleCount() + " vs " + bundles);
            memory.Report();
            int meshes = Resources.FindObjectsOfTypeAll<Mesh>().Count(m => m.name.StartsWith("ProbeSurface", StringComparison.Ordinal));
            int textures = Resources.FindObjectsOfTypeAll<Texture2D>().Count(t => t.name.StartsWith("ProbeGround", StringComparison.Ordinal));
            Debug.Log($"USG-TEST retainedMeshes={meshes} retainedTextures={textures}");
            Expect(meshes == 0 && textures == 0, "streamed content still loaded after bundle release");
            Debug.Log("USG-TEST Addressables cancelled=4 extraScenes=0 extraBundles=0");
        }
    }
}
