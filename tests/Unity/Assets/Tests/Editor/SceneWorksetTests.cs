using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.Experimental.GraphView;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using static USceneGraph.Tests.GraphWindowTests;
using UnityEngine;
using UnityEngine.SceneManagement;
using USceneGraph.Fixtures;
using USceneGraph.Unity;
using USceneGraph.Unity.Editor;

namespace USceneGraph.Tests
{
    public sealed class SceneWorksetTests
    {
        private SceneSetup[] _original;
        private SceneCatalogAsset _catalog;
        private string _session;
        private Scene _boot;

        [SetUp]
        public void Begin()
        {
            // These tests replace the entire scene setup. Never close an interactive user's work.
            if (!Application.isBatchMode) Assert.Ignore("Run the scene-switch tests in an isolated batch Editor.");
            _session = "USceneGraph.Tests." + Guid.NewGuid();
            _catalog = AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>(Paths.PreloadCatalog);
            _original = EditorSceneManager.GetSceneManagerSetup();
            _boot = EditorSceneManager.OpenScene(Paths.Bootstrap, OpenSceneMode.Single);
        }

        [TearDown]
        public void End()
        {
            if (_session == null) return;
            SessionState.EraseString(_session);
            if (_original.Length > 0 && _original.All(s => !string.IsNullOrEmpty(s.path)))
                EditorSceneManager.RestoreSceneManagerSetup(_original);
            else EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        }

        private static SceneAsset Asset(string path) => AssetDatabase.LoadAssetAtPath<SceneAsset>(path);
        private GraphDocument Document() => GraphDocument.Authoring(_catalog, new Dictionary<string, IndexedScene>());
        private WorksetPlan Plan(params string[] paths) =>
            WorksetPlan.Build(Document(), paths.Select(Asset), Asset(paths[0]));
        private static string[] Setup() => EditorSceneManager.GetSceneManagerSetup()
            .Select(s => $"{s.path} / {s.isLoaded} / {s.isActive}").ToArray();

        [UnityTest]
        public IEnumerator AddBothFilteredListRowsToTheWorksetWithoutChangingTheOpenScenes()
        {
            var window = CreateTestGraph();
            try
            {
                var root = window.rootVisualElement;
                var panel = root.Q<GraphPanel>();
                window.UseCatalog(_catalog);
                yield return Until(() => panel?.Document?.Scenes.Count == 4, "workset list");
                if (GraphCapture.NativeWindows) window.position = new Rect(20, 20, 840, 540);
                var before = Setup();
                panel.Browse(true);
                panel.Search("Area.unity");
                var table = panel.Q<GraphTable>();
                table.SetSelection(new[] { 0, 1 });
                panel.Display(panel.Document, false);
                Assert.That(table.SelectedScenes().Select(n => n.Path), Is.EquivalentTo(new[] { Paths.East, Paths.West }));
                var add = root.Q<Button>("add-rows");
                Assert.That(add.enabledSelf);
                if (GraphCapture.NativeWindows)
                {
                    yield return Until(() => add.worldBound.width > 0 && root.panel.Pick(add.worldBound.center) == add,
                        "add filtered scenes directly from the list");
                    var point = add.worldBound.center;
                    yield return Drag(add, point, point);
                }
                else panel.AddSelectionToWorkset();
                Assert.That(root.Q<TabView>("detail-tabs").activeTab, Is.SameAs(root.Q<Tab>("workset-tab")));
                Assert.That(root.Q<DropdownField>("workset-active").choices, Is.EquivalentTo(new[] { "A", "B", "Terrain" }));
                Assert.That(Setup(), Is.EqualTo(before), "a draft must not open any scenes");
                Assert.That(table.Count, Is.EqualTo(2));
                panel.FilterRows(GraphRowFilter.Open);
                Assert.That(table.Count, Is.Zero);
                Assert.That(add.enabledSelf, Is.False);
                EditorSceneManager.OpenScene(Paths.West, OpenSceneMode.Additive);
                panel.Display(panel.Document, false);
                Assert.That(table.Count, Is.EqualTo(1));
                Assert.That(panel.SelectionId, Is.EqualTo("scene/B"));
                panel.Navigate("scene/Terrain");
                Assert.That(panel.Q("inspection-path"), Is.Not.Null);
                panel.ReturnTo(0);
                Assert.That(table.Filter, Is.EqualTo(GraphRowFilter.Open));
                Assert.That(table.Count, Is.EqualTo(1));
                Assert.That(panel.SelectionId, Is.EqualTo("scene/B"));
                Assert.That(root.Q<UnityEditor.UIElements.ToolbarSearchField>("search").value, Is.EqualTo("Area.unity"));
                Debug.Log("USG-TEST selected two list rows, staged A, B and shared Terrain, restored the filtered list");
            }
            finally { CloseGraph(window); }
        }

