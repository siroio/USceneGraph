using System;
using System.Collections;
using System.Linq;
using System.Threading;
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
        private static async Task<T> Throws<T>(Task operation) where T : Exception
        {
            try { await operation; }
            catch (T ex) { return ex; }
            throw new AssertionException("Expected " + typeof(T).Name);
        }

        private static async Task Native(AsyncOperation operation)
        {
            Assert.That(operation, Is.Not.Null);
            while (!operation.isDone) await Task.Yield();
        }

        private void Absent(string key, string path)
        {
            var snapshot = Runtime.Explain(key);
            Assert.That(snapshot.Phase, Is.EqualTo(ScenePhase.Absent), key);
            Assert.That(snapshot.Owners, Is.Empty, key);
            Assert.That(snapshot.Pending, Is.Empty, key);
            Assert.That(_host.TryGetScene(snapshot.InstanceId, out _), Is.False, key);
            Assert.That(Count(path), Is.Zero, path);
        }

        [UnityTest]
        public IEnumerator CancelOneWaiterOrAllWaitersWhileNativeLoadRuns() => Await(CancelWaiters());

        private async Task CancelWaiters()
        {
            using var abandoned = new CancellationTokenSource();
            var first = App.AcquireAsync("Terrain", SceneMode.Run, "abandoned", abandoned.Token);
            var second = App.AcquireAsync("Terrain", SceneMode.Run, "survivor");
            Assert.That(Runtime.Explain("Terrain").Phase, Is.EqualTo(ScenePhase.Loading));
            abandoned.Cancel();
            await Throws<OperationCanceledException>(first);
            var survivor = await second;
            Assert.That(Runtime.Explain("Terrain").Owners.Single().LeaseId, Is.EqualTo(survivor.LeaseId));
            Assert.That(Count(Paths.Terrain), Is.EqualTo(1));
            Assert.That(survivor.InstanceId.Generation, Is.EqualTo(1));
            await survivor.DisposeAsync();
            await survivor.DisposeAsync();
            Absent("Terrain", Paths.Terrain);

            int notifications = 0;
            int loads = 0;
            int unloads = 0;
            void OnLoaded(Scene s, LoadSceneMode mode) { if (s.path == Paths.Terrain) loads++; }
            void OnUnloaded(Scene s) { if (s.path == Paths.Terrain) unloads++; }
            SceneManager.sceneLoaded += OnLoaded;
            SceneManager.sceneUnloaded += OnUnloaded;
            using var observer = App.Observe(new SceneRef<ITerrain>("Terrain", "Service"),
                _ => notifications++, () => notifications++);
            try
            {
                using var last = new CancellationTokenSource();
                var pending = App.AcquireAsync("Terrain", SceneMode.Run, "teleport", last.Token);
                Assert.That(Runtime.Explain("Terrain").Phase, Is.EqualTo(ScenePhase.Loading));
                last.Cancel();
                await Throws<OperationCanceledException>(pending);
                await Runtime.WhenIdleAsync();
                Assert.That(loads, Is.EqualTo(1));
                Assert.That(unloads, Is.EqualTo(1));
                Assert.That(notifications, Is.Zero);
                Absent("Terrain", Paths.Terrain);
            }
            finally
            {
                SceneManager.sceneLoaded -= OnLoaded;
                SceneManager.sceneUnloaded -= OnUnloaded;
            }
        }

        [UnityTest]
        public IEnumerator ReacquireDuringUnloadRejectsStaleEventsAndDoorHandles() => Await(Reacquire());

        private async Task Reacquire()
        {
            var old = await App.AcquireAsync("A", SceneMode.Run, "east");
            var oldDoor = old.Require<GameObject>("Door");
            Assert.That(oldDoor.TryGet(out var door), Is.True);
            var releasing = old.DisposeAsync().AsTask();
            Assert.That(Runtime.Explain("A").Phase, Is.EqualTo(ScenePhase.Unloading));
            var next = App.AcquireAsync("A", SceneMode.Run, "return");
            await releasing;
            var live = await next;
            Assert.That(live.InstanceId.Generation, Is.GreaterThan(old.InstanceId.Generation));
            Assert.That(_host.TryGetScene(old.InstanceId, out _), Is.False);
            Assert.That(door == null, Is.True);
            Assert.That(oldDoor.TryGet(out _), Is.False);
            Assert.That(await Runtime.ReportUnloadedAsync(old.InstanceId), Is.False);
            Assert.That(live.Require<GameObject>("Door").TryGet(out var replacement), Is.True);
            Assert.That(replacement.scene, Is.EqualTo(Loaded("A")));
            Assert.That(Count(Paths.East), Is.EqualTo(1));
            await live.DisposeAsync();
            Absent("A", Paths.East);
            Absent("Terrain", Paths.Terrain);
        }

        [UnityTest]
        public IEnumerator ExternalTerrainUnloadInvalidatesOnlyRequiredDependents() => Await(ExternalLoss());

        private async Task ExternalLoss()
        {
            var world = App.CreateChild("World");
            var quest = App.CreateChild("Quest");
            var audio = await App.AcquireAsync("Audio", SceneMode.Run, "music");
            var player = await world.AcquireAsync("A", SceneMode.Run, "player");
            var a = await quest.AcquireAsync("A", SceneMode.Run, "escort");
            var b = await App.AcquireAsync("B", SceneMode.Run, "map");
            var door = a.Require<GameObject>("Door");
            var terrain = Controller("B").Terrain;
            var terrainId = Runtime.Explain("Terrain").InstanceId;
            await world.DisposeAsync();
            Assert.That(player.IsValid, Is.False);
            Assert.That(door.TryGet(out _), Is.True);
            await Native(SceneManager.UnloadSceneAsync(Loaded("Terrain")));
            await Runtime.WhenIdleAsync();

            Assert.That(a.Loss.Path, Is.EqualTo(new SceneKey[] { "A", "Terrain" }));
            Assert.That(b.Loss.Path, Is.EqualTo(new SceneKey[] { "B", "Terrain" }));
            Assert.That(b.Loss.InstanceId, Is.EqualTo(terrainId));
            Assert.That(a.Lifetime.IsCancellationRequested && b.Lifetime.IsCancellationRequested, Is.True);
            Assert.That(door.TryGet(out _), Is.False);
            Assert.That(terrain.TryGet(out _), Is.False);
            Assert.That(Runtime.History().Count(e => e.Kind == SceneEventKind.ExternalLoss), Is.EqualTo(1));
            Assert.That(audio.Require<AudioSource>("Mixer").TryGet(out _), Is.True);
            Absent("Terrain", Paths.Terrain);
            Absent("A", Paths.East);
            Absent("B", Paths.West);
            var retry = await quest.AcquireAsync("A", SceneMode.Run, "after reload");
            Assert.That(retry.Require<GameObject>("Door").TryGet(out _), Is.True);
            Assert.That(door.TryGet(out _), Is.False);
        }

        [UnityTest]
        public IEnumerator BackgroundDemandRunsOnUnityThreadAndCannotReadComponentsOffThread() =>
            Await(BackgroundDemand());

        private async Task BackgroundDemand()
        {
            int main = Thread.CurrentThread.ManagedThreadId;
            int observed = 0;
            using var sub = App.Observe(new SceneRef<GameObject>("A", "Root"),
                _ => observed = Thread.CurrentThread.ManagedThreadId, () => { });
            var a = await Task.Run(() => App.AcquireAsync("A", SceneMode.Run, "worker"));
            Assert.That(observed, Is.EqualTo(main));
            var root = a.Require<GameObject>("Root");
            await Throws<InvalidOperationException>(Task.Run(() => root.TryGet(out _)));
            await Throws<InvalidOperationException>(Task.Run(() => _host.TryGetScene(a.InstanceId, out _)));
            await Throws<InvalidOperationException>(Task.Run(() => new UnitySceneHost(Paths.Catalog())));
            Assert.That(root.TryGet(out _), Is.True);
            await Task.Run(() => a.DisposeAsync().AsTask());
            Absent("A", Paths.East);
        }
    }
}
