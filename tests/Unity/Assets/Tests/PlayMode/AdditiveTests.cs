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
        private UnitySceneHost _host;
        private SceneRuntime Runtime => _host.Runtime;
        private SceneScope App => Runtime.Root;
        private Scene _active;
        private int _baseline;

        [Test]
        public void VerifyRunsOnTheRequestedDesktop()
        {
            if (!Environment.GetCommandLineArgs().Contains("-usgTestDesktop")) return;
            Assert.That(TestDesktop.IsolatedRun(), Is.True, "Play Mode must use the requested non-input desktop");
            Debug.Log("USG-TEST PlayMode verified non-input desktop");
        }

        [SetUp]
        public void SetUp()
        {
            _active = SceneManager.GetActiveScene();
            _baseline = SceneManager.sceneCount;
            _host = new UnitySceneHost(Paths.Catalog());
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (_host != null) yield return Await(_host.DisposeAsync().AsTask());
            yield return null;
            Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(_active));
            Assert.That(SceneManager.sceneCount, Is.EqualTo(_baseline), "Leaked an additive scene");
        }

        private static IEnumerator Await(Task task)
        {
            var deadline = Time.realtimeSinceStartupAsDouble + 20;
            while (!task.IsCompleted)
            {
                if (Time.realtimeSinceStartupAsDouble > deadline)
                    Assert.Fail("Timed out waiting for a Unity scene operation");
                yield return null;
            }
            task.GetAwaiter().GetResult();
        }

        private static int Count(string path) => Enumerable.Range(0, SceneManager.sceneCount)
            .Select(SceneManager.GetSceneAt).Count(s => s.isLoaded && s.path == path);

        private Scene Loaded(string key)
        {
            var id = Runtime.Explain(key).InstanceId;
            Assert.That(_host.TryGetScene(id, out var scene), Is.True, key);
            Assert.That(scene.isLoaded, Is.True);
            return scene;
        }

        [UnityTest]
        public IEnumerator HoldThenRunPreservesPhysicalSceneButExpiresOldHandle() => Await(HoldThenRun());

        private async Task HoldThenRun()
        {
            var hold = await App.AcquireAsync("Terrain", SceneMode.Hold, "preload");
            var scene = Loaded("Terrain");
            var entry = scene.GetRootGameObjects().Single().GetComponent<SceneEntry>();
            var probe = entry.ContentRoot.GetComponent<ContentProbe>();
            Assert.That(scene.path, Is.EqualTo(Paths.Terrain));
            Assert.That(entry.ContentRoot.activeSelf, Is.False);
            Assert.That(probe.Awakes, Is.Zero);
            Assert.That(App.TryResolve(new SceneRef<GameObject>("Terrain", "Root"), out _), Is.False);

            var run = await App.AcquireAsync("Terrain", SceneMode.Run, "arrival");
            var handle = run.Require<GameObject>("Root");
            Assert.That(handle.TryGet(out var root), Is.True);
            Assert.That(root, Is.SameAs(entry.ContentRoot));
            Assert.That(probe.Awakes, Is.EqualTo(1));
            Assert.That(probe.Enables, Is.EqualTo(1));
            await run.DisposeAsync();
            Assert.That(handle.TryGet(out _), Is.False);
            Assert.That(Loaded("Terrain"), Is.EqualTo(scene));
            Assert.That(probe.Disables, Is.EqualTo(1));
            Assert.That(entry.ContentRoot.activeSelf, Is.False);

            var again = await App.AcquireAsync("Terrain", SceneMode.Run, "return");
            Assert.That(again.InstanceId, Is.EqualTo(hold.InstanceId));
            Assert.That(again.ActivationId, Is.Not.EqualTo(run.ActivationId));
            Assert.That(probe.Awakes, Is.EqualTo(1));
            Assert.That(probe.Enables, Is.EqualTo(2));
            Assert.That(handle.TryGet(out _), Is.False);
            Assert.That(again.Require<GameObject>("Root").TryGet(out _), Is.True);
            await again.DisposeAsync();
            await hold.DisposeAsync();
            Assert.That(Count(Paths.Terrain), Is.Zero);
            Assert.That(root == null, Is.True, "Unity must have destroyed the GameObject");
            Assert.That(_host.TryGetScene(hold.InstanceId, out _), Is.False);
        }
    }
}