        [UnityTest]
        public IEnumerator AddSelectedScenesInTheNativeWorksetTabAndSeeTheActualSceneSetup()
        {
            var window = CreateTestGraph();
            try
            {
                var root = window.rootVisualElement;
                var panel = root.Q<GraphPanel>();
                window.UseCatalog(_catalog);
                yield return Until(() => panel?.Document?.Scenes.Count == 4, "catalog for workset");
                if (GraphCapture.NativeWindows)
                    window.position = new Rect(20, 20, 840, 540);
                var graph = panel.Q<GraphCanvas>();
                panel.Select("scene/A");
                graph.AddToSelection(graph.Q<Node>("scene/B"));
                var workset = root.Q<WorksetView>();
                panel.ShowWorkset();
                Assert.That(root.Q<TabView>("detail-tabs").activeTab, Is.SameAs(root.Q<Tab>("workset-tab")));
                if (!GraphCapture.NativeWindows || root.panel == null)
                {
                    workset.SetMembers(graph.SelectedScenes(), false);
                    Assert.That(workset.Q<DropdownField>("workset-active").choices,
                        Is.EquivalentTo(new[] { "A", "B", "Terrain" }));
                    yield break;
                }
                var add = root.Q<Button>("workset-add");
                yield return Until(() => add.worldBound.width > 0, "workset is visible");
                yield return Until(() => graph.scale >= .75f && graph.worldBound.Contains(graph.Q<Node>("scene/B").worldBound.center),
                    "keep the last selected member readable when selecting multiple scenes");
                Assert.That(graph.selection.OfType<Node>().Count(), Is.EqualTo(2));
                var center = add.worldBound.center;
                yield return Drag(add, center, center);
                var active = workset.Q<DropdownField>("workset-active");
                Assert.That(active.choices, Is.EquivalentTo(new[] { "A", "B", "Terrain" }));
                active.value = "B";
                var open = workset.Q<Button>("workset-open");
                Assert.That(open.enabledSelf, Is.True);
                yield return Until(() => root.panel.Pick(open.worldBound.center) == open,
                    "open button reachable in docked view");
                var at = open.worldBound.center;
                yield return Drag(open, at, at);
                yield return Until(() => SceneManager.GetActiveScene().path == Paths.West, "B is active");
                Assert.That(Setup().Length, Is.EqualTo(4));
                Assert.That(SceneManager.GetSceneByPath(Paths.Terrain).isLoaded);
                Assert.That(SceneManager.GetSceneByPath(Paths.Audio).isLoaded, Is.False);
                Assert.That(root.Q<Button>("workset-restore").enabledSelf);
                Assert.That(workset.Q<Label>(className: "workset-current").text, Does.EndWith("B"));
                Assert.That(panel.SelectionId, Is.EqualTo("scene/B"));
                Assert.That(new WorksetSession().Restore(out var message), Is.True, message);
                Assert.That(_boot.isLoaded && Setup().Length == 1);
                Debug.Log("USG-TEST workset click added East, West, Terrain; active West; restored Bootstrap");

            }
            finally { CloseGraph(window); }
        }

