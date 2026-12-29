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
        internal static bool Requested => Application.isBatchMode &&
            Environment.GetCommandLineArgs().Contains("-usgCaptureGraphs");

        // Neither a GPU nor batch mode grants permission to create desktop windows.
        internal static bool NativeWindows => Requested && TestDesktop.IsolatedRun() &&
            SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null;

        internal static IEnumerator Save(GraphDocument graph, string id, string name, SceneCatalogAsset catalog = null,
            Action<string> startTest = null, LiveGraph activity = null, SceneRuntime runtime = null,
            NavigationCatalogAsset nested = null)
        {
            if (!Requested) yield break;
            Assert.That(SystemInfo.graphicsDeviceType, Is.Not.EqualTo(GraphicsDeviceType.Null));
            if (name == "live")
            {
                var asset = AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>(Paths.GraphCatalog);
                var reader = new SceneIndex();
                var entries = asset.scenes.ToDictionary(e => e.assetPath, e => reader.Cached(e.assetPath)
                    ?? graph.Scenes[e.key].Index);
                yield return Save(GraphDocument.Authoring(asset, entries), "scene/A", "edit");
                yield return Save(graph, id, "docked-live");
                yield return Save(graph, id, "list-live");
                yield return Save(graph, id, "route");
                yield return Save(graph, id, "route-compact");
            }
            if (name == "authoring")
            {
                yield return Save(graph, id, "list", catalog);
                yield return Save(graph, id, "list-compact", catalog);
            }
            bool listing = name.StartsWith("list", StringComparison.Ordinal);
            bool compact = name is "docked" or "docked-live" || name.EndsWith("-compact", StringComparison.Ordinal);
            int width = compact ? 840 : 1440, height = name == "workset-compact" ? 440 : compact ? 540 : 820;
            var target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
            var settings = ScriptableObject.CreateInstance<PanelSettings>();
            settings.targetTexture = target;
            settings.clearColor = true;
            settings.clearDepthStencil = true;
            settings.scaleMode = PanelScaleMode.ConstantPixelSize;
            var go = new GameObject("Graph capture");
            go.SetActive(false);
            NavigationGraphWindow navigationWindow = null;
            var screen = new Texture2D(width, height, TextureFormat.RGB24, false);
            var folder = Path.GetFullPath(Path.Combine(Application.dataPath, "../../../artifacts/unity"));
            void Capture(string view)
            {
                var previous = RenderTexture.active;
                try
                {
                    RenderTexture.active = target;
                    screen.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                    screen.Apply();
                }
                finally { RenderTexture.active = previous; }
                Assert.That(screen.GetPixels32().Distinct().Take(129).Count(), Is.GreaterThan(128));
                Directory.CreateDirectory(folder);
                File.WriteAllBytes(Path.Combine(folder, "graph-" + view + ".png"), screen.EncodeToPNG());
            }

            var theme = ScriptableObject.CreateInstance<ThemeStyleSheet>();
            var font = Font.CreateDynamicFontFromOSFont(new[] { "Yu Gothic UI", "Hiragino Sans", "Noto Sans CJK JP", "Arial" }, 14);
            try
            {
                settings.themeStyleSheet = theme;
                var document = go.AddComponent<UIDocument>();
                document.panelSettings = settings;
                go.SetActive(true);
                var root = document.rootVisualElement;
                // A filtered batch run may not have opened an Editor panel yet. Resolve
                // Unity's actual skin explicitly so split views have their normal geometry.
                var skin = EditorGUIUtility.isProSkin ? "DefaultCommonDark" : "DefaultCommonLight";
                var common = EditorGUIUtility.Load($"StyleSheets/Generated/{skin}.uss.asset") as StyleSheet;
                if (!common) common = Resources.FindObjectsOfTypeAll<StyleSheet>().FirstOrDefault(s => s.name == skin);
                Assert.That(common, Is.Not.Null, "Missing built-in Editor style sheet " + skin);
                root.styleSheets.Add(common);
                root.style.unityFont = font;
                root.style.unityFontDefinition = new StyleFontDefinition(FontDefinition.FromFont(font));
                root.style.fontSize = 13;
                Debug.Log($"USG-TEST {name} uses {skin}, font {font.name}");
                if (name is "navigation-edit" or "navigation-sessions")
                {
                    navigationWindow = ScriptableObject.CreateInstance<NavigationGraphWindow>();
                    navigationWindow.Use(nested ? nested : AssetDatabase.LoadAssetAtPath<NavigationCatalogAsset>(Paths.Navigation));
                    foreach (var element in navigationWindow.rootVisualElement.Children().ToArray()) root.Add(element);
                    for (int i = 0; i < 4; i++) yield return null;
                    var editor = root.Q<NavigationCanvas>();
                    Assert.That(editor.Writable);
                    navigationWindow.ShowScreen(id);
                    editor.UpdateViewTransform(Vector3.zero, Vector3.one);
                    for (int i = 0; i < 8; i++) yield return null;
                    if (nested)
                    {
                        foreach (var group in editor.graphElements.ToList().OfType<Group>())
                        {
                            var label = group.Q<Label>("titleLabel");
                            Debug.Log($"USG-TEST Session {group.userData} bounds={group.worldBound} title={label.text} rect={label.worldBound} visible={label.visible}");
                            Assert.That(label.text, Is.EqualTo(group.userData));
                            Assert.That(label.visible && label.worldBound.width > 0 && editor.worldBound.Contains(label.worldBound.min));
                        }
                    }
                    Assert.That(root.Q<DropdownField>("tree-parent"), Is.Not.Null);
                    Assert.That(root.Q<EnumField>("shortcut").worldBound.width, Is.GreaterThan(100));
                    Capture(name);
                    yield break;
                }
                var panel = new GraphPanel(_ => { }, _ => { }, () => { });
                panel.StartTest = startTest;
                root.Add(panel);
                panel.Mode(graph.Sample != null, catalog ? catalog :
                    AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>(Paths.GraphCatalog));
                if (graph.Sample != null) panel.Hosts(new[] { graph.Sample.RuntimeId }, graph.Sample.RuntimeId);
                panel.Display(graph, true);
                if (name is "authoring" or "docked" or "workset" or "workset-compact" or "list" or "list-compact") panel.Edit(true);
                if (name == "docked") panel.Q<UnityEditor.UIElements.ToolbarToggle>("settings").value = true;
                panel.Select(id);
                if (activity != null)
                {
                    panel.ShowActivities(activity.Navigation, activity.World);
                    var page = panel.Q<Tab>(name + "-tab");
                    panel.Q<TabView>("detail-tabs").activeTab = page;
                    panel.SetView(GraphArea.Owners);
                }
                if (listing)
                {
                    panel.Browse(true);
                    if (compact) panel.Search("Area.unity");
                }
                if (name is "route" or "route-compact")
                    panel.TraceReason(graph.Scenes["Terrain"].Reasons.Single(r => r.Origin.Key == "Quest"));
                if (name is "owners" or "origin") panel.SetView(GraphArea.Owners);
                if (name == "origin") panel.Navigate(graph.Scopes.Values.Single(s => s.Key == "Quest").Id);
                if (name is "workset" or "workset-compact")
                    panel.ShowWorkset(AssetDatabase.LoadAssetAtPath<SceneWorkset>(Paths.WorldWorkset));
                var canvas = panel.Q<GraphCanvas>();
                // GraphView.MiniMap uses Handles, which require an Editor panel. The
                // docked EditorWindow test covers the actual map and both zoom modes.
                canvas.ToggleMap(false);
                double timeout = EditorApplication.timeSinceStartup + 2;
                bool AllVisible() => listing ? panel.Q<GraphTable>().worldBound.width > 0 :
                    canvas.worldBound.width > 0 && canvas.graphElements.ToList()
                    .Where(e => !compact || name == "route-compact" || e.name == id)
                    .Where(e => e is Node or Group)
                    .All(n => canvas.worldBound.Contains(n.worldBound.min) && canvas.worldBound.Contains(n.worldBound.max));
                while (!AllVisible() && EditorApplication.timeSinceStartup < timeout) yield return null;
                for (int i = 0; i < 5; ++i) yield return null;
                if (!AllVisible())
                {
                    var bounds = canvas.graphElements.ToList().Where(e => e is Node or Group)
                        .Select(e => $"{e.name} {e.worldBound}");
                    Assert.Fail($"Initial {name} frame {canvas.worldBound}, scale {canvas.scale} did not fit: " +
                        string.Join(", ", bounds));
                }
                if (name is "route" or "route-compact")
                {
                    Assert.That(canvas.scale, Is.GreaterThanOrEqualTo(.75f));
                    Assert.That(canvas.edges.ToList().All(edge =>
                        edge.output.worldBound.xMax <= edge.input.worldBound.xMin), "wires run forward between nodes");
                    Assert.That(panel.Query<Label>(className: "reason-path").ToList().Count, Is.EqualTo(1));
                    Assert.That(panel.Q<Label>("aggregate-demand")?.text, Does.Contain("A → Terrain の Run"));
                    var nodeWidth = canvas.Q<Node>("scene/A").style.width;
                    panel.Display(graph, false);
                    Assert.That(canvas.Q<Node>("scene/A").style.width, Is.EqualTo(nodeWidth),
                        "the next live sample must not replace the compact layout for one frame");
                    yield return null;
                }
                var focus = listing ? panel.Q("scene-list") : panel.Q(id);
                Debug.Log($"USG-RENDER {name} {root.layout} {panel.layout} {focus.worldBound}");
                if (listing)
                {
                    var list = panel.Q<GraphTable>();
                    Assert.That(list.worldBound.height, Is.GreaterThan(220));
                    Assert.That(list.Query<Label>().ToList().Any(l => l.text == "B"), "list rendered actual cells");
                    Assert.That(list.itemsSource.Count, Is.EqualTo(compact ? 2 : graph.Nodes.Count()));
                    if (name == "list-live")
                    {
                        var text = list.Query<Label>().ToList().Select(l => l.text).ToList();
                        Assert.That(text, Does.Contain("← A, B").Or.Contain("← B, A"));
                        Assert.That(text, Does.Contain("→ A"));
                        Assert.That(text.Any(t => t != null && t.Contains("App/World") && t.Contains("App/Quest")));
                    }
                }
                if (name.StartsWith("workset"))
                {
                    var pane = panel.Q<WorksetView>();
                    Assert.That(pane.Q("workset-list").worldBound.height, Is.GreaterThan(130));
                    Assert.That(pane.Q<Label>(className: "workset-current").text, Does.Contain("Bootstrap"));
                    Assert.That(pane.Q<Button>("workset-test").enabledSelf, Is.True);
                    Assert.That(pane.Q("workset-restore").worldBound.yMax, Is.LessThanOrEqualTo(root.worldBound.yMax));
                }
                if (activity != null)
                {
                    var list = panel.Q<ListView>(name + "-list");
                    Assert.That(list.worldBound.height, Is.GreaterThan(180));
                    Assert.That(list.Query<Button>().ToList().Any(b =>
                        b.text.Contains(name == "stack" ? "Confirm" : "利用可能")), Is.True);
                }
                Capture(name);
                if (activity != null)
                {
                    var button = panel.Q<ListView>(name + "-list").Query<Button>().ToList()
                        .First(b => b.text.Contains(name == "stack" ? "Confirm" : "利用可能"));
                    // Confirm has no scene claims of its own. The row must lead to the quest that owns the modal.
                    var expected = name == "stack" ? "scope/" + activity.Navigation.Entries.Single(e => e.HasInput).OwnerScopeId : "scene/B";
                    Assert.That(graph.Find(expected).Key, Is.EqualTo(name == "stack" ? "Quest" : "B"));
                    var center = button.worldBound.center;
                    yield return GraphWindowTests.Drag(button, center, center);
                    Assert.That(panel.SelectionId, Is.EqualTo(expected));
                    Assert.That(panel.Q<TabView>("detail-tabs").activeTab.label, Is.EqualTo("選択シーン"));
                    Debug.Log($"USG-TEST {name} row opened {expected}");
                }
                if (name == "stack")
                {
                    root.Clear();
                    var navigation = AssetDatabase.LoadAssetAtPath<NavigationCatalogAsset>(Paths.Navigation);
                    // Reuse the actual window controls on this render target. No desktop capture is involved.
                    navigationWindow = ScriptableObject.CreateInstance<NavigationGraphWindow>();
                    navigationWindow.Use(navigation);
                    foreach (var element in navigationWindow.rootVisualElement.Children().ToArray()) root.Add(element);
                    var routes = root.Q<NavigationCanvas>();
                    for (int i = 0; i < 3; i++) yield return null;
                    navigationWindow.Track();
                    routes.UpdateViewTransform(Vector3.zero, Vector3.one);
                    var page = navigation.screens.Single(s => s.id == "Confirm");
                    Assert.That(routes.Q<Label>("status-Confirm").text, Does.Contain("入力中"));
                    Assert.That(NavigationTracking.Describe(activity.Navigation, runtime, page), Does.Contain("Quest"));
                    routes.SelectScreen("Confirm");
                    for (int i = 0; i < 6; i++) yield return null;
                    Assert.That(routes.nodes.ToList().Count, Is.EqualTo(4));
                    Assert.That(routes.edges.ToList().Count, Is.EqualTo(2));
                    Assert.That(routes.graphElements.ToList().OfType<Group>().Count(), Is.EqualTo(1));
                    foreach (var node in routes.nodes.ToList())
                    {
                        Assert.That(node.worldBound.height, Is.GreaterThan(80), node.name);
                        Assert.That(routes.worldBound.Contains(node.worldBound.max), Is.True, node.name);
                    }
                    Capture("navigation");
                    navigationWindow.ShowScreen("Battle");
                    navigationWindow.Track();
                    routes.UpdateViewTransform(Vector3.zero, Vector3.one);
                    for (int i = 0; i < 6; i++) yield return null;
                    var status = root.Q<NavigationDetails>().Query<Label>().ToList()
                        .Single(label => label.text.Contains("要求元"));
                    Assert.That(status.text, Does.Contain("Party → Battle").And.Contain("優先度 10")
                        .And.Contain("スコープ #").And.Contain("B　Held").And.Contain("依存元　A")
                        .And.Contain("依存元　B").And.Contain("所有者　App/Navigation/Preload").And.Contain("取得 #"));
                    Assert.That(status.visible && status.worldBound.height > 0 &&
                        root.worldBound.Contains(status.worldBound.center));
                    Capture("navigation-preload");
                    Debug.Log("USG-TEST GraphView shows Party to Battle preload edge, priority, scope and physical hold");
                }
                if (name == "live") yield return PointerInteraction(panel);
                if (compact)
                {
                    if (!listing) Assert.That(canvas.scale, Is.GreaterThanOrEqualTo(.75f));
                    foreach (var toolbar in new[] { "commands", "view-options", "navigation", "authoring" })
                    {
                        var bar = panel.Q(toolbar);
                        if (bar.resolvedStyle.display == DisplayStyle.None) continue;
                        foreach (var item in bar.Children().Where(e => e.resolvedStyle.display == DisplayStyle.Flex))
                        {
                            Assert.That(item.worldBound.xMax, Is.LessThanOrEqualTo(bar.worldBound.xMax + 1),
                                $"control {item.name} outside {toolbar}");
                            Assert.That(item.worldBound.yMax, Is.LessThanOrEqualTo(bar.worldBound.yMax + 1),
                                $"control {item.name} below {toolbar}");
                        }
                    }
                }
            }
            finally
            {
                if (navigationWindow != null) Object.DestroyImmediate(navigationWindow);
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
