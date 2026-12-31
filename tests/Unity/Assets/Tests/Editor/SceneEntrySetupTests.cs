using System;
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
    public sealed class SceneEntrySetupTests
    {
        private Scene _previous;
        private Scene _scene;
        private SceneSetup[] _original;

        [SetUp]
        public void OpenEmptyScene()
        {
            if (!Application.isBatchMode) Assert.Ignore("Use a separate batch Editor for scene and Undo tests.");
            _original = EditorSceneManager.GetSceneManagerSetup();
            _previous = EditorSceneManager.OpenScene(Paths.Bootstrap, OpenSceneMode.Single);
            _scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            if (SceneManager.GetActiveScene() != _scene) SceneManager.SetActiveScene(_scene);
            Assert.AreEqual(_scene, SceneManager.GetActiveScene());
        }

        [TearDown]
        public void RestoreScene()
        {
            if (!_scene.IsValid()) return;
            SceneManager.SetActiveScene(_previous);
            EditorSceneManager.CloseScene(_scene, true);
            if (_original.Length > 0 && Array.TrueForAll(_original, item => !string.IsNullOrEmpty(item.path)))
                EditorSceneManager.RestoreSceneManagerSetup(_original);
            else EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        }

        [Test]
        public void WrapsTheActiveSceneWithoutChangingTransformsAndSupportsOneUndo()
        {
            var existing = _previous.GetRootGameObjects();
            var first = new GameObject("Player");
            var second = new GameObject("Hidden");
            first.transform.SetPositionAndRotation(new Vector3(3, 7, -2), Quaternion.Euler(0, 70, 0));
            first.transform.localScale = new Vector3(1, 2, 3);
            var before = first.transform.localToWorldMatrix;
            second.SetActive(false);

            var entry = SceneEntrySetup.Prepare(_scene);
            var content = entry.ContentRoot.transform;
            Assert.That(_scene.rootCount, Is.EqualTo(1));
            Assert.AreEqual(entry.transform, content.parent);
            Assert.AreEqual(first.transform, content.GetChild(0));
            Assert.AreEqual(second.transform, content.GetChild(1));
            Assert.AreEqual(before, first.transform.localToWorldMatrix);
            Assert.IsFalse(second.activeSelf);
            Assert.IsEmpty(SceneIndex.Inspect(_scene, "", true).Errors);
            Assert.Throws<InvalidOperationException>(() => SceneEntrySetup.Prepare(_scene));

            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            Assert.That(_scene.GetRootGameObjects(), Is.EqualTo(new[] { first, second }));
            Assert.AreEqual(before, first.transform.localToWorldMatrix);
            Undo.PerformRedo();
            Assert.That(_scene.rootCount, Is.EqualTo(1));
            Assert.IsEmpty(SceneIndex.Inspect(_scene, "", true).Errors);
            Assert.That(_previous.GetRootGameObjects(), Is.EqualTo(existing));
        }

        [Test]
        public void SupportsEmptyScenesAndRejectsOtherScenes()
        {
            Assert.Throws<InvalidOperationException>(() => SceneEntrySetup.Prepare(_previous));
            var entry = SceneEntrySetup.Prepare(_scene);
            Assert.That(entry.ContentRoot.transform.childCount, Is.Zero);
            Assert.AreEqual(_scene, entry.gameObject.scene);
            Assert.That(_scene.path, Is.Empty);
        }

        [Test]
        public void RejectsProtectedRootsBeforeMovingAnyObjects()
        {
            var editable = new GameObject("First");
            var protectedRoot = new GameObject("Locked") { hideFlags = HideFlags.NotEditable };
            try
            {
                var problem = Assert.Throws<InvalidOperationException>(() => SceneEntrySetup.Prepare(_scene));
                Assert.That(problem.Message, Does.Contain(protectedRoot.name));
                Assert.That(_scene.GetRootGameObjects(), Is.EqualTo(new[] { editable, protectedRoot }));
            }
            finally { protectedRoot.hideFlags = HideFlags.None; }
        }

        [Test]
        public void DetectsTheRequiredEntryEvenOnAnInactiveController()
        {
            var go = new GameObject("Existing");
            go.AddComponent<FixtureController>();
            go.SetActive(false);
            var entry = go.GetComponent<SceneEntry>();
            Assert.IsNotNull(entry);
            var problem = Assert.Throws<InvalidOperationException>(() => SceneEntrySetup.Prepare(_scene));
            Assert.That(problem.Message, Does.Contain("SceneEntry"));
            Assert.AreSame(entry, go.GetComponent<SceneEntry>());
            Assert.That(_scene.GetRootGameObjects(), Is.EqualTo(new[] { go }));
        }
    }
}
