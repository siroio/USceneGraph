using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Experimental.GraphView;
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using USceneGraph.Fixtures;
using USceneGraph.Unity;
using USceneGraph.Unity.Editor;

namespace USceneGraph.Tests
{
    public sealed partial class GraphWindowTests
    {
        [UnityTest]
        public IEnumerator OneShotGraphLaunchIsConsumedEvenWithDomainReloadDisabled()
        {
            var window = ShowGraph();
            var oldEnabled = EditorSettings.enterPlayModeOptionsEnabled;
            var oldOptions = EditorSettings.enterPlayModeOptions;
            try
            {
                EditorSettings.enterPlayModeOptionsEnabled = true;
                EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload;
                var catalog = AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>(Paths.PreloadCatalog);
                window.UseCatalog(catalog);
                var root = window.rootVisualElement;
                GraphPanel Panel() => root.Q<GraphPanel>();
                yield return Until(() => Panel()?.Document?.Catalog?.PreloadLimits.Depth == 2, "selected catalog");
                window.QueueTest("A");
                yield return new EnterPlayMode(false);
                yield return Until(() => Panel()?.Preview.Current == "A" &&
                    Panel()?.Document?.Scenes["B"].State.Preload?.State == ScenePreloadState.Held,
                    "one-off trigger issued a Run and an automatic Hold");
                Assert.That(root.Q<Label>("selection").text, Is.EqualTo("A"));
                Assert.That(root.Q<Toolbar>("preview").style.display.value, Is.EqualTo(DisplayStyle.Flex));
                yield return new ExitPlayMode();
                yield return Until(() => Panel()?.Document?.Sample == null && Panel()?.Document?.Scenes.Count == 4,
                    "editing resumed");
                yield return new EnterPlayMode(false);
                for (int i = 0; i < 5; i++) yield return null;
                Assert.That(Panel().Preview.Runtime, Is.Null);
                Assert.That(Panel().Document, Is.Null, "the next normal Play must never reuse the test request");
                yield return new ExitPlayMode();
            }
            finally
            {
                EditorSettings.enterPlayModeOptions = oldOptions;
                EditorSettings.enterPlayModeOptionsEnabled = oldEnabled;
                if (window) CloseGraph(window);
            }
        }

