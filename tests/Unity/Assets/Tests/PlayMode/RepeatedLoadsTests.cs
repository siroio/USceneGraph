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
        public IEnumerator ConcurrentAdditiveLoadsAndRepeatedBoundaryCrossingsStayBalanced() => Await(Crossings());

        private async Task Crossings()
        {
            const int cycles = 100;
            await _host.DisposeAsync();
            _host = new UnitySceneHost(Paths.Catalog(), new SceneRuntimeOptions { MaxConcurrentLoads = 3 });
            int loads = 0;
            int unloads = 0;
            int up = 0;
            int down = 0;
            void LoadedScene(Scene scene, LoadSceneMode mode) { if (mode == LoadSceneMode.Additive) loads++; }
            void UnloadedScene(Scene scene) => unloads++;
            SceneManager.sceneLoaded += LoadedScene;
            SceneManager.sceneUnloaded += UnloadedScene;
            try
            {
                var audio = App.AcquireAsync("Audio", SceneMode.Run, "session");
                var previous = default(SceneHandle<GameObject>);
                for (int i = 0; i < cycles; ++i)
                {
                    var visit = App.CreateChild("Visit" + i);
                    var quest = App.CreateChild("Quest" + i);
                    visit.Observe(new SceneRef<GameObject>("A", "Door"), _ => up++, () => down++);
                    var pin = quest.AcquireAsync("A", SceneMode.Hold, "quest pin");
                    var left = visit.AcquireAsync("A", SceneMode.Run, "east");
                    var right = visit.AcquireAsync("B", SceneMode.Run, "west");
                    await Task.WhenAll(audio, left, right, pin);
                    Assert.That(Loaded("A").path, Is.EqualTo(Paths.East));
                    Assert.That(Loaded("B").path, Is.EqualTo(Paths.West));
                    Assert.That(Count(Paths.Terrain), Is.EqualTo(1));
                    Assert.That(SceneManager.sceneCount, Is.EqualTo(_baseline + 4));
                    Assert.That(previous.TryGet(out _), Is.False);
                    var held = (await pin).InstanceId;
                    var terrain = Runtime.Explain("Terrain").InstanceId;
                    for (int crossing = 0; crossing < 3; ++crossing)
                    {
                        var east = await left;
                        previous = east.Require<GameObject>("Door");
                        Assert.That(previous.TryGet(out _), Is.True);
                        await east.DisposeAsync();
                        Assert.That(Runtime.Explain("A").Phase, Is.EqualTo(ScenePhase.Held));
                        Assert.That(Runtime.Explain("Terrain").Phase, Is.EqualTo(ScenePhase.Active));
                        Assert.That(previous.TryGet(out _), Is.False);
                        left = visit.AcquireAsync("A", SceneMode.Run, "return");
                        Assert.That((await left).InstanceId, Is.EqualTo(held));
                        Assert.That(previous.TryGet(out _), Is.False);
                        Assert.That(Runtime.Explain("Terrain").InstanceId, Is.EqualTo(terrain));
                    }
                    await (await left).DisposeAsync();
                    await visit.DisposeAsync();
                    Assert.That(Runtime.Explain("A").ObserverCount, Is.Zero);
                    Assert.That(Runtime.Explain("Terrain").Phase, Is.EqualTo(ScenePhase.Held));
                    await quest.DisposeAsync();
                    Absent("A", Paths.East);
                    Absent("B", Paths.West);
                    Absent("Terrain", Paths.Terrain);
                    Assert.That((await audio).IsValid, Is.True);
                    Assert.That(SceneManager.sceneCount, Is.EqualTo(_baseline + 1));
                    Assert.That(Runtime.History().Any(e => e.Kind == SceneEventKind.CallbackFailed), Is.False);
                }
                await _host.DisposeAsync();
                Assert.That(up, Is.EqualTo(4 * cycles));
                Assert.That(down, Is.EqualTo(up));
                Assert.That(loads, Is.EqualTo(3 * cycles + 1));
                Assert.That(unloads, Is.EqualTo(loads));
                Debug.Log($"USG-TEST cycles={cycles} loaded={loads} unloaded={unloads} published={up} lost={down}");
            }
            finally
            {
                SceneManager.sceneLoaded -= LoadedScene;
                SceneManager.sceneUnloaded -= UnloadedScene;
            }
        }
    }
}
