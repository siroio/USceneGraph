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
    public sealed class WorldMapTests
    {
        [Test]
        public void SceneViewBoundsAreXZAndShareTheSameWorldIndexAndWorkset()
        {
            var source = AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>(Paths.JourneyCatalog);
            var catalog = Object.Instantiate(source);
            var map = catalog.world = Object.Instantiate(source.world);
            try
            {
                var scenes = WorldMapInspector.Nearby(catalog, 1, 65);
                Assert.That(scenes.Select(s => AssetDatabase.GetAssetPath(s)), Is.EqualTo(new[] { Paths.West, Paths.East }));
                var doc = GraphDocument.Authoring(catalog, new Dictionary<string, IndexedScene>());
                var plan = WorksetPlan.Build(doc, scenes, scenes[0]);
                Assert.That(plan.Scenes.Select(s => s.Path), Is.EquivalentTo(new[] { Paths.West, Paths.East, Paths.Terrain }));
                Assert.That(plan.Active, Is.EqualTo(Paths.West));
                var before = map.areas[0].bounds;
                Undo.IncrementCurrentGroup();
                WorldMapInspector.Move(map, 0, new Bounds(new Vector3(150, 10, 0), new Vector3(40, 1, 100)));
                Assert.That(map.areas[0].bounds, Is.EqualTo(new Rect(130, -50, 40, 100)));
                Assert.That(WorldMapInspector.Nearby(catalog, 1, 65).Length, Is.EqualTo(1));
                Undo.FlushUndoRecordObjects();
                Undo.PerformUndo();
                Assert.That(map.areas[0].bounds, Is.EqualTo(before));
                Undo.IncrementCurrentGroup();
                WorldMapInspector.Move(map, 0, new Bounds(new Vector3(-55, 73, 17), new Vector3(before.width, 0, before.height)));
                Assert.That(map.areas[0].bounds.center, Is.EqualTo(new Vector2(-55, 17)));
                Assert.That(map.areas[0].bounds.size, Is.EqualTo(before.size));
                Undo.FlushUndoRecordObjects();
                Undo.PerformUndo();
                Assert.That(map.areas[0].bounds, Is.EqualTo(before));
                map.areas[1].key = "Unknown";
                Assert.Throws<ArgumentException>(() => catalog.Build());
                Assert.That(source.world.areas[1].key, Is.EqualTo("B"));
            }
            finally
            {
                Undo.ClearUndo(map);
                Object.DestroyImmediate(map);
                Object.DestroyImmediate(catalog);
            }
        }
    }
}
