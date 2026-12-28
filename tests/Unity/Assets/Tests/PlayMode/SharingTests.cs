using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using USceneGraph.Fixtures;

namespace USceneGraph.Tests
{
    public sealed partial class AdditiveTests
    {
        private FixtureController Controller(string key) =>
            Loaded(key).GetRootGameObjects().Single().GetComponent<FixtureController>();

        [UnityTest]
        public IEnumerator WorldQuestMapAndAudioShareOnePhysicalTerrain() => Await(SharedWorld());

        private async Task SharedWorld()
        {
            var world = App.CreateChild("World");
            var quest = App.CreateChild("Quest");
            var map = App.CreateChild("Map");
            var debug = App.CreateChild("Debug");
            var loads = new List<string>();
            var unloads = new List<string>();
            void OnLoaded(Scene scene, LoadSceneMode mode)
            {
                if (mode == LoadSceneMode.Additive) loads.Add(scene.path);
            }
            void OnUnloaded(Scene scene) => unloads.Add(scene.path);
            SceneManager.sceneLoaded += OnLoaded;
            SceneManager.sceneUnloaded += OnUnloaded;
            try
            {
                var audio = await App.AcquireAsync("Audio", SceneMode.Run, "session");
                var mixer = audio.Require<AudioSource>("Mixer");
                var east = world.AcquireAsync("A", SceneMode.Run, "player");
                var pin = quest.AcquireAsync("A", SceneMode.Hold, "quest");
                var west = map.AcquireAsync("B", SceneMode.Run, "overview");
                var inspect = debug.AcquireAsync("A", SceneMode.Run, "inspect");
                await Task.WhenAll(east, pin, west, inspect);
                var a = await east;
                var a2 = await inspect;
                var b = await west;
                Assert.That(loads, Is.EquivalentTo(new[] { Paths.Terrain, Paths.Audio, Paths.East, Paths.West }));
                Assert.That(SceneManager.sceneCount, Is.EqualTo(_baseline + 4));
                Assert.That(Loaded("A").name, Is.EqualTo(Loaded("B").name));
                Assert.That(Loaded("A").handle, Is.Not.EqualTo(Loaded("B").handle));
                Assert.That(Loaded("A").path, Is.EqualTo(Paths.East));
                Assert.That(Loaded("B").path, Is.EqualTo(Paths.West));
                Assert.That(a.InstanceId, Is.EqualTo(a2.InstanceId));
                Assert.That(a.LeaseId, Is.Not.EqualTo(a2.LeaseId));
                Assert.That(a.InstanceId, Is.EqualTo((await pin).InstanceId));
                Assert.That(Runtime.Explain("A").Owners.Count, Is.EqualTo(3));
                Assert.That(Runtime.Explain("Terrain").Owners.Select(o => o.Parent),
                    Is.EquivalentTo(new[] { a.InstanceId, b.InstanceId }));
                var controller = Controller("A");
                var service = controller.Terrain;
                Assert.That(service.TryGet(out var eastService), Is.True);
                Assert.That(Controller("B").Terrain.TryGet(out var westService), Is.True);
                Assert.That(eastService, Is.SameAs(westService));
                Assert.That(eastService.Enables, Is.EqualTo(1));
                var first = a.Require<GameObject>("Door");
                var second = a2.Require<GameObject>("Door");
                Assert.That(first.TryGet(out var door), Is.True);
                Assert.That(second.TryGet(out var other), Is.True);
                Assert.That(door, Is.SameAs(other));
                Debug.Log($"USG-TEST shared A={Loaded("A").handle} B={Loaded("B").handle} " +
                    $"Terrain={Loaded("Terrain").handle} Audio={Loaded("Audio").handle} owners=3/2");

                await world.DisposeAsync();
                Assert.That(first.TryGet(out _), Is.False);
                Assert.That(second.TryGet(out _), Is.True);
                Assert.That(unloads, Is.Empty);
                await debug.DisposeAsync();
                Assert.That(Runtime.Explain("A").Phase, Is.EqualTo(ScenePhase.Held));
                Assert.That((await pin).IsValid, Is.True);
                Assert.That(service.TryGet(out _), Is.False);
                Assert.That(controller.ReadTerrainAtStop, Is.True);
                Assert.That(Controller("B").Terrain.TryGet(out _), Is.True);
                Assert.That(door != null && !door.activeInHierarchy, Is.True);
                await map.DisposeAsync();
                Assert.That(unloads, Is.EqualTo(new[] { Paths.West }));
                Assert.That(Runtime.Explain("Terrain").Phase, Is.EqualTo(ScenePhase.Held));
                Assert.That(Count(Paths.Terrain), Is.EqualTo(1));
                Assert.That(Count(Paths.East), Is.EqualTo(1));
                await quest.DisposeAsync();
                Assert.That(door == null, Is.True);
                Assert.That(unloads, Is.EqualTo(new[] { Paths.West, Paths.East, Paths.Terrain }));
                Assert.That(mixer.TryGet(out var source) && source.isActiveAndEnabled, Is.True);
                await _host.DisposeAsync();
                Assert.That(mixer.TryGet(out _), Is.False);
                Assert.That(unloads.Last(), Is.EqualTo(Paths.Audio));
                Assert.That(SceneManager.sceneCount, Is.EqualTo(_baseline));
                Debug.Log($"USG-TEST released {string.Join(" -> ", unloads)} remaining={_baseline}");
            }
            finally
            {
                SceneManager.sceneLoaded -= OnLoaded;
                SceneManager.sceneUnloaded -= OnUnloaded;
            }
        }
    }
}
