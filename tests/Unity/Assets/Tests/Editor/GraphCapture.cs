using System;
using System.Collections;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Experimental.GraphView;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;
using USceneGraph.Unity;
using USceneGraph.Unity.Editor;
using USceneGraph.Fixtures;
using Object = UnityEngine.Object;

namespace USceneGraph.Tests
{
    // Optional visual regression record. Only draw this graph into the render target.
    internal static class GraphCapture
    {
        internal static IEnumerator Save(GraphDocument graph, string id, string name, SceneCatalogAsset catalog = null)
        {
            if (!Environment.GetCommandLineArgs().Contains("-usgCaptureGraphs")) yield break;
            Assert.That(SystemInfo.graphicsDeviceType, Is.Not.EqualTo(GraphicsDeviceType.Null));
            if (name == "live")
            {
                var asset = AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>(Paths.GraphCatalog);
                var reader = new SceneIndex();
                var entries = asset.scenes.ToDictionary(e => e.assetPath, e => reader.Cached(e.assetPath)
                    ?? graph.Scenes[e.key].Index);
                yield return Save(GraphDocument.Authoring(asset, entries), "scene/A", "edit");
            }
            const int width = 1440, height = 820;
            var target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
            var settings = ScriptableObject.CreateInstance<PanelSettings>();
            settings.targetTexture = target;
            settings.clearColor = true;
            settings.clearDepthStencil = true;
            settings.scaleMode = PanelScaleMode.ConstantPixelSize;
            var go = new GameObject("Graph capture");
            go.SetActive(false);
            var screen = new Texture2D(width, height, TextureFormat.RGB24, false);
            var theme = ScriptableObject.CreateInstance<ThemeStyleSheet>();
            var font = Font.CreateDynamicFontFromOSFont(new[] { "Yu Gothic UI", "Hiragino Sans", "Noto Sans CJK JP", "Arial" }, 14);
            try
            {
                settings.themeStyleSheet = theme;
                var document = go.AddComponent<UIDocument>();
                document.panelSettings = settings;
                go.SetActive(true);
                var root = document.rootVisualElement;
                var common = Resources.FindObjectsOfTypeAll<StyleSheet>().FirstOrDefault(s =>
                    s.name.StartsWith("DefaultCommon", StringComparison.Ordinal));
                if (common) root.styleSheets.Add(common);
                root.style.unityFont = font;
                root.style.fontSize = 13;
                var panel = new GraphPanel(_ => { }, _ => { }, () => { });
                root.Add(panel);
                panel.Mode(graph.Sample != null, catalog ? catalog :
                    AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>(Paths.GraphCatalog));
                if (graph.Sample != null) panel.Hosts(new[] { graph.Sample.RuntimeId }, graph.Sample.RuntimeId);
                panel.Display(graph, true);
                if (name == "authoring") panel.Edit(true);
                panel.Select(id);
                var canvas = panel.Q<GraphView>();
                double timeout = EditorApplication.timeSinceStartup + 2;
                bool AllVisible() => canvas.worldBound.width > 0 && canvas.graphElements.ToList()
                    .Where(e => e is Node or Group)
                    .All(n => canvas.worldBound.Contains(n.worldBound.min) && canvas.worldBound.Contains(n.worldBound.max));
                while (!AllVisible() && EditorApplication.timeSinceStartup < timeout) yield return null;
                for (int i = 0; i < 5; ++i) yield return null;
                Assert.That(AllVisible(), Is.True, "GraphView must frame every node and group on first layout");
                Debug.Log($"USG-RENDER {name} {root.layout} {panel.layout} {panel.Q(id).worldBound}");
                var restore = RenderTexture.active;
                try
                {
                    RenderTexture.active = target;
                    screen.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                    screen.Apply();
                }
                finally { RenderTexture.active = restore; }
                var folder = Path.GetFullPath(Path.Combine(Application.dataPath, "../../../artifacts/unity"));
                Directory.CreateDirectory(folder);
                File.WriteAllBytes(Path.Combine(folder, "graph-" + name + ".png"), screen.EncodeToPNG());
                Assert.That(screen.GetPixels32().Distinct().Take(129).Count(), Is.GreaterThan(128));
                if (name == "live") yield return PointerInteraction(panel);
            }
            finally
            {
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(settings);
                Object.DestroyImmediate(theme);
                Object.DestroyImmediate(font);
                Object.DestroyImmediate(screen);
                target.Release();
                Object.DestroyImmediate(target);
            }
        }

        private static IEnumerator PointerInteraction(GraphPanel panel)
        {
            var canvas = panel.Q<GraphCanvas>();
            var node = canvas.Q("scene/B");
            var start = node.worldBound.center;
            Assert.That(canvas.worldBound.Contains(start), Is.True);
            var pointer = new Event { type = EventType.MouseDown, button = 0, clickCount = 1, mousePosition = start };
            void Down()
            {
                pointer.type = EventType.MouseDown;
                using var down = PointerDownEvent.GetPooled(pointer);
                down.target = node;
                node.SendEvent(down);
            }
            void Up()
            {
                pointer.type = EventType.MouseUp;
                using var up = PointerUpEvent.GetPooled(pointer);
                up.target = canvas;
                canvas.SendEvent(up);
            }
            Down();
            Up();
            yield return null;
            Assert.That(panel.Q<Label>("selection").text, Is.EqualTo("B"));
            Down();
            pointer.type = EventType.MouseDrag;
            pointer.mousePosition = start + new Vector2(45, -15);
            using (var move = PointerMoveEvent.GetPooled(pointer))
            {
                move.target = canvas;
                canvas.SendEvent(move);
            }
            Up();
            yield return null;
            yield return null;
            Assert.That(node.worldBound.center.x, Is.EqualTo(start.x + 45).Within(2));
            canvas.Arrange();
            yield return null;
            yield return null;
            Assert.That(node.worldBound.center.x, Is.EqualTo(start.x).Within(2));
        }
    }
}
