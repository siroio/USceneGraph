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
    public sealed class GraphLayoutTests
    {
        [Test]
        public void DependenciesFlowToTheRightWhileOptionalLinksAndCyclesCannotBreakLayout()
        {
            var asset = Object.Instantiate(AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>(Paths.GraphCatalog));
            try
            {
                var index = new SceneIndex();
                var data = asset.scenes.ToDictionary(e => e.assetPath, e => index.Read(e.assetPath));
                var doc = GraphDocument.Authoring(asset, data);
                var query = new GraphQuery();
                var plan = new GraphLayout(doc, query, doc.Scenes["A"]);
                Assert.That(plan.Edges.Count, Is.EqualTo(3));
                Rect Box(string key) => plan.Boxes[doc.Scenes[key]];
                Assert.That(Box("A").xMin, Is.EqualTo(Box("B").xMin));
                Assert.That(Box("B").xMax, Is.LessThan(Box("Terrain").xMin));
                query.References = false;
                query.Area = GraphArea.Nearby;
                plan = new GraphLayout(doc, query, doc.Scenes["A"]);
                Assert.That(plan.Boxes.Keys.Select(n => n.Key), Is.EquivalentTo(new[] { "Terrain", "A" }));
                Assert.That(plan.Edges.Count, Is.EqualTo(1));

                asset.scenes.Single(e => e.key == "Terrain").requires = new[] { "A" };
                doc = GraphDocument.Authoring(asset, data);
                query.Area = GraphArea.Problems;
                plan = new GraphLayout(doc, query, doc.Scenes["A"]);
                Assert.That(plan.Boxes.ContainsKey(doc.Scenes["Terrain"]), Is.True);
                foreach (var box in plan.Boxes.Values)
                    Assert.That(plan.Boxes.Values.Count(box.Overlaps), Is.EqualTo(1));
            }
            finally { Object.DestroyImmediate(asset); }
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ArrangeKeepsWorldAndSharedScenesInDistinctGroups(bool edit)
        {
            var asset = AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>(Paths.PreloadCatalog);
            var doc = GraphDocument.Authoring(asset, new Dictionary<string, IndexedScene>());
            var plan = new GraphLayout(doc, new GraphQuery { Authoring = edit }, doc.Scenes["A"]);
            Rect Box(string key) => plan.Boxes[doc.Scenes[key]];
            var worldRight = Mathf.Max(Box("A").xMax, Box("B").xMax);
            var commonLeft = Mathf.Min(Box("Terrain").xMin, Box("Audio").xMin);
            Assert.That(worldRight + 60, Is.LessThan(commonLeft), "allow room for the native group borders");
        }

        [Test]
        public void PortOrderFollowsSavedPositionsEvenWhenTheAutomaticLayoutDiffers()
        {
            var asset = AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>(Paths.PreloadCatalog);
            var doc = GraphDocument.Authoring(asset, new Dictionary<string, IndexedScene>());
            doc.Scenes["Audio"].Layout.position.y = -500;
            var plan = new GraphLayout(doc, new GraphQuery(), doc.Scenes["B"]);
            var outputs = plan.Edges.Where(w => w.Edge.From.Key == "B").Select(w => w.Edge.To.Key);
            Assert.That(outputs, Is.EqualTo(new[] { "Audio", "Terrain" }));
        }

        [Test]
        public void ThousandsOfLinksShareOneWireAndPreserveEverySource()
        {
            var doc = new GraphDocument();
            var source = doc.Scenes["A"] = new GraphNode { Key = "A" };
            var destination = doc.Scenes["B"] = new GraphNode { Key = "B" };
            for (int i = 0; i < 2500; ++i)
            {
                var edge = new GraphEdge { From = source, To = destination, Kind = Relation.Serialized, ExportId = "Door" + i };
                doc.Edges.Add(edge);
                source.Outgoing.Add(edge);
                destination.Incoming.Add(edge);
            }
            var plan = new GraphLayout(doc, new GraphQuery(), source);
            Assert.That(plan.Edges.Count, Is.EqualTo(1));
            Assert.That(plan.Edges[0].Count, Is.EqualTo(2500));
            Assert.That(source.Outgoing.Count, Is.EqualTo(2500));
            Assert.That(destination.Matches("Door2499"), Is.True);
        }

        [Test]
        public void ObjectPathAndQualifiedFieldSearchFindBothEndsOfTheSavedReference()
        {
            var source = new GraphNode { Key = "East" };
            var target = new GraphNode { Key = "West" };
            var edge = new GraphEdge { From = source, To = target, Kind = Relation.Serialized,
                Location = new SceneLocation { ObjectPath = "World/Gate", Component = "DoorLink", Field = "destination" } };
            source.Outgoing.Add(edge);
            target.Incoming.Add(edge);
            var nodes = new[] { source, target, new GraphNode { Key = "Terrain" } };
            foreach (var search in new[] { "World/Gate", "DoorLink", "destination", "  doorlink.DESTINATION " })
                Assert.That(GraphQuery.Matches(nodes, search), Is.EquivalentTo(new[] { source, target }));
            Assert.That(GraphQuery.Matches(nodes, "DoorLink.other"), Is.Empty);
        }

        [Test]
        public void BoundedViewCanFindAMatchOutsideTheInitialWindow()
        {
            var doc = new GraphDocument();
            for (int i = 0; i < 1200; ++i)
                doc.Scenes.Add("Cell" + i, new GraphNode { Key = "Cell" + i, Path = "World/Cell" + i });
            var query = new GraphQuery();
            var plan = new GraphLayout(doc, query, doc.Scenes["Cell1199"]);
            Assert.That(plan.Boxes.Count, Is.LessThan(200));
            Assert.That(plan.Omitted + plan.Boxes.Count, Is.EqualTo(1200));
            Assert.That(plan.Boxes.ContainsKey(doc.Scenes["Cell1199"]));
            query.Text = "world/CELL934";
            plan = new GraphLayout(doc, query, doc.Scenes["Cell0"]);
            Assert.That(plan.Boxes.Keys.Single().Key, Is.EqualTo("Cell934"));
        }
    }
}
