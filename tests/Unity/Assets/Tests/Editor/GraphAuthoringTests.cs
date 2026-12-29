using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using USceneGraph.Fixtures;
using USceneGraph.Unity;
using USceneGraph.Unity.Editor;
using Object = UnityEngine.Object;

namespace USceneGraph.Tests
{
    public sealed class GraphAuthoringTests
    {
        private SceneCatalogAsset _asset;
        private SceneGraphAuthoring _edit;
        private static SceneAsset Scene(string path) => AssetDatabase.LoadAssetAtPath<SceneAsset>(path);
        private GraphDocument Document() => GraphDocument.Authoring(_asset, new Dictionary<string, IndexedScene>());

        [SetUp]
        public void Create()
        {
            _asset = ScriptableObject.CreateInstance<SceneCatalogAsset>();
            _edit = new SceneGraphAuthoring(_asset);
            _edit.AddScene(Scene(Paths.East), Vector2.zero, "A");
            _edit.AddScene(Scene(Paths.West), Vector2.right * 360, "B");
            _edit.AddScene(Scene(Paths.Terrain), Vector2.right * 720);
        }

        [TearDown]
        public void Remove()
        {
            Undo.ClearUndo(_asset);
            Object.DestroyImmediate(_asset);
        }

        [Test]
        public void AddressableBindingSearchesByGroupAddressAndGuidAndSupportsUndo()
        {
            var original = SceneDelivery.Lookup;
            string id = AssetDatabase.AssetPathToGUID(Paths.Debug);
            try
            {
                SceneDelivery.Lookup = guid => guid == id ?
                    new SceneDelivery.Info(id, "world east", "Chapter 1", true, null) : default;
                _edit.AddScene(Scene(Paths.Debug), Vector2.zero, "Town");
                var node = Document().Scenes["Town"];
                Assert.That(node.AddressableGuid, Is.EqualTo(id));
                Assert.That(node.Matches("CHAPTER 1") && node.Matches("world east") && node.Matches(id));
                Assert.That(_asset.Build()["Town"].LocationKey, Is.EqualTo(id));
                Assert.Throws<ArgumentException>(() => _edit.SetDebugOnly("Town", true));

                Undo.FlushUndoRecordObjects();
                Undo.IncrementCurrentGroup();
                _edit.SetAddressable("Town", false);
                Undo.FlushUndoRecordObjects();
                Assert.That(Document().Issues.Any(i => i.Contains("Addressables を有効")));
                Undo.PerformUndo();
                Assert.That(_asset.Build()["Town"].LocationKey, Is.EqualTo(id));

                _asset.scenes.Single(e => e.key == "Town").addressableGuid = Guid.NewGuid().ToString("N");
                Assert.That(Document().Issues.Any(i => i.Contains("GUID が一致しません")));
                _edit.SetScene("Town", Scene(Paths.Debug));
                Assert.That(_asset.Build()["Town"].LocationKey, Is.EqualTo(id));
                SceneDelivery.Lookup = null;
                Assert.That(Document().Issues.Any(i => i.Contains("互換パッケージ")));
            }
            finally { SceneDelivery.Lookup = original; }
        }

        [Test]
        public void AGroupAndSceneListConflictIsVisibleEvenBeforeEnablingAddressables()
        {
            var original = SceneDelivery.Lookup;
            var id = AssetDatabase.AssetPathToGUID(Paths.East);
            try
            {
                SceneDelivery.Lookup = guid => guid == id ?
                    new SceneDelivery.Info(id, null, "Chapter", true, null) : default;
                Assert.That(Document().Issues.Any(i => i.Contains("二重登録")));
                Assert.Throws<ArgumentException>(() => _edit.SetAddressable("A", true));
                SceneDelivery.Lookup = _ => default;
                Assert.Throws<ArgumentException>(() => _edit.SetAddressable("A", true));
                Assert.That(Document().Issues, Is.Empty);
            }
            finally { SceneDelivery.Lookup = original; }
        }

        [Test]
        public void HardCyclesAreRejectedAndForwardPreloadLoopsRemainNonOwning()
        {
            _edit.Connect("A", "B", SceneLink.Required);
            _edit.Connect("B", "Terrain", SceneLink.Required);
            Assert.Throws<ArgumentException>(() => _edit.Connect("Terrain", "A", SceneLink.Required));
            Assert.Throws<ArgumentException>(() => _edit.Connect("A", "B", SceneLink.Required));
            Assert.Throws<ArgumentException>(() => _edit.Connect("B", "B", SceneLink.Preload));
            Assert.Throws<ArgumentException>(() => _edit.Connect("B", "Missing", SceneLink.Preload));
            _edit.Connect("Terrain", "A", SceneLink.Preload);
            _edit.Connect("A", "Terrain", SceneLink.Preload);
            _edit.SetLimits(2, 3, 20);
            _edit.SetEstimate("A", 5, 10);
            var graph = Document();
            Assert.That(graph.Issues, Is.Empty);
            Assert.That(graph.Edges.Count(e => e.Kind == Relation.Preload), Is.EqualTo(2));
            Assert.That(GraphQuery.Trace(graph.Scenes["Terrain"]).Count(), Is.EqualTo(1));
            Assert.That(_asset.Build().PlanPreloads(new SceneKey[] { "Terrain" }).Single().AdditionalMiB, Is.EqualTo(5));
            _edit.Disconnect("A", "Terrain", SceneLink.Preload);
            Assert.That(_asset.Build()["A"].PreloadTargets, Is.Empty);
            Assert.That(_asset.Build()["A"].Requires.Single().Value, Is.EqualTo("B"));
        }

