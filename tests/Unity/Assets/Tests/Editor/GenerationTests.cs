using System;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using USceneGraph.Fixtures;
using USceneGraph.Fixtures.Generated;
using USceneGraph.Unity;
using USceneGraph.Unity.Editor;
using Object = UnityEngine.Object;

namespace USceneGraph.Tests
{
    public sealed class GenerationTests
    {
        [Test]
        public void GeneratedCodeSnapshotAndSavedCatalogAgree()
        {
            var profile = AssetDatabase.LoadAssetAtPath<SceneGenerationProfile>(Paths.Profile);
            var plan = SceneGraphGenerator.Prepare(profile, EditorUserBuildSettings.activeBuildTarget);
            plan.Verify();
            var saved = profile.catalog.Build(false);
            var fromCode = SceneBindings.CreateCatalog();
            Assert.That(fromCode.LoadOrder, Is.EqualTo(saved.LoadOrder));
            foreach (var key in saved.LoadOrder)
            {
                Assert.That(fromCode[key].Requires, Is.EqualTo(saved[key].Requires));
                Assert.That(fromCode[key].AssetId, Is.EqualTo(saved[key].AssetId));
                Assert.That(fromCode[key].EstimatedMiB, Is.EqualTo(saved[key].EstimatedMiB));
            }
            Assert.That(fromCode[SceneBindings.Scene_B].Requires, Is.EqualTo(new[] { SceneBindings.Scene_Terrain }));
            Assert.That(SceneBindings.Service_Ground.ExportId, Is.EqualTo("Service"));
            var content = Encoding.UTF8.GetString(plan.Data[GeneratedSceneFiles.Snapshot]);
            Assert.That(content, Does.Not.Contain("DebugOverlay"));
            Assert.That(Encoding.UTF8.GetString(plan.Data[GeneratedSceneFiles.Code]), Does.Not.Contain("DebugOverlay"));
            var map = JsonUtility.FromJson<SceneSourceMap>(Encoding.UTF8.GetString(plan.Data[GeneratedSceneFiles.Sources]));
            var rows = content.TrimEnd().Split('\n');
            Assert.That(rows.Length, Is.EqualTo(map.rows.Count));
            var reference = map.rows.Single(r => rows[r.line - 1] == "observe A B");
            Assert.That(reference.asset, Is.EqualTo(Paths.East));
            Assert.That(reference.field, Does.Contain("DoorLink"));
            Assert.That(rows.Count(row => row == "requires A Terrain"), Is.EqualTo(1));
            Assert.That(rows, Does.Contain("service A Terrain"));
            Assert.Throws<InvalidOperationException>(() =>
                SceneGraphGenerator.Verify(profile, BuildTarget.Android, false));
            Debug.Log($"USG-TEST Generated {rows.Length} origins, resolved optional door, shared provider and wrong target");
        }

        [Test]
        public void WriterDoesNotTouchIdenticalFilesAndRejectsStaleOrForeignOutput()
        {
            var dir = "Library/USceneGraph.Tests/" + Guid.NewGuid().ToString("N");
            GeneratedSceneFiles Plan(string marker) =>
                new(dir, "profile", "catalog", "target", marker, "version 1\nscene A\n", "// " + marker, new SceneSourceMap());
            var first = Plan("v1");
            Assert.That(first.Write(), Is.True);
            var path = Path.Combine(dir, GeneratedSceneFiles.Code);
            var time = File.GetLastWriteTimeUtc(path);
            Assert.That(first.Write(), Is.False);
            Assert.That(File.GetLastWriteTimeUtc(path), Is.EqualTo(time));
            var next = Plan("v2");
            Assert.Throws<InvalidOperationException>(() => next.Verify());
            Assert.That(next.Write(), Is.True);
            next.Verify();
            File.AppendAllText(path, "// interrupted\n");
            Assert.Throws<InvalidOperationException>(() => next.Verify());
            Assert.That(next.Write(), Is.True);
            File.WriteAllText(Path.Combine(dir, GeneratedSceneFiles.Manifest), "{\"profile\":\"another\"}");
            Assert.Throws<IOException>(() => first.Write());
            Assert.That(File.ReadAllText(path), Is.EqualTo("// v2"));
        }

        [Test]
        public void CollisionsUnsafeTypeNamesAndDebugOnlyDependenciesFailBeforeGeneration()
        {
            var writer = new SceneBindingSource("Game.Test");
            writer.Scene(new SceneDefinition("A-B"));
            Assert.Throws<ArgumentException>(() => writer.Scene(new SceneDefinition("A B")));
            Assert.Throws<ArgumentException>(() => new SceneBindingSource("Game { }"));
            Assert.Throws<ArgumentException>(() => writer.Screen(new NavigationCatalogAsset.ScreenSpec
                { id = "Hub", arguments = "No.Such.Type" }));
            var asset = ScriptableObject.CreateInstance<SceneCatalogAsset>();
            try
            {
                asset.scenes = new[]
                {
                    new SceneCatalogAsset.Entry("Demo", Paths.East, "Debug"),
                    new SceneCatalogAsset.Entry("Debug", Paths.West) { debugOnly = true }
                };
                Assert.That(asset.Build(true).Contains("Debug"));
                var exception = Assert.Throws<SceneCatalogException>(() => asset.Build(false));
                Assert.That(exception.Issues.Single().Code, Is.EqualTo("USG003"));
                asset.scenes[0].requires = Array.Empty<string>();
                Assert.That(asset.Build(false).Contains("Debug"), Is.False);
            }
            finally { Object.DestroyImmediate(asset); }
        }
    }
}
