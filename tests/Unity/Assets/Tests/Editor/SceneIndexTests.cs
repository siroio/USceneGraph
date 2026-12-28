using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using USceneGraph.Fixtures;
using USceneGraph.Unity;
using USceneGraph.Unity.Editor;

namespace USceneGraph.Tests
{
    public sealed class SceneIndexTests
    {
        [Test]
        public void SavedLinksIdentifyTheSourceWithoutDisturbingOpenScenes()
        {
            var before = SceneManager.GetActiveScene();
            int count = SceneManager.sceneCount;
            int previews = EditorSceneManager.previewSceneCount;
            var index = new SceneIndex();
            var east = index.Read(Paths.East);
            Assert.That(east.Errors, Is.Empty);
            Assert.That(east.Exports.Select(e => e.Id), Is.EquivalentTo(new[] { "Root", "Door" }));
            var link = east.References.Single();
            Assert.That(link.Key, Is.EqualTo("B"));
            Assert.That(link.Id, Is.EqualTo("Door"));
            Assert.That(link.Contract, Is.EqualTo(typeof(GameObject).FullName));
            Assert.That(link.Location.ObjectPath, Is.EqualTo("Entry/Content/Door"));
            Assert.That(link.Location.Field, Is.EqualTo("destination"));
            Assert.That(link.Location.Component, Is.EqualTo(nameof(DoorLink)));
            Assert.That(index.Read(Paths.East), Is.SameAs(east));
            Assert.That(index.Read(Paths.Missing).Errors, Is.Not.Empty);
            Assert.That(index.Read(Paths.Duplicate).Errors, Is.Not.Empty);
            Assert.That(index.Read("Assets/Deleted.unity").Errors, Is.Not.Empty);
            Assert.That(SceneManager.sceneCount, Is.EqualTo(count));
            Assert.That(EditorSceneManager.previewSceneCount, Is.EqualTo(previews));
            Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(before));
        }

        [Test]
        public void VisitsNestedFieldsOnceEvenWhenManagedReferencesLoop()
        {
            var scene = EditorSceneManager.OpenPreviewScene(Paths.East);
            try
            {
                var root = scene.GetRootGameObjects().Single();
                var link = root.GetComponentInChildren<DoorLink>(true);
                link.branch = new DoorLink.Branch { targets = new[] { link.destination } };
                link.branch.next = link.branch;
                var data = SceneIndex.Inspect(scene, Paths.East, true);
                Assert.That(data.References.Count, Is.EqualTo(2));
                Assert.That(data.References.Any(r => r.Location.Field == "branch.targets.Array.data[0]"));
                root.GetComponent<FixtureController>().enabled = false;
                Assert.That(SceneIndex.Inspect(scene, Paths.East, true).Errors.Any(m => m.Contains("SceneController")));
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }

        [Test]
        public void UnsavedChangesAreLabelledAndNeverReplaceTheSavedIndex()
        {
            var index = new SceneIndex();
            var fromDisk = index.Read(Paths.East);
            var scene = EditorSceneManager.OpenScene(Paths.East, OpenSceneMode.Additive);
            try
            {
                var source = fromDisk.References.Single().Location.Resolve(scene);
                Assert.That(source, Is.TypeOf<DoorLink>());
                var serialized = new SerializedObject(source);
                serialized.FindProperty("destination.exportId").stringValue = "Missing";
                serialized.ApplyModifiedPropertiesWithoutUndo();
                EditorSceneManager.MarkSceneDirty(scene);
                var draft = index.Read(Paths.East);
                Assert.That(draft.Unsaved, Is.True);
                Assert.That(draft.References.Single().Id, Is.EqualTo("Missing"));
                Assert.That(scene.isDirty, Is.True);
            }
            finally { EditorSceneManager.CloseScene(scene, true); }
            Assert.That(index.Read(Paths.East).References.Single().Id, Is.EqualTo("Door"));
        }
    }
}