        [UnityTest]
        public IEnumerator WorldEditingAssetOpensItsCatalogAndPreviewsTheUnopenedScenes()
        {
            var asset = AssetDatabase.LoadAssetAtPath<SceneWorkset>(Paths.WorldWorkset);
            Assert.That(asset, Is.Not.Null);
            Assert.That(asset.catalog, Is.SameAs(_catalog));
            var plan = WorksetPlan.Build(Document(), asset.scenes, asset.activeScene);
            Assert.That(plan.Scenes.Single(s => s.Path == plan.Active).Key, Is.EqualTo("B"));
            Assert.That(plan.Scenes.Single(s => s.Required).Key, Is.EqualTo("Terrain"));
            var before = Setup();
            var window = CreateTestGraph();
            try
            {
                window.UseWorkset(asset);
                var panel = window.rootVisualElement.Q<GraphPanel>();
                yield return Until(() => panel?.Document?.Scenes.Count == 4 &&
                    panel.Q<WorksetView>().Q<DropdownField>("workset-active").value == "B", "opened workset asset");
                Assert.That(panel.Q<WorksetView>().Visible, Is.True);
                Assert.That(panel.SelectionId, Is.EqualTo("scene/B"), "focus the saved active member");
                Assert.That(Setup(), Is.EqualTo(before), "double-click is only a preview");
                yield return GraphCapture.Save(panel.Document, "scene/B", "workset", _catalog, panel.StartTest);
                yield return GraphCapture.Save(panel.Document, "scene/B", "workset-compact", _catalog, panel.StartTest);
            }
            finally { CloseGraph(window); }
        }