        [UnityTest]
        public IEnumerator TestBootstrapRestoresTheEditSetAndAnyPreviousPlayOverride()
        {
            var original = EditorSceneManager.playModeStartScene;
            var active = SceneManager.GetActiveScene().path;
            var paths = new[] { Paths.East, Paths.West, Paths.Terrain };
            var opened = paths.Where(p => !SceneManager.GetSceneByPath(p).isLoaded).ToArray();
            var oldEnabled = EditorSettings.enterPlayModeOptionsEnabled;
            var oldOptions = EditorSettings.enterPlayModeOptions;
            var window = ShowGraph();
            try
            {
                foreach (var path in opened) EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
                var before = EditorSceneManager.GetSceneManagerSetup().Select(s => s.path).ToArray();
                var previous = AssetDatabase.LoadAssetAtPath<SceneAsset>(Paths.Plain);
                EditorSceneManager.playModeStartScene = previous;
                EditorSettings.enterPlayModeOptionsEnabled = true;
                EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload;
                var catalog = AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>(Paths.PreloadCatalog);
                window.UseCatalog(catalog);
                window.QueueTest("A");
                Assert.That(EditorSceneManager.playModeStartScene, Is.SameAs(catalog.testStartScene));
                yield return new EnterPlayMode(false);
                var panel = window.rootVisualElement.Q<GraphPanel>();
                yield return Until(() => panel?.Preview.Current == "A" &&
                    panel?.Document?.Scenes["B"].State.Preload?.State == ScenePreloadState.Held,
                    "test from a multi-scene edit session");
                Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(Paths.Bootstrap));
                Assert.That(EditorSceneManager.playModeStartScene, Is.SameAs(previous));
                yield return new ExitPlayMode();
                Assert.That(EditorSceneManager.GetSceneManagerSetup().Select(s => s.path), Is.EqualTo(before));
                Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(active));
                Assert.That(EditorSceneManager.playModeStartScene, Is.SameAs(previous));
            }
            finally
            {
                if (window) CloseGraph(window);
                EditorSceneManager.playModeStartScene = original;
                EditorSettings.enterPlayModeOptions = oldOptions;
                EditorSettings.enterPlayModeOptionsEnabled = oldEnabled;
                if (!EditorApplication.isPlaying)
                    foreach (var path in opened)
                    {
                        var scene = SceneManager.GetSceneByPath(path);
                        if (scene.isLoaded) EditorSceneManager.CloseScene(scene, true);
                    }
            }
        }

        [Test]
        public void TestBootstrapRestorationIsIdempotentAndDoesNotOverwriteALaterChoice()
        {
            var original = EditorSceneManager.playModeStartScene;
            var bootstrap = AssetDatabase.LoadAssetAtPath<SceneAsset>(Paths.Bootstrap);
            var another = AssetDatabase.LoadAssetAtPath<SceneAsset>(Paths.Plain);
            try
            {
                EditorSceneManager.playModeStartScene = null;
                TestStartScene.Apply(bootstrap);
                Assert.That(EditorSceneManager.playModeStartScene, Is.SameAs(bootstrap));
                TestStartScene.Restore();
                TestStartScene.Restore();
                Assert.That(EditorSceneManager.playModeStartScene, Is.Null);
                TestStartScene.Apply(bootstrap);
                EditorSceneManager.playModeStartScene = another;
                TestStartScene.Restore();
                Assert.That(EditorSceneManager.playModeStartScene, Is.SameAs(another));
            }
            finally
            {
                TestStartScene.Restore();
                EditorSceneManager.playModeStartScene = original;
            }
        }

        [UnityTest]
        public IEnumerator WindowReflectsPortDragMoveAndUndoOnTheSelectedAsset()
        {
            var window = ShowGraph();
            var asset = Object.Instantiate(AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>(Paths.GraphCatalog));
            try
            {
                var root = window.rootVisualElement;
                window.UseCatalog(asset);
                yield return Until(() => root.Q("scene/A") != null && root.Q<ObjectField>("catalog")?.value == asset,
                    "the chosen copy is visible");
                var graph = root.Q<GraphCanvas>();
                var panel = root.Q<GraphPanel>();
                if (root.panel == null) panel.Edit(true);
                else root.Q<ToolbarToggle>("edit").value = true;
                var from = graph.Q<Node>("scene/A").Q<Port>("out-preload");
                var to = graph.Q<Node>("scene/B").Q<Port>("in-preload");
                Assert.That(from, Is.Not.Null);
                Assert.That(graph.GetCompatiblePorts(from, null), Has.Member(to));
                Undo.IncrementCurrentGroup();
                if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null && root.panel != null)
                {
                    yield return Until(() => from.worldBound.width > 0 && to.worldBound.height > 0, "port layout");
                    for (int i = 0; i < 5; i++) yield return null;
                    var start = from.worldBound.center;
                    var end = to.worldBound.center;
                    Debug.Log($"USG-TEST native port drag {start} -> {end}");
                    yield return Drag(from, start, end);
                }
                else new SceneGraphAuthoring(asset).Connect("A", "B", SceneLink.Preload);
                Undo.FlushUndoRecordObjects();
                yield return Until(() => panel.Document.Edges.Any(e => e.Kind == Relation.Preload),
                    "creating a wire must update the open window");
                Assert.That(asset.Build()["A"].PreloadTargets.Single().Value, Is.EqualTo("B"));
                Assert.That(graph.edges.ToList().Count, Is.EqualTo(4));
                Undo.PerformUndo();
                yield return Until(() => panel.Document.Edges.All(e => e.Kind != Relation.Preload), "undid connector");
                Assert.That(asset.Build()["A"].PreloadTargets, Is.Empty);
                Assert.That(graph.edges.ToList().Count, Is.EqualTo(3));
                if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null || root.panel == null) yield break;

                var node = graph.Q<Node>("scene/A");
                for (int i = 0; i < 5; i++) yield return null;
                var point = node.titleContainer.worldBound.center;
                var before = node.worldBound.center;
                yield return Drag(node, point, point + new Vector2(74, 25));
                yield return Until(() => panel.Document.Scenes["A"].Layout.positioned, "moved position saved");
                var stored = panel.Document.Scenes["A"].Layout.position;
                Assert.That(node.worldBound.center.x, Is.GreaterThan(before.x + 25));
                Assert.That(node.GetPosition().position.x, Is.EqualTo(stored.x).Within(1));
                Debug.Log($"USG-TEST native node drag {before} -> {node.worldBound.center} saved={stored}");
            }
            finally
            {
                CloseGraph(window);
                Undo.ClearUndo(asset);
                Object.DestroyImmediate(asset);
            }
        }

        [UnityTest]
        public IEnumerator EditingAfterTheInitialLayoutFramesTheLargerNodesAndGroups()
        {
            var window = ShowGraph();
            try
            {
                if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null)
                    window.position = new Rect(10, 10, 1460, 850);
                window.UseCatalog(AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>(Paths.PreloadCatalog));
                var root = window.rootVisualElement;
                var canvas = root.Q<GraphCanvas>();
                yield return Until(() => canvas.Query<Group>().ToList().Count == 2, "grouped layout");
                for (int i = 0; i < 6; i++) yield return null;
                root.Q<GraphPanel>().Edit(true);
                Assert.That(canvas.Q<Port>("out-preload"), Is.Not.Null);
                if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null || root.panel == null) yield break;
                for (int i = 0; i < 8; i++) yield return null;
                foreach (var item in canvas.graphElements.ToList().Where(e => e is Node or Group))
                {
                    Assert.That(canvas.worldBound.Contains(item.worldBound.min), Is.True, $"{item} upper {item.worldBound}");
                    Assert.That(canvas.worldBound.Contains(item.worldBound.max), Is.True, $"{item} lower {item.worldBound}");
                }
                Debug.Log($"USG-TEST editor grouping scale={canvas.scale:P0}, all nodes and groups inside the viewport");
                var offset = new Vector3(50, 145, 0);
                canvas.UpdateViewTransform(offset, Vector3.one * .65f);
                window.position = new Rect(10, 10, 1280, 820);
                for (int i = 0; i < 6; ++i) yield return null;
                Assert.That(canvas.scale, Is.EqualTo(.65f).Within(.01f));
                Assert.That((canvas.contentViewContainer.resolvedStyle.translate - offset).magnitude, Is.LessThan(2));
            }
            finally { CloseGraph(window); }
        }

        private static IEnumerator Drag(VisualElement target, Vector2 start, Vector2 end)
        {
            var pointer = new Event { type = EventType.MouseDown, button = 0, clickCount = 1, mousePosition = start };
            using (var down = PointerDownEvent.GetPooled(pointer))
            {
                down.target = target;
                target.SendEvent(down);
            }
            yield return null;
            for (int i = 1; i <= 4; i++)
            {
                pointer.type = EventType.MouseDrag;
                pointer.mousePosition = Vector2.Lerp(start, end, i / 4f);
                using (var move = PointerMoveEvent.GetPooled(pointer))
                {
                    move.target = target;
                    target.SendEvent(move);
                }
                yield return null;
            }
            pointer.type = EventType.MouseUp;
            using var up = PointerUpEvent.GetPooled(pointer);
            up.target = target;
            target.SendEvent(up);
            yield return null;
        }
    }
}
