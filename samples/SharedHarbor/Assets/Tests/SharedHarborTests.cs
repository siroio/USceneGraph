#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using USceneGraph;
using USceneGraph.Unity;

namespace SharedHarbor.Tests
{
    public class SharedHarborTests
    {
        private const string Bootstrap = "Assets/Scenes/Bootstrap.unity";
        private static SceneCatalogAsset Catalog =>
            AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>("Assets/Data/Harbor.asset");

        private HarborDemo _demo;
        private VisualElement _ui;
        private SceneRuntime Runtime => _demo.Session.Host.Runtime;

        [UnityTest]
        public IEnumerator TwoPortsUseOneTerrainUntilBothReturn()
        {
            var snapshots = new List<SceneSnapshot>();
            var loaded = new List<int>();
            yield return Complete(SharedTerrainExample.RunAsync(Catalog, state =>
            {
                snapshots.Add(state);
                loaded.Add(Count("Terrain"));
                Debug.Log($"Terrain  保持数 {state.Owners.Count} / 物理シーン {loaded.Last()} / {state.Phase}");
            }));
            CollectionAssert.AreEqual(new[] { 2, 1, 0 }, snapshots.Select(s => s.Owners.Count));
            CollectionAssert.AreEqual(new[] { 1, 1, 0 }, loaded);
            Assert.AreEqual(snapshots[0].InstanceId, snapshots[1].InstanceId);
            Assert.AreEqual("West", snapshots[1].Owners.Single().Parent.Value.Key.Value);
            Assert.AreEqual(ScenePhase.Absent, snapshots[2].Phase);
        }

        [UnityTest]
        public IEnumerator PortPinsAndServiceHandlesHaveDifferentLifetimes() => Complete(CheckSession());

        private static async Task CheckSession()
        {
            var game = new HarborSession(Catalog);
            SceneHandle<IHarborBell> bell;
            var runtime = game.Host.Runtime;
            await using (game)
            {
                await game.StartAsync();
                Assert.AreEqual(2, runtime.Explain("Terrain").Owners.Count);
                var refs = runtime.CaptureDiagnostics().References.Where(r => r.Target == "Terrain");
                CollectionAssert.AreEquivalent(new[] { "DockE", "DockW" }, refs.Select(r => r.ExportId));

                var sound = game.Catalog.Service("Bell").Reference<IHarborBell>();
                Assert.IsTrue(runtime.Root.TryResolve(sound, out bell));
                Assert.IsTrue(bell.TryGet(out _));
                var audio = Content("Audio").GetComponent<AudioSource>();
                audio.mute = true;
                Assert.Greater(audio.clip.samples, 0);
                Assert.IsTrue(game.Ring());
                Assert.AreEqual(1, runtime.Explain("Audio").Owners.Count);

                await game.SetMapAsync(false);
                Assert.AreEqual(0, Count("West"));
                Assert.AreEqual(1, runtime.Explain("Terrain").Owners.Count);
                await game.MoveAsync();
                Assert.IsFalse(game.InEast);
                Assert.AreEqual(ScenePhase.Held, runtime.Explain("East").Phase);
                Assert.IsFalse(Content("East").activeInHierarchy);
                Assert.IsTrue(Content("West").activeInHierarchy);
                await game.SetReturnPointAsync(false);
                Assert.AreEqual(0, Count("East"));
                Assert.AreEqual(1, Count("Terrain"));
            }
            Assert.IsFalse(bell.TryGet(out _));
            Assert.IsTrue(runtime.IsRetired);
            Assert.AreEqual(0, Count("Audio") + Count("Terrain") + Count("West"));
        }

