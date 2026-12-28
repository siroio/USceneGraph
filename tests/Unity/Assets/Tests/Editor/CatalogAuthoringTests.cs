using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using USceneGraph.Fixtures;
using USceneGraph.Unity;

namespace USceneGraph.Tests
{
    public sealed class CatalogAuthoringTests
    {
        [Test]
        public void InspectorAndRuntimeUseTheSameCatalogAndCycleDiagnostics()
        {
            var asset = ScriptableObject.CreateInstance<SceneCatalogAsset>();
            try
            {
                asset.scenes = new[]
                {
                    new SceneCatalogAsset.Entry("A", Paths.East, "Terrain"),
                    new SceneCatalogAsset.Entry("Terrain", Paths.Terrain)
                };
                var catalog = asset.Build();
                Assert.That(catalog["A"].AssetId, Is.EqualTo(Paths.East));
                Assert.That(catalog["A"].Requires.Single().Value, Is.EqualTo("Terrain"));
                asset.scenes[1].requires = new[] { "A" };
                var error = Assert.Throws<SceneCatalogException>(() => asset.Build());
                Assert.That(error.Issues.Single().Code, Is.EqualTo("USG001"));
                Assert.That(string.Join(" -> ", error.Issues.Single().Path), Is.EqualTo("A -> Terrain -> A"));
                Assert.That(catalog["Terrain"].Requires, Is.Empty);
            }
            finally { Object.DestroyImmediate(asset); }
        }

        [Test]
        public void ObjectReferenceRoundTripsWithItsExactContract()
        {
            var obj = new GameObject("reference");
            try
            {
                var link = obj.AddComponent<DoorLink>();
                var serialized = new SerializedObject(link);
                var target = serialized.FindProperty("destination");
                target.FindPropertyRelative("sceneKey").stringValue = "B";
                target.FindPropertyRelative("exportId").stringValue = "Door";
                serialized.ApplyModifiedPropertiesWithoutUndo();
                var value = link.destination.Value;
                Assert.That(value.Key.Value, Is.EqualTo("B"));
                Assert.That(value.ExportId, Is.EqualTo("Door"));
                Assert.That(link.destination.Contract, Is.EqualTo(typeof(GameObject)));
            }
            finally { Object.DestroyImmediate(obj); }
        }
    }
}
