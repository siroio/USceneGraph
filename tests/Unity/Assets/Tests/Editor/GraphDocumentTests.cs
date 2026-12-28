using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using USceneGraph.Fixtures;
using USceneGraph.Unity;
using USceneGraph.Unity.Editor;

namespace USceneGraph.Tests
{
    public sealed class GraphDocumentTests
    {
        private SceneCatalogAsset _asset;
        private Dictionary<string, IndexedScene> _index;

        [SetUp]
        public void SetUp()
        {
            _asset = Object.Instantiate(AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>(Paths.GraphCatalog));
            var index = new SceneIndex();
            _index = _asset.scenes.ToDictionary(s => s.assetPath, s => index.Read(s.assetPath));
        }

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(_asset);

        [Test]
        public void DependencyAndSavedLinksKeepTheirDirectionAndDoNotCreateOwners()
        {
            var doc = GraphDocument.Authoring(_asset, _index);
            Assert.That(doc.Scenes.Count, Is.EqualTo(4));
            Assert.That(doc.Scopes, Is.Empty);
            Assert.That(doc.Issues, Is.Empty);
            Assert.That(doc.Scenes["Terrain"].Incoming.Count(e => e.Kind == Relation.Dependency), Is.EqualTo(2));
            var link = doc.Scenes["B"].Incoming.Single(e => e.Kind == Relation.Serialized);
            Assert.That(link.From, Is.SameAs(doc.Scenes["A"]));
            Assert.That(link.ExportId, Is.EqualTo("Door"));
            Assert.That(link.Location.Field, Is.EqualTo("destination"));
            Assert.That(doc.Scenes["Terrain"].State, Is.Null);
            Assert.That(doc.Edges.All(e => e.Demand == null), Is.True);
        }

        [Test]
        public void ReportsCyclesAndBrokenRefsButLetsOptionalCyclesThrough()
        {
            _index[Paths.West].References.Add(new IndexedReference
            {
                Key = "A", Id = "Door", Contract = typeof(GameObject).FullName
            });
            Assert.That(GraphDocument.Authoring(_asset, _index).Issues, Is.Empty);
            _asset.scenes.Single(s => s.key == "Terrain").requires = new[] { "A" };
            _index[Paths.West].References.Add(new IndexedReference { Key = "Absent", Id = "X" });
            _index[Paths.East].References.Single().Contract = typeof(AudioSource).FullName;
            var doc = GraphDocument.Authoring(_asset, _index);
            Assert.That(doc.Issues.Any(s => s.Contains("USG001") && s.Contains("A -> Terrain -> A")), Is.True);
            Assert.That(doc.Scenes["Absent"].Missing, Is.True);
            Assert.That(doc.Scenes["A"].Problems.Any(s => s.Contains("B/Door") && s.Contains("AudioSource")), Is.True);
            Assert.That(doc.Edges.Count(e => e.Invalid && e.Kind == Relation.Dependency), Is.EqualTo(2));
        }

        [Test]
        public void EmptyKeysAndDeletedPathsAreActionableEvenIfCatalogCannotBuild()
        {
            _asset.scenes[0].key = "";
            _asset.scenes[1].assetPath = "Assets/Deleted.unity";
            var doc = GraphDocument.Authoring(_asset, _index);
            Assert.That(doc.Issues.Any(s => s.Contains("USG009")), Is.True);
            Assert.That(doc.Scenes["B"].Problems.Any(s => s.Contains("Assets/Deleted.unity")), Is.True);
        }
    }
}
