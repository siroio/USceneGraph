using System;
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
        public IEnumerator MalformedScenesAreReclaimedBeforeAnyHoldIsGranted() => Await(InvalidScenes());

        private async Task InvalidScenes()
        {
            foreach (var (key, path) in new[] { ("NoEntry", Paths.Missing), ("TwoEntries", Paths.Duplicate) })
            {
                var error = await Throws<SceneOperationException>(App.AcquireAsync(key, SceneMode.Hold, "inspect"));
                Assert.That(error.Phase, Is.EqualTo(ScenePhase.Loading));
                StringAssert.Contains("SceneEntry", error.InnerException.Message);
                await Runtime.WhenIdleAsync();
                Absent(key, path);
            }

            foreach (var path in new[] { "Area", "Terrain", "Assets/Scenes/terrain.unity", "Assets/Unknown.unity" })
            {
                await using var other = new UnitySceneHost(new SceneCatalog(new[]
                {
                    SceneDefinition.ForAsset("bad", path)
                }));
                var error = await Throws<SceneOperationException>(
                    other.Runtime.Root.AcquireAsync("bad", SceneMode.Run, "mistyped"));
                Assert.That(error.InnerException, Is.TypeOf<ArgumentException>());
                Assert.That(SceneManager.sceneCount, Is.EqualTo(_baseline));
            }
        }

        [UnityTest]
        public IEnumerator PreexistingAndInFlightExternalLoadsAreNeverAdopted() => Await(ForeignFirst());

        private async Task ForeignFirst()
        {
#pragma warning disable USG005 // Deliberately simulate a load by an unmanaged system.
            var external = SceneManager.LoadSceneAsync(Paths.Terrain, LoadSceneMode.Additive);
#pragma warning restore USG005
            try
            {
                var pending = SceneManager.GetSceneByPath(Paths.Terrain);
                Debug.Log($"USG-TEST foreign load pending valid={pending.IsValid()} loaded={pending.isLoaded}");
                var collision = App.AcquireAsync("Terrain", SceneMode.Run, "overlap");
                await Native(external);
                await Throws<SceneOperationException>(collision);
                var original = SceneManager.GetSceneByPath(Paths.Terrain);
                Assert.That(original.isLoaded, Is.True);
                await Throws<SceneOperationException>(App.AcquireAsync("Terrain", SceneMode.Hold, "foreign"));
                await _host.DisposeAsync();
                Assert.That(Count(Paths.Terrain), Is.EqualTo(1));
                Assert.That(original.isLoaded, Is.True);
                Assert.That(original.GetRootGameObjects().Single().GetComponent<FixtureController>().Steps, Is.Empty);
            }
            finally
            {
                await Native(external);
                await _host.DisposeAsync();
                var remaining = SceneManager.GetSceneByPath(Paths.Terrain);
                if (remaining.isLoaded) await Native(SceneManager.UnloadSceneAsync(remaining));
            }
        }

        [UnityTest]
        public IEnumerator OnlyTheExactOwnedSceneIsUnloadedWhenAnExternalCopyExists() => Await(ManagedFirst());

        private async Task ManagedFirst()
        {
            var managed = await App.AcquireAsync("Terrain", SceneMode.Run, "owned copy");
            var own = Loaded("Terrain");
#pragma warning disable USG005 // This duplicate native instance must never be mistaken for our own.
            await Native(SceneManager.LoadSceneAsync(Paths.Terrain, LoadSceneMode.Additive));
#pragma warning restore USG005
            var foreign = Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt)
                .Single(s => s.path == Paths.Terrain && s != own);
            try
            {
                Assert.That(Count(Paths.Terrain), Is.EqualTo(2));
                await managed.DisposeAsync();
                Assert.That(own.isLoaded, Is.False);
                Assert.That(foreign.isLoaded, Is.True);
                Assert.That(Count(Paths.Terrain), Is.EqualTo(1));
                Assert.That(Runtime.History().Any(e => e.Kind == SceneEventKind.ExternalLoss), Is.False);
            }
            finally
            {
                if (foreign.isLoaded) await Native(SceneManager.UnloadSceneAsync(foreign));
            }
        }

        [UnityTest]
        public IEnumerator PrematureAwakeCannotPassValidationByHidingContentAgain() => Await(PrematureStart());

        private async Task PrematureStart()
        {
            void Toggle(Scene scene, LoadSceneMode mode)
            {
                if (scene.path != Paths.Terrain) return;
                var root = scene.GetRootGameObjects().Single().GetComponent<SceneEntry>().ContentRoot;
                root.SetActive(true);
                root.SetActive(false);
            }

            SceneManager.sceneLoaded += Toggle;
            try
            {
                var error = await Throws<SceneOperationException>(App.AcquireAsync("Terrain", SceneMode.Hold, "cold"));
                StringAssert.Contains("Awake", error.InnerException.Message);
                await Runtime.WhenIdleAsync();
                Absent("Terrain", Paths.Terrain);
            }
            finally { SceneManager.sceneLoaded -= Toggle; }
        }

        [UnityTest]
        public IEnumerator ConcurrentHostsCannotTakeOwnershipOfOnePath() => Await(CompetingHosts());

        private async Task CompetingHosts()
        {
            await using var other = new UnitySceneHost(Paths.Catalog());
            var first = App.AcquireAsync("Terrain", SceneMode.Run, "first");
            var second = other.Runtime.Root.AcquireAsync("Terrain", SceneMode.Run, "duplicate owner");
            await Throws<SceneOperationException>(second);
            var live = await first;
            Assert.That(other.TryGetScene(live.InstanceId, out _), Is.False);
            Assert.That(live.Require<GameObject>("Root").TryGet(out _), Is.True);
            await live.DisposeAsync();
            var next = await other.Runtime.Root.AcquireAsync("Terrain", SceneMode.Run, "after release");
            Assert.That(_host.TryGetScene(next.InstanceId, out _), Is.False);
            Assert.That(next.Require<GameObject>("Root").TryGet(out _), Is.True);
        }
    }
}
