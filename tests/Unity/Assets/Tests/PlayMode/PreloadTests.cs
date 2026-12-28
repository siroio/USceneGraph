using System.Collections;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using USceneGraph.Fixtures;
using USceneGraph.Unity;

namespace USceneGraph.Tests
{
    public sealed partial class AdditiveTests
    {
        [UnityTest]
        public IEnumerator AutomaticHoldIsInactiveUntilEntryAndRespectsAnIndependentQuest() => Await(AutoPreload());

        private async Task AutoPreload()
        {
            await _host.DisposeAsync();
            var asset = ScriptableObject.CreateInstance<SceneCatalogAsset>();
            asset.scenes = new[]
            {
                new SceneCatalogAsset.Entry("A", Paths.East, "Terrain") { preloadTargets = new[] { "B" } },
                new SceneCatalogAsset.Entry("B", Paths.West, "Terrain") { estimatedMiB = 8 },
                new SceneCatalogAsset.Entry("Terrain", Paths.Terrain) { estimatedMiB = 50 }
            };
            asset.preloadDepth = 1;
            asset.maxPreloads = 1;
            asset.preloadBudgetMiB = 8;
            _host = new UnitySceneHost(asset.Build());
            Object.Destroy(asset);
            int loads = 0;
            void OnLoaded(Scene scene, LoadSceneMode mode)
            {
                if (scene.path == Paths.West && mode == LoadSceneMode.Additive) loads++;
            }
            SceneManager.sceneLoaded += OnLoaded;
            try
            {
                var east = await App.AcquireAsync("A", SceneMode.Run, "world");
                await Runtime.WhenIdleAsync();
                Assert.That(SceneManager.sceneCount, Is.EqualTo(_baseline + 3));
                var west = Loaded("B");
                var root = west.GetRootGameObjects().Single().GetComponent<SceneEntry>().ContentRoot;
                var probe = root.GetComponent<ContentProbe>();
                Assert.That(probe.Awakes, Is.Zero);
                Assert.That(Runtime.Explain("B").Preload.State, Is.EqualTo(ScenePreloadState.Held));
                Assert.That(Runtime.Explain("B").Owners.Single().OwnerPath, Is.EqualTo("App/AutoPreload"));
                var pin = await App.CreateChild("Quest").AcquireAsync("B", SceneMode.Hold, "return");
                var active = await App.AcquireAsync("B", SceneMode.Run, "arrived");
                await east.DisposeAsync();
                Assert.That(Runtime.Explain("B").Preload.State, Is.EqualTo(ScenePreloadState.Consumed));
                Assert.That(Loaded("B").handle, Is.EqualTo(west.handle));
                Assert.That(probe.Awakes, Is.EqualTo(1));
                Assert.That(Count(Paths.Terrain), Is.EqualTo(1));
                Assert.That(loads, Is.EqualTo(1));
                await active.DisposeAsync();
                Assert.That(Runtime.Explain("B").Owners.Single().Reason, Is.EqualTo("return"));
                Assert.That(root.activeSelf, Is.False);
                await pin.DisposeAsync();
                await Runtime.WhenIdleAsync();
                Assert.That(SceneManager.sceneCount, Is.EqualTo(_baseline));
                Debug.Log($"USG-TEST preload west={west.handle} loads={loads} remaining={_baseline}");
            }
            finally { SceneManager.sceneLoaded -= OnLoaded; }
        }
    }
}
