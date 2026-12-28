using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using USceneGraph.Fixtures;
using USceneGraph.Unity;

namespace USceneGraph.Tests
{
    public sealed class AuthoringTests
    {
        [Test]
        public void OnlyPlayModeCreatesHosts()
        {
            Assert.Throws<InvalidOperationException>(() => new UnitySceneHost(Paths.Catalog()));
        }

        [Test]
        public void SavedContentIsVisibleInMultiSceneEditing()
        {
            var original = SceneManager.GetActiveScene();
            var paths = new[] { Paths.Terrain, Paths.East, Paths.West, Paths.Audio };
            var opened = paths.Where(p => !SceneManager.GetSceneByPath(p).isLoaded).ToArray();
            try
            {
                foreach (var path in opened) EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
                foreach (var path in paths)
                {
                    var scene = SceneManager.GetSceneByPath(path);
                    Assert.That(scene.isLoaded, Is.True);
                    Assert.That(scene.isDirty, Is.False);
                    Assert.That(Entry(scene).ContentRoot.activeInHierarchy, Is.True);
                    Assert.That(SceneUtility.GetScenePathByBuildIndex(SceneUtility.GetBuildIndexByScenePath(path)),
                        Is.EqualTo(path));
                }
                Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(original));
            }
            finally
            {
                foreach (var path in opened)
                {
                    var scene = SceneManager.GetSceneByPath(path);
                    if (scene.isLoaded) EditorSceneManager.CloseScene(scene, true);
                }
            }
        }

        private static SceneEntry Entry(Scene scene) =>
            scene.GetRootGameObjects().Single().GetComponent<SceneEntry>();

        [UnityTest]
        public IEnumerator TwoPlaysWithoutDomainReloadDoNotShareOwnershipOrModifySavedScenes()
        {
            var wasEnabled = EditorSettings.enterPlayModeOptionsEnabled;
            var options = EditorSettings.enterPlayModeOptions;
            var authored = File.ReadAllBytes(Paths.East);
            var original = SceneManager.GetActiveScene().path;
            Assert.That(SceneManager.GetSceneByPath(Paths.East).isLoaded, Is.False, "Use the bootstrap scene");
            Assert.That(SceneManager.GetSceneByPath(Paths.Terrain).isLoaded, Is.False, "Use the bootstrap scene");
            bool openAudio = !SceneManager.GetSceneByPath(Paths.Audio).isLoaded;
            try
            {
                if (openAudio) EditorSceneManager.OpenScene(Paths.Audio, OpenSceneMode.Additive);
                EditorSettings.enterPlayModeOptionsEnabled = true;
                EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload;
                UnitySceneHost firstHost = null;
                SceneLease first = null;

                for (int play = 0; play < 2; play++)
                {
                    yield return new EnterPlayMode(false);
                    var initial = Entry(SceneManager.GetSceneByPath(Paths.Audio));
                    Assert.That(initial.ContentRoot.activeSelf, Is.False);
                    Assert.That(initial.ContentRoot.GetComponent<ContentProbe>().Awakes, Is.Zero);
                    var host = new UnitySceneHost(Paths.Catalog());
                    var hold = host.Runtime.Root.AcquireAsync("A", SceneMode.Hold, "preload");
                    yield return Wait(hold);
                    Assert.That(host.TryGetScene(hold.Result.InstanceId, out var east), Is.True);
                    var probe = Entry(east).ContentRoot.GetComponent<ContentProbe>();
                    Assert.That(probe.Awakes, Is.Zero);
                    var run = host.Runtime.Root.AcquireAsync("A", SceneMode.Run, "enter");
                    yield return Wait(run);
                    Assert.That(probe.Awakes, Is.EqualTo(1));
                    if (play == 0)
                    {
                        // Stop from the Editor with live owners. Do not rely on normal game teardown.
                        firstHost = host;
                        first = run.Result;
                    }
                    else
                    {
                        Assert.That(first.IsValid, Is.False);
                        Assert.That(first.Lifetime.IsCancellationRequested, Is.True);
                        Assert.That(firstHost.Runtime.Root.IsOpen, Is.False);
                        Assert.That(firstHost.TryGetScene(first.InstanceId, out _), Is.False);
                        Assert.That(run.Result.InstanceId.RuntimeId, Is.Not.EqualTo(first.InstanceId.RuntimeId));
                        yield return Wait(host.DisposeAsync().AsTask());
                    }
                    yield return new ExitPlayMode();
                    Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(original));
                    var audio = SceneManager.GetSceneByPath(Paths.Audio);
                    Assert.That(Entry(audio).ContentRoot.activeSelf, Is.True);
                    Assert.That(audio.isDirty, Is.False);
                    Assert.That(SceneManager.GetSceneByPath(Paths.East).isLoaded, Is.False);
                }
                Assert.That(File.ReadAllBytes(Paths.East), Is.EqualTo(authored));
            }
            finally
            {
                EditorSettings.enterPlayModeOptions = options;
                EditorSettings.enterPlayModeOptionsEnabled = wasEnabled;
                var audio = SceneManager.GetSceneByPath(Paths.Audio);
                if (openAudio && audio.isLoaded && !EditorApplication.isPlaying) EditorSceneManager.CloseScene(audio, true);
            }
        }

        [UnityTest]
        public IEnumerator SceneReloadDisabledFailsBeforeSubmittingAnyLoads()
        {
            var wasEnabled = EditorSettings.enterPlayModeOptionsEnabled;
            var options = EditorSettings.enterPlayModeOptions;
            try
            {
                EditorSettings.enterPlayModeOptionsEnabled = true;
                EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload |
                    EnterPlayModeOptions.DisableSceneReload;
                yield return new EnterPlayMode(false);
                var error = Assert.Throws<InvalidOperationException>(() => new UnitySceneHost(Paths.Catalog()));
                StringAssert.Contains("Reload Scene", error.Message);
                yield return new ExitPlayMode();
            }
            finally
            {
                EditorSettings.enterPlayModeOptions = options;
                EditorSettings.enterPlayModeOptionsEnabled = wasEnabled;
            }
        }

        private static IEnumerator Wait(Task task)
        {
            double deadline = EditorApplication.timeSinceStartup + 20;
            while (!task.IsCompleted && EditorApplication.timeSinceStartup < deadline) yield return null;
            Assert.That(task.IsCompleted, Is.True, "Unity operation timed out");
            task.GetAwaiter().GetResult();
        }
    }
}
