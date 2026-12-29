using System;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using USceneGraph.Fixtures;
using USceneGraph.Fixtures.Generated;
using USceneGraph.Unity;

namespace USceneGraph.PackageProbe
{
    // The test assembly depends only on the user-facing host, not on Addressables.
    public sealed class PlayMode
    {
        [Test]
        public async Task PlayModeResolvesBothScenesByGuidAndRetainsTheirSharedTerrain()
        {
            Assert.That(Application.isBatchMode && TestDesktop.IsolatedRun(), Is.True);
            Debug.Log("USG-TEST Addressables PlayMode verified non-input desktop");
            var catalog = SceneBindings.CreateCatalog();
            int start = SceneManager.sceneCount;
            var original = SceneManager.GetActiveScene();
            await using (var host = new UnitySceneHost(catalog))
            {
                var app = host.Runtime.Root;
                var east = await app.AcquireAsync(SceneBindings.Scene_PackEast, SceneMode.Hold, "preload");
                Assert.That(host.TryGetScene(east.InstanceId, out var scene));
                var entry = scene.GetRootGameObjects().Single().GetComponent<SceneEntry>();
                var content = entry.ContentRoot.GetComponent<ContentProbe>();
                Assert.That(content.Awakes, Is.Zero);
                var visible = await app.AcquireAsync(SceneBindings.Scene_PackEast, SceneMode.Run, "world");
                Assert.That(visible.InstanceId, Is.EqualTo(east.InstanceId));
                Assert.That(content.Awakes, Is.EqualTo(1));
                var west = await app.AcquireAsync(SceneBindings.Scene_PackWest, SceneMode.Run, "neighbor");
                Assert.That(host.TryGetScene(west.InstanceId, out var other));
                Assert.That(other.name, Is.EqualTo(scene.name));
                Assert.That(other.path, Is.Not.EqualTo(scene.path));
                Assert.That(host.Runtime.Explain("Terrain").Owners.Count, Is.EqualTo(2));
                Assert.That(SceneManager.sceneCount, Is.EqualTo(start + 3));
                await visible.DisposeAsync();
                Assert.That(entry.ContentRoot.activeSelf, Is.False);
                await east.DisposeAsync();
                Assert.That(scene.isLoaded, Is.False);
                Assert.That(other.isLoaded && west.IsValid);
                Assert.That(host.Runtime.Explain("Terrain").Owners.Count, Is.EqualTo(1));
                await west.DisposeAsync();
            }
            Assert.That(SceneManager.sceneCount, Is.EqualTo(start));
            Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(original));
            Debug.Log("USG-TEST Addressables PlayMode cold Hold, same name, shared Terrain, restored initial scenes");
        }
    }
}