        [Test]
        public void RenameRemovalGroupingAndUndoKeepOtherCatalogLinksIntact()
        {
            _edit.Connect("A", "Terrain", SceneLink.Required);
            _edit.Connect("B", "Terrain", SceneLink.Preload);
            _edit.SetGroup(new[] { "A", "B" }, "World");
            _edit.Move(new Dictionary<string, Vector2> { ["A"] = new Vector2(-10, 94) });
            _edit.Rename("Terrain", "Land");
            Assert.That(_asset.Build()["A"].Requires.Single().Value, Is.EqualTo("Land"));
            Assert.That(_asset.Build()["B"].PreloadTargets.Single().Value, Is.EqualTo("Land"));
            Assert.That(Document().Scenes["A"].Layout.position, Is.EqualTo(new Vector2(-10, 94)));
            Assert.That(Document().Scenes["B"].Layout.group, Is.EqualTo("World"));
            Assert.Throws<ArgumentException>(() => _edit.Rename("A", "B"));
            Assert.Throws<ArgumentException>(() => _edit.SetScene("B", Scene(Paths.East)));
            Assert.Throws<ArgumentException>(() => _edit.AddScene(Scene(Paths.West), Vector2.zero));
            Undo.FlushUndoRecordObjects();
            Undo.IncrementCurrentGroup();
            _edit.RemoveScenes(new[] { "Land" });
            Undo.FlushUndoRecordObjects();
            Assert.That(_asset.Build()["A"].Requires, Is.Empty);
            Assert.That(_asset.Build()["B"].PreloadTargets, Is.Empty);
            Assert.That(Scene(Paths.Terrain), Is.Not.Null);
            Undo.PerformUndo();
            Assert.That(_asset.Build()["A"].Requires.Single().Value, Is.EqualTo("Land"));
            Assert.That(_asset.Build()["B"].PreloadTargets.Single().Value, Is.EqualTo("Land"));
            Undo.PerformRedo();
            Assert.That(_asset.scenes.Length, Is.EqualTo(2));
        }

        [Test]
        public void OnlyTheEditedCatalogIsSavedAndLayoutAndLinksSurviveReimport()
        {
            var path = AssetDatabase.GenerateUniqueAssetPath("Assets/GraphSaveTest.asset");
            var copy = Object.Instantiate(_asset);
            AssetDatabase.CreateAsset(copy, path);
            try
            {
                var edit = new SceneGraphAuthoring(copy);
                edit.Connect("A", "B", SceneLink.Preload);
                edit.SetGroup(new[] { "A", "B" }, "World");
                edit.SetGroup(new[] { "Terrain" }, "Common");
                edit.RenameGroup("World", "Towns");
                Assert.Throws<ArgumentException>(() => edit.RenameGroup("Towns", "Common"));
                edit.SetLimits(1, 1, 10);
                edit.SetEstimate("B", 9, 4);
                edit.Save();
                Assert.That(EditorUtility.IsDirty(copy), Is.False);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
                var saved = AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>(path);
                Assert.That(saved.scenes.Count(e => e.layout.group == "Towns"), Is.EqualTo(2));
                Assert.That(saved.scenes.Single(e => e.key == "B").layout.position.x, Is.EqualTo(360));
                Assert.That(saved.Build().PlanPreloads(new SceneKey[] { "A" }).Single().AdditionalMiB, Is.EqualTo(9));
                Assert.That(_asset.Build()["A"].PreloadTargets, Is.Empty);
            }
            finally
            {
                Undo.ClearUndo(copy);
                AssetDatabase.DeleteAsset(path);
            }
        }

        [Test]
        public void DroppedScenesWithIdenticalNamesGetSeparateKeysAndAnImmutableLayoutForPlay()
        {
            var other = ScriptableObject.CreateInstance<SceneCatalogAsset>();
            try
            {
                var edit = new SceneGraphAuthoring(other);
                var keys = edit.AddScenes(new[] { Scene(Paths.East), Scene(Paths.West) }, new Vector2(70, 20));
                Assert.That(keys.Distinct().Count(), Is.EqualTo(2));
                edit.SetGroup(keys, "Areas");
                var source = other.Build();
                edit.SetGroup(keys, "Moved");
                Assert.That(SceneCatalogAsset.GetLayout(source, keys[0]).group, Is.EqualTo("Areas"));
                Assert.That(other.Build()[keys[1]].AssetId, Is.EqualTo(Paths.West));
                Assert.That(other.scenes[0].layout.position, Is.Not.EqualTo(other.scenes[1].layout.position));
            }
            finally { Undo.ClearUndo(other); Object.DestroyImmediate(other); }
        }
    }
}