        [UnityTest]
        public IEnumerator PreloadBecomesRunAndBackRestoresParty()
        {
            yield return StartDemo();
            Assert.AreEqual(2, Runtime.Explain("Audio").Owners.Count);
            Assert.That(_ui.Q<Label>("owners").text, Does.Contain("East").And.Contain("West"));
            Click("scene-West");
            _ui.Q<Toggle>("map").value = false;
            yield return Until(() => Ready("travel") && Count("West") == 0, "West を解放");
            Click("party");
            yield return Until(() => Ready("ask") && Phase("West") == ScenePhase.Held, "West を先読み");
            Assert.IsFalse(Content("West").activeInHierarchy);
            var instance = Runtime.Explain("West").InstanceId;
            Click("team-2");
            Click("ask");
            yield return Until(() => Ready("accept"), "確認を表示");
            Assert.IsFalse(Ready("ask"));
            Click("travel");
            yield return Until(() => Ready("travel") && Phase("East") == ScenePhase.Held, "確認中の移動");
            Assert.IsTrue(Ready("cancel"));
            Assert.AreEqual(ScenePhase.Active, Phase("West"));
            Assert.AreEqual(instance, Runtime.Explain("West").InstanceId);
            Assert.AreEqual(1, Count("West"));
            Click("cancel");
            yield return Until(() => Ready("ask"), "確認を閉じる");
            Click("ask");
            yield return Until(() => Ready("accept"), "再確認");
            Click("accept");
            yield return Until(() => Ready("back"), "出撃");
            Click("travel");
            yield return Until(() => Ready("travel") && _demo.Session.InEast, "東港に戻る");
            Assert.AreEqual(ScenePhase.Active, Phase("West"), "Battle が使っている間は West が必要");
            Assert.IsTrue(Content("West").activeInHierarchy);
            Click("back");
            yield return Until(() => Ready("ask") && Phase("West") == ScenePhase.Held, "編成に復帰");
            Assert.IsTrue(_ui.Q("team-2").ClassListContains("selected"));
            Click("home");
            yield return Until(() => Ready("party") && Count("West") == 0, "ホームに戻る");
        }

        [UnityTest]
        public IEnumerator StopWhileWaitingForDialogThenRestart()
        {
            yield return StartDemo();
            var old = Runtime;
            Click("party");
            yield return Until(() => Ready("ask"), "編成");
            Click("ask");
            yield return Until(() => Ready("cancel"), "確認");
            Click("end");
            yield return Until(() => Ready("end") && _demo.Session == null, "終了");
            Assert.IsTrue(old.IsRetired);
            Assert.AreEqual(0, _ui.Q("pages").childCount);
            Assert.AreEqual(0, Count("East") + Count("West") + Count("Terrain") + Count("Audio"));
            Click("end");
            yield return Until(() => Ready("party") && Ready("travel"), "再開");
            Assert.AreNotSame(old, Runtime);
            Assert.AreEqual(1, Count("Terrain"));
        }

        private IEnumerator StartDemo()
        {
            yield return SceneManager.LoadSceneAsync(Bootstrap, LoadSceneMode.Additive);
            _demo = UnityEngine.Object.FindFirstObjectByType<HarborDemo>();
            _ui = _demo.GetComponent<UIDocument>().rootVisualElement;
            yield return Until(() => Ready("party") && Ready("travel"), "起動");
        }

        [UnityTearDown]
        public IEnumerator UnloadDemo()
        {
            if (_demo && _demo.Session != null)
            {
                yield return Until(() => Ready("end"), "操作の終了");
                Click("end");
                yield return Until(() => _demo.Session == null, "全シーンを解放");
            }
            if (SceneManager.GetSceneByPath(Bootstrap).isLoaded)
                yield return SceneManager.UnloadSceneAsync(Bootstrap);
        }

        private ScenePhase Phase(string key) => Runtime.Explain(key).Phase;
        private static int Count(string key) => Enumerable.Range(0, SceneManager.sceneCount)
            .Select(SceneManager.GetSceneAt).Count(s => s.isLoaded && s.path == $"Assets/Scenes/{key}.unity");
        private static GameObject Content(string key) => SceneManager.GetSceneByName(key)
            .GetRootGameObjects().Single().GetComponent<SceneEntry>().ContentRoot;

        private bool Ready(string name) => _ui.Q<Button>(name) is { enabledInHierarchy: true } button
            && button.worldBound.width > 0;

        private void Click(string name)
        {
            Assert.IsTrue(Ready(name), name);
            using var submit = NavigationSubmitEvent.GetPooled();
            var button = _ui.Q<Button>(name);
            submit.target = button;
            button.SendEvent(submit);
        }

        private static IEnumerator Complete(Task task)
        {
            yield return Until(() => task.IsCompleted, "非同期操作");
            task.GetAwaiter().GetResult();
        }

        private static IEnumerator Until(Func<bool> condition, string step)
        {
            double limit = Time.realtimeSinceStartupAsDouble + 15;
            while (!condition())
            {
                if (Time.realtimeSinceStartupAsDouble > limit) Assert.Fail($"タイムアウト　{step}");
                yield return null;
            }
            yield return null;
        }
    }
}
#endif