        [UnityTest]
        public IEnumerator TestFromTheWorksetRunsTheEditingDestinationAndCanStillRestoreAfterPlay()
        {
            var oldEnabled = EditorSettings.enterPlayModeOptionsEnabled;
            var oldOptions = EditorSettings.enterPlayModeOptions;
            var window = CreateTestGraph();
            var original = Setup();
            var session = new WorksetSession(_session);
            try
            {
                EditorSettings.enterPlayModeOptionsEnabled = true;
                EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload;
                var root = window.rootVisualElement;
                var panel = root.Q<GraphPanel>();
                window.UseCatalog(_catalog);
                yield return Until(() => panel?.Document?.Scenes.Count == 4, "authoring");
                panel.Select("scene/B");
                panel.Q<GraphCanvas>().AddToWorkset();
                var set = root.Q<WorksetView>();
                set.SetMembers(new[] { panel.Document.Scenes["A"] }, true);
                Assert.That(session.Apply(Plan(Paths.West, Paths.East), false, out string error), Is.True, error);
                var edited = Setup();
                Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(Paths.West));
                var play = root.Q<Button>("workset-test");
                Assert.That(play.enabledSelf);
                string requested = null;
                panel.StartTest = key => { requested = key; window.QueueTest(key); };
                if (!GraphCapture.NativeWindows || root.panel == null)
                    panel.StartTest(set.Q<DropdownField>("workset-active").value);
                else
                {
                    yield return Until(() => root.panel.Pick(play.worldBound.center) == play, "workset play");
                    var at = play.worldBound.center;
                    yield return Drag(play, at, at);
                }
                Assert.That(requested, Is.EqualTo("B"));
                yield return new EnterPlayMode(false);
                yield return Until(() => panel.Preview.Current == "B" && panel.Document?.Sample != null,
                    "B acquired directly from the workset");
                Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(Paths.Bootstrap));
                Assert.That(root.Q<TabView>("detail-tabs").style.display.value, Is.EqualTo(DisplayStyle.None));
                yield return new ExitPlayMode();
                yield return Until(() => panel.Document?.Catalog != null && panel.Document.Sample == null, "returned to edit");
                Assert.That(Setup(), Is.EqualTo(edited));
                Assert.That(set.Visible, Is.True);
                Assert.That(set.Q<DropdownField>("workset-active").value, Is.EqualTo("B"));
                Assert.That(new WorksetSession(_session).Restore(out error), Is.True, error);
                Assert.That(Setup(), Is.EqualTo(original));
                Debug.Log("USG-TEST workset B -> Play -> restored B editing setup -> previous Bootstrap");
            }
            finally
            {
                EditorSettings.enterPlayModeOptions = oldOptions;
                EditorSettings.enterPlayModeOptionsEnabled = oldEnabled;
                if (window) CloseGraph(window);
            }
        }

        [Test]
        public void WorksetAssetKeepsSceneReferencesAcrossKeyRenamesAndParticipatesInUndo()
        {
            var path = AssetDatabase.GenerateUniqueAssetPath("Assets/WorksetTest.asset");
            var draft = new WorksetDraft();
            draft.UseCatalog(_catalog);
            draft.Set(new[] { Asset(Paths.East), Asset(Paths.West) }, Asset(Paths.West));
            var copy = UnityEngine.Object.Instantiate(_catalog);
            try
            {
                draft.Create(path);
                var set = AssetDatabase.LoadAssetAtPath<SceneWorkset>(path);
                Assert.That(set.catalog, Is.EqualTo(_catalog));
                Assert.That(set.scenes.Length, Is.EqualTo(2));
                Assert.That(set.activeScene, Is.EqualTo(Asset(Paths.West)));
                var loaded = new WorksetDraft();
                loaded.UseCatalog(_catalog);
                loaded.Load(set);
                Undo.IncrementCurrentGroup();
                loaded.Set(new[] { Asset(Paths.Audio) }, Asset(Paths.Audio));
                Undo.FlushUndoRecordObjects();
                Assert.That(set.scenes.Single(), Is.EqualTo(Asset(Paths.Audio)));
                Undo.PerformUndo();
                Assert.That(set.scenes.Length, Is.EqualTo(2));
                Assert.That(set.activeScene, Is.EqualTo(Asset(Paths.West)));
                new SceneGraphAuthoring(copy).Rename("B", "North");
                var plan = WorksetPlan.Build(GraphDocument.Authoring(copy, new Dictionary<string, IndexedScene>()),
                    loaded.Scenes, loaded.Active);
                Assert.That(plan.Scenes.Single(s => s.Path == plan.Active).Key, Is.EqualTo("North"));
                Assert.That(plan.Scenes.Count, Is.EqualTo(3));
                loaded.UseCatalog(copy);
                Assert.Throws<InvalidOperationException>(() => loaded.Load(set));
                Undo.ClearUndo(set);
            }
            finally
            {
                Undo.ClearUndo(copy);
                UnityEngine.Object.DestroyImmediate(copy);
                if (draft.File && AssetDatabase.GetAssetPath(draft.File) == path) AssetDatabase.DeleteAsset(path);
            }
        }

        [Test]
        public void GroupSharesTerrainWithoutFollowingPreloadsOrReferences()
        {
            var plan = Plan(Paths.East, Paths.West);
            Assert.That(plan.Errors, Is.Empty);
            Assert.That(plan.Scenes.Select(s => s.Key), Is.EquivalentTo(new[] { "A", "B", "Terrain" }));
            Assert.That(plan.Scenes.Single(n => n.Key == "Terrain").Required, Is.True);
            Assert.That(plan.Closing.Select(s => s.path), Is.EqualTo(new[] { Paths.Bootstrap }));
            Assert.That(Plan(Paths.East).Scenes.Select(s => s.Key), Is.EquivalentTo(new[] { "A", "Terrain" }));
            var doc = Document();
            doc.Scenes["Terrain"].Path = "Assets/NoTerrain.unity";
            var invalid = WorksetPlan.Build(doc, new[] { Asset(Paths.East) }, Asset(Paths.East));
            var before = Setup();
            var session = new WorksetSession(_session);
            Assert.That(invalid.Errors.Any(s => s.Contains("Terrain")));
            Assert.That(session.Apply(invalid, false, out _), Is.False);
            Assert.That(Setup(), Is.EqualTo(before));
            Assert.That(session.CanRestore, Is.False);
        }

        [Test]
        public void AddReusesLoadedScenesAndRestoresOrderUnloadedStateAndActiveAcrossRecreation()
        {
            var terrain = EditorSceneManager.OpenScene(Paths.Terrain, OpenSceneMode.AdditiveWithoutLoading);
            var east = EditorSceneManager.OpenScene(Paths.East, OpenSceneMode.Additive);
            var root = east.GetRootGameObjects()[0];
            EditorSceneManager.MarkSceneDirty(east);
            var before = Setup();
            Assert.That(terrain.isLoaded, Is.False);
            var plan = Plan(Paths.West, Paths.East);
            var session = new WorksetSession(_session, confirm: _ => throw new Exception("must not ask about retained work"));
            Assert.That(session.Apply(plan, true, out string error), Is.True, error);
            Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(Paths.West));
            Assert.That(_boot.isLoaded && east.isDirty && root);
            Assert.That(SceneManager.GetSceneByPath(Paths.Terrain).isLoaded);
            Assert.That(Setup().Length, Is.EqualTo(4));
            Assert.That(session.Apply(Plan(Paths.West, Paths.East), true, out error), Is.True, error);
            var resumed = new WorksetSession(_session);
            Assert.That(resumed.CanRestore);
            Assert.That(resumed.Restore(out error), Is.True, error);
            Assert.That(Setup(), Is.EqualTo(before), "keep the original unloaded slot");
            Assert.That(east.isDirty && root, "never reload a common modified scene");
            Assert.That(resumed.CanRestore, Is.False);
        }

        [Test]
        public void CancelDoesNotTouchScenesAndOnlyClosingDirtyScenesNeedConfirmation()
        {
            var east = EditorSceneManager.OpenScene(Paths.East, OpenSceneMode.Additive);
            EditorSceneManager.MarkSceneDirty(east);
            EditorSceneManager.MarkSceneDirty(_boot);
            var before = Setup();
            Scene[] asked = null;
            var cancelled = new WorksetSession(_session, confirm: dirty => { asked = dirty; return false; });
            Assert.That(cancelled.Apply(Plan(Paths.East), false, out _), Is.False);
            Assert.That(asked, Is.EqualTo(new[] { _boot }));
            Assert.That(Setup(), Is.EqualTo(before));
            Assert.That(_boot.isDirty && east.isDirty && !cancelled.CanRestore);
            var accepted = new WorksetSession(_session, confirm: _ => true);
            Assert.That(accepted.Apply(Plan(Paths.East), false, out string error), Is.True, error);
            Assert.That(_boot.IsValid(), Is.False);
            Assert.That(east.isLoaded && east.isDirty);
            Assert.That(accepted.Restore(out error), Is.True, error);
            Assert.That(Setup(), Is.EqualTo(before));
            Assert.That(east.isDirty);
        }

        [Test]
        public void UntitledAndStaleSetupsAreBlockedBeforeMutatingAnything()
        {
            var session = new WorksetSession(_session);
            var stale = Plan(Paths.West);
            var extra = EditorSceneManager.OpenScene(Paths.Audio, OpenSceneMode.Additive);
            Assert.That(session.Apply(stale, false, out _), Is.False, "closing a scene omitted from the preview");
            Assert.That(extra.isLoaded && _boot.isLoaded);
            var untitled = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            EditorSceneManager.MarkSceneDirty(untitled);
            var plan = Plan(Paths.East);
            Assert.That(session.Apply(plan, false, out string error), Is.False);
            Assert.That(error, Does.Contain("保存"));
            Assert.That(untitled.isDirty && extra.isLoaded && _boot.isLoaded);
            Assert.That(session.CanRestore, Is.False);
            EditorSceneManager.CloseScene(untitled, true);
        }

        [Test]
        public void SwitchCanRemoveAndRecreateAnUnloadedSlotWithoutReloadingSharedScenes()
        {
            EditorSceneManager.OpenScene(Paths.Audio, OpenSceneMode.AdditiveWithoutLoading);
            var terrain = EditorSceneManager.OpenScene(Paths.Terrain, OpenSceneMode.Additive);
            EditorSceneManager.MarkSceneDirty(terrain);
            var before = Setup();
            var session = new WorksetSession(_session);
            Assert.That(session.Apply(Plan(Paths.East), false, out var error), Is.True, error);
            Assert.That(Setup().Length, Is.EqualTo(2));
            Assert.That(session.Restore(out error), Is.True, error);
            Assert.That(terrain.isLoaded && terrain.isDirty);
            Assert.That(Setup(), Is.EqualTo(before));
        }

        [Test]
        public void ASceneDirtiedDuringOpenIsNotCoveredByAnEarlierConfirmation()
        {
            var before = Setup();
            var session = new WorksetSession(_session, open: (path, mode) =>
            {
                var scene = EditorSceneManager.OpenScene(path, mode);
                EditorSceneManager.MarkSceneDirty(_boot);
                return scene;
            });
            Assert.That(session.Apply(Plan(Paths.East), false, out var message), Is.False);
            Assert.That(message, Does.Contain("保護"));
            Assert.That(Setup(), Is.EqualTo(before));
            Assert.That(_boot.isDirty && !session.CanRestore);
        }

        [Test]
        public void SavingBeforeASwitchDoesNotAllowDiscardingFreshEditsDuringOpen()
        {
            var path = AssetDatabase.GenerateUniqueAssetPath("Assets/WorksetSaveTest.unity");
            var edited = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            bool saved = false;
            try
            {
                Assert.That(EditorSceneManager.SaveScene(edited, path), Is.True);
                EditorSceneManager.MarkSceneDirty(edited);
                var before = Setup();
                var session = new WorksetSession(_session,
                    confirm: dirty => saved = dirty.SequenceEqual(new[] { edited }) &&
                        EditorSceneManager.SaveScene(edited) && !edited.isDirty,
                    open: (asset, mode) =>
                    {
                        var scene = EditorSceneManager.OpenScene(asset, mode);
                        EditorSceneManager.MarkSceneDirty(edited);
                        return scene;
                    });
                Assert.That(session.Apply(Plan(Paths.East), false, out var message), Is.False);
                Assert.That(saved, Is.True);
                Assert.That(message, Does.Contain("保護"));
                Assert.That(Setup(), Is.EqualTo(before));
                Assert.That(_boot.isLoaded && edited.isLoaded && edited.isDirty);
                Assert.That(session.CanRestore, Is.False);
            }
            finally
            {
                var temp = SceneManager.GetSceneByPath(path);
                if (temp.IsValid()) EditorSceneManager.CloseScene(temp, true);
                if (Asset(path)) AssetDatabase.DeleteAsset(path);
            }
        }

        [Test]
        public void ChangingTheRequiredScenesInvalidatesAPreviousPreview()
        {
            var copy = UnityEngine.Object.Instantiate(_catalog);
            try
            {
                var doc = GraphDocument.Authoring(copy, new Dictionary<string, IndexedScene>());
                var plan = WorksetPlan.Build(doc, new[] { Asset(Paths.East) }, Asset(Paths.East));
                var before = Setup();
                new SceneGraphAuthoring(copy).Connect("A", "Audio", SceneLink.Required);
                var session = new WorksetSession(_session);
                Assert.That(session.Apply(plan, false, out _), Is.False);
                Assert.That(Setup(), Is.EqualTo(before));
            }
            finally
            {
                Undo.ClearUndo(copy);
                UnityEngine.Object.DestroyImmediate(copy);
            }
        }

        [Test]
        public void OpenFailureRollsBackAndDoesNotConsumeThePreviousReturnPoint()
        {
            var session = new WorksetSession(_session);
            var before = Setup();
            Assert.That(session.Apply(Plan(Paths.Audio), true, out string error), Is.True, error);
            var intermediate = Setup();
            int opened = 0;
            var failing = new WorksetSession(_session, open: (path, mode) => ++opened == 2
                ? throw new InvalidOperationException("injected open fault") : EditorSceneManager.OpenScene(path, mode));
            Assert.That(failing.Apply(Plan(Paths.East), false, out error), Is.False);
            Assert.That(error, Does.Contain("injected open fault"));
            Assert.That(Setup(), Is.EqualTo(intermediate));
            Assert.That(session.Restore(out error), Is.True, error);
            Assert.That(Setup(), Is.EqualTo(before));
        }
    }
}
