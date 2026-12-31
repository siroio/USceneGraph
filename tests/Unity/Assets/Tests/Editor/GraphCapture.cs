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

        /// <summary>描画中だけ Player Loop を進め、シーン変更がない EditMode でも UIDocument の更新を反映する。</summary>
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
                yield return Save(GraphDocument.Authoring(asset, entries), "scene/A", "edit", asset, startTest);
                yield return Save(graph, id, "docked-live");
                yield return Save(graph, id, "live-narrow");
                yield return Save(graph, id, "list-live");
                yield return Save(graph, id, "route");
                yield return Save(graph, id, "route-compact");
            }
            if (name == "navigation-edit")
            {
                yield return Save(null, id, "navigation-compact");
                yield return Save(null, id, "navigation-narrow");
            }
            if (name == "authoring")
            {
                yield return Save(graph, id, "list", catalog, startTest);
                yield return Save(graph, id, "list-compact", catalog, startTest);
                yield return Save(graph, id, "scene-narrow", catalog, startTest);
            }
            bool listing = name.StartsWith("list", StringComparison.Ordinal);
            bool narrow = name.EndsWith("-narrow", StringComparison.Ordinal);
            bool compact = narrow || name is "docked" or "docked-live" or "scene-hub" or "navigation-hub" or "empty-scene" or "empty-navigation"
                           || name.EndsWith("-compact", StringComparison.Ordinal);
            int width = narrow ? 480 : name == "navigation-compact" ? 660 : compact ? 840 : 1440;
            int height = narrow ? 760 : name is "workset-compact" or "navigation-compact" ? 440 : compact ? 540 : 820;
            // Scale only the offscreen panel. Logical dock widths and the
            // user's desktop and Editor preferences remain unchanged.
            var args = Environment.GetCommandLineArgs();
            int flag = Array.IndexOf(args, "-usgPanelScale");
            int percent = 100;
            if (flag >= 0 && (!int.TryParse(args.ElementAtOrDefault(flag + 1), out percent) ||
                percent is not (100 or 125 or 150 or 200)))
                Assert.Fail("Use -usgPanelScale 100, 125, 150 or 200.");
            var target = new RenderTexture(width * percent / 100, height * percent / 100, 24, RenderTextureFormat.ARGB32);
            var settings = ScriptableObject.CreateInstance<PanelSettings>();
            settings.targetTexture = target;
            settings.clearColor = true;
            settings.clearDepthStencil = true;
            settings.scaleMode = PanelScaleMode.ConstantPixelSize;
            settings.scale = percent / 100f;
            var go = new GameObject("Graph capture");
            go.SetActive(false);
            NavigationGraphWindow navigationWindow = null;
            var screen = new Texture2D(target.width, target.height, TextureFormat.RGB24, false);
            var folder = Path.GetFullPath(Path.Combine(Application.dataPath, "../../../artifacts/unity"));
            if (percent != 100) folder = Path.Combine(folder, "panel-" + percent);
            void Capture(string view)
            {
                var previous = RenderTexture.active;
                try
                {
                    RenderTexture.active = target;
                    screen.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
                    screen.Apply();
                }
                finally { RenderTexture.active = previous; }
                var pixels = screen.GetPixels32();
                Assert.That(pixels.Distinct().Take(129).Count(), Is.GreaterThan(128));
                Directory.CreateDirectory(folder);
                File.WriteAllBytes(Path.Combine(folder, "graph-" + view + ".png"), screen.EncodeToPNG());
                if (view is "navigation-sessions" or "navigation-session-name")
                {
                    var graphView = go.GetComponent<UIDocument>().rootVisualElement.Q<NavigationCanvas>();
                    CheckSessionTitles(graphView, pixels, screen.width, screen.height, settings.scale);
                }
            }

            var theme = ScriptableObject.CreateInstance<ThemeStyleSheet>();
            var font = Font.CreateDynamicFontFromOSFont(new[] { "Yu Gothic UI", "Hiragino Sans", "Noto Sans CJK JP", "Arial" }, 14);
            try
            {
                EditorApplication.update += EditorApplication.QueuePlayerLoopUpdate;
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
                Debug.Log($"USG-TEST {name} uses {skin}, font {font.name}, panel {percent}%");
                if (name == "empty-navigation")
                {
                    navigationWindow = ScriptableObject.CreateInstance<NavigationGraphWindow>();
                    navigationWindow.Use(null);
                    foreach (var element in navigationWindow.rootVisualElement.Children().ToArray()) root.Add(element);
                    for (int i = 0; i < 4; ++i) yield return null;
                    Assert.That(root.Q<Button>("new-catalog").worldBound.width, Is.GreaterThan(20));
                    Assert.That(root.Q<NavigationCanvas>(), Is.Null);
                    Capture(name);
                    yield break;
                }
                if (name.StartsWith("navigation-", StringComparison.Ordinal))
                {
                    navigationWindow = ScriptableObject.CreateInstance<NavigationGraphWindow>();
                    navigationWindow.Use(nested ? nested : AssetDatabase.LoadAssetAtPath<NavigationCatalogAsset>(Paths.Navigation));
                    foreach (var element in navigationWindow.rootVisualElement.Children().ToArray()) root.Add(element);
                    bool hierarchyUpdated = false;
                    void OnHierarchyChanged() => hierarchyUpdated = true;
                    EditorApplication.hierarchyChanged += OnHierarchyChanged;
                    try
                    {
                        yield return GraphWindowTests.Until(() => hierarchyUpdated && root.panel != null,
                            "Attach navigation graph after UIDocument hierarchy update");
                    }
                    finally { EditorApplication.hierarchyChanged -= OnHierarchyChanged; }
                    yield return CheckNavigationEditor(root, navigationWindow, id, name, compact, Capture);
                    yield break;
                }
                var panel = new GraphPanel(_ => { }, _ => { }, () => { });
                panel.StartTest = startTest;
                root.Add(panel);
                var canvas = panel.Q<GraphCanvas>();
                // GraphView.MiniMap uses Handles, which require an Editor panel. The
                // docked EditorWindow test covers the actual map and both zoom modes.
                canvas.ToggleMap(false);
                if (name == "empty-scene")
                {
                    panel.Mode(false, null);
                    panel.Display(null, true);
                    for (int i = 0; i < 5; ++i) yield return null;
                    Assert.That(panel.Q<Button>("new-catalog").worldBound.width, Is.GreaterThan(20));
                    Assert.That(panel.Q("view-options").resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
                    Assert.That(panel.Q<GraphCanvas>().worldBound.width, Is.GreaterThan(width - 10));
                    Capture(name);
                    panel.Mode(false, catalog);
                    panel.Display(graph, true);
                    for (int i = 0; i < 5; ++i) yield return null;
                    Assert.That(panel.Q<GraphInspector>().worldBound.width, Is.GreaterThan(250));
                    Assert.That(panel.Q("view-options").resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
                    yield break;
                }
                panel.Mode(graph.Sample != null, catalog ? catalog :
                    AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>(Paths.GraphCatalog));
                if (graph.Sample != null) panel.Hosts(new[] { graph.Sample.RuntimeId }, graph.Sample.RuntimeId);
                panel.Display(graph, true);
                if (name is "authoring" or "docked" or "scene-hub" or "scene-narrow" or "workset" or "workset-compact" or "list" or "list-compact") panel.Edit(true);
                if (name is "docked" or "scene-narrow") panel.Q<UnityEditor.UIElements.ToolbarToggle>("settings").value = true;
                panel.Select(id);
                // The Edit Mode hierarchy watcher may remount our temporary
                // UIDocument. GraphView clears selection on detach. Restore
                // the capture's current selection on that new panel only.
                if (!Application.isPlaying)
                    canvas.RegisterCallback<AttachToPanelEvent>(_ =>
                    {
                        canvas.Highlight(graph.Find(panel.SelectionId));
                        canvas.ScheduleFrame();
                    });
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
                    var labels = canvas.Q<Node>("scene/A").Query<Label>(className: "port-name").ToList();
                    Assert.That(labels.Select(l => l.text), Is.EquivalentTo(new[] { "Quest", "必須 Run" }));
                    foreach (var label in labels)
                        Assert.That(label.isElided, Is.False, $"Unreadable route port {label.text} at {label.worldBound.width}px");
                    Assert.That(panel.Q<Label>("aggregate-demand")?.text, Does.Contain("A → Terrain の Run"));
                    var scope = canvas.Q<Label>(className: "scope-path");
                    Assert.That(scope.text, Does.Contain("App"));
                    Assert.That(scope.isElided, Is.False);
                    var via = canvas.Q<Node>("scene/A").Q<Label>(className: "node-info");
                    Assert.That(via.text, Does.Contain("保持 2").And.Not.Contain("監視"));
                    Assert.That(via.tooltip, Does.Contain("監視 1"));
                    Assert.That(via.layout.height, Is.LessThan(24));
                    var status = canvas.Q<Node>("scene/Terrain").Q<Label>(className: "node-info");
                    Assert.That(status.layout.height, Is.LessThan(24), "Keep the retention count on one line");
                    var nodeWidth = canvas.Q<Node>("scene/A").style.width;
                    panel.Display(graph, false);
                    Assert.That(canvas.Q<Node>("scene/A").style.width, Is.EqualTo(nodeWidth),
                        "the next live sample must not replace the compact layout for one frame");
                    yield return null;
                }
                if (narrow) CheckStacked(root, canvas, panel.Q<GraphInspector>());
                if (name is "docked" or "scene-narrow" or "authoring" or "list" or "list-compact")
                {
                    var play = panel.Q<Button>("test-play");
                    Assert.That(play.enabledInHierarchy && root.worldBound.Contains(play.worldBound.center), "Test Play action");
                }
                var focus = listing ? panel.Q("scene-list") : panel.Q(id);
                if (name is "scene-hub" or "scene-labels" or "docked" or "docked-live" or "live-narrow")
                {
                    var selectedNode = canvas.Q<Node>(id);
                    Assert.That(panel.SelectionId, Is.EqualTo(id));
                    Assert.That(canvas.selection.Contains(selectedNode) && selectedNode.selected,
                        $"Graph selection and detail must agree for {name} ({panel.SelectionId} vs {canvas.selection.Count} selected nodes)");
                }
                Debug.Log($"USG-RENDER {name} {root.layout} {panel.layout} {focus.worldBound} zoom={canvas.scale:F2}");
                if (name is "preload" or "docked")
                {
                    var node = canvas.Q<Node>(id);
                    var title = node.titleContainer.Q<Label>().resolvedStyle.fontSize;
                    var port = node.Q<Port>().Q<Label>().resolvedStyle.fontSize;
                    Assert.That(title, Is.GreaterThanOrEqualTo(name == "docked" ? 14 : 16));
                    Assert.That(port, Is.GreaterThanOrEqualTo(name == "docked" ? 13 : 14));
                    Debug.Log($"USG-TEST type {name} title={title} port={port} zoom={canvas.scale:F2}");
                }
                if (name == "edit")
                {
                    var link = canvas.edges.ToList().Single(e => e.output.portName.Contains("Door"));
                    Assert.That(link.output.orientation, Is.EqualTo(Orientation.Vertical));
                    Assert.That(link.input.orientation, Is.EqualTo(Orientation.Vertical));
                    Assert.That(link.input.worldBound.yMax, Is.LessThanOrEqualTo(link.input.node.titleContainer.worldBound.yMin + 1));
                    Assert.That(link.output.worldBound.yMax, Is.LessThan(link.input.worldBound.yMin));
                }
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
                if (name == "list-compact")
                {
                    var paths = panel.Q<GraphTable>().Query<Label>().ToList();
                    Assert.That(paths.Any(l => l.tooltip == Paths.East && l.text == "…/East/Area.unity"));
                    Assert.That(paths.Any(l => l.tooltip == Paths.West && l.text == "…/West/Area.unity"));
                }
                if (name.StartsWith("workset"))
                {
                    var pane = panel.Q<WorksetView>();
                    Assert.That(pane.Q("workset-list").worldBound.height, Is.GreaterThan(130));
                    Assert.That(pane.Q<Label>(className: "workset-current").text, Does.Contain("Bootstrap"));
                    Assert.That(pane.Q<Button>("workset-test").enabledSelf, Is.True);
                    Assert.That(pane.Q("workset-restore").resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
                    Assert.That(pane.Q("workset-switch").worldBound.yMax, Is.LessThanOrEqualTo(root.worldBound.yMax));
                }
                if (activity != null)
                {
                    var list = panel.Q<ListView>(name + "-list");
                    Assert.That(list.worldBound.height, Is.GreaterThan(180));
                    Assert.That(list.Query<Button>().ToList().Any(b =>
                        b.text.Contains(name == "stack" ? "Confirm" : "利用可能")), Is.True);
                }
                if (graph.Sample != null)
                    Assert.That(panel.Q("hosts").resolvedStyle.display, Is.EqualTo(DisplayStyle.None), "Single host");
                if (graph.Issues.Count == 0)
                    Assert.That(panel.Q("issues").resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
                Capture(name);
                if (name == "docked") yield return CheckDockedEditor(panel, graph, Capture);
                if (name == "scene-labels") yield return CheckSceneNames(panel, canvas, Capture);
                if (name == "scene-hub")
                {
                    var inspector = panel.Q<GraphInspector>();
                    var list = inspector.Q<ListView>();
                    Assert.That(list.worldBound.height, Is.InRange(110, 150));
                    Assert.That(inspector.worldBound.Contains(inspector.Q<Button>("add-preload").worldBound.center));
                    list.ScrollToItem(list.itemsSource.Count - 1);
                    for (int i = 0; i < 5; i++) yield return null;
                    var remove = list.Q<Button>("remove-required-DebugOverlay");
                    Assert.That(list.worldBound.Contains(remove.worldBound.center));
                    yield return GraphWindowTests.Drag(remove, remove.worldBound.center, remove.worldBound.center);
                }
                if (name == "stack")
                {
                    var toggle = panel.Q<Toggle>("stack-history");
                    var list = panel.Q<ListView>("stack-list");
                    Assert.That(toggle.value, Is.False);
                    Assert.That(list.itemsSource.Count, Is.EqualTo(activity.Navigation.Entries.Count + activity.Navigation.Preloads.Count));
                    toggle.value = true;
                    for (int i = 0; i < 4; i++) yield return null;
                    Assert.That(list.Query<Label>().ToList().Any(label => label.text.Contains("Present")));
                    Capture("stack-history");
                    toggle.value = false;
                    for (int i = 0; i < 4; i++) yield return null;
                }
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
                    navigationWindow = ScriptableObject.CreateInstance<NavigationGraphWindow>();
                    yield return CheckNavigationRuntime(root, navigationWindow, activity, runtime, Capture);
                }
                if (name == "live") yield return PointerInteraction(panel);
                if (name == "scene-narrow")
                {
                    panel.Search("Area.unity");
                    panel.StepMatch(false);
                    for (int i = 0; i < 12; i++) yield return null;
                    var result = panel.Q<Label>("match-count");
                    Assert.That(result.text, Is.EqualTo("一致 2 / 2"));
                    Assert.IsFalse(result.isElided);
                    Assert.That(panel.Q("match-tools").resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
                    CheckTools(panel, "match-tools");
                    Capture("scene-search");
                }
                if (compact)
                {
                    if (!listing) Assert.That(canvas.scale, Is.GreaterThanOrEqualTo(.75f));
                    CheckTools(panel, "commands", "view-options", "navigation", "authoring");
                }
            }
            finally
            {
                EditorApplication.update -= EditorApplication.QueuePlayerLoopUpdate;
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

        private static IEnumerator CheckNavigationEditor(VisualElement root, NavigationGraphWindow navigationWindow,
            string id, string name, bool compact, Action<string> capture)
        {
            var editor = root.Q<NavigationCanvas>();
            bool LayoutReady() => editor.worldBound.width > 0 && editor.Q<Node>(id)?.worldBound.height > 0 &&
                editor.graphElements.ToList().OfType<Group>().All(group => group.containedElements.All(
                    member => member.worldBound.width > 0 && group.worldBound.Contains(member.worldBound.center)));
            double end = EditorApplication.timeSinceStartup + 10;
            while (!LayoutReady() && EditorApplication.timeSinceStartup < end) yield return null;
            if (!LayoutReady())
            {
                capture(name + "-layout-error");
                var boxes = editor.graphElements.ToList().OfType<Group>().Select(group =>
                    $"{group.title} {group.worldBound}: " + string.Join(", ", group.containedElements.Select(member =>
                        $"{member.userData} {member.worldBound}")));
                Assert.Fail($"Initial node and session layout in {name}, canvas {editor.worldBound}, " +
                    $"target {id} {editor.Q<Node>(id)?.worldBound}, " + string.Join(" | ", boxes));
            }
            Assert.That(editor.Writable);
            navigationWindow.ShowScreen(id);
            if (!compact) editor.UpdateViewTransform(Vector3.zero, Vector3.one);
            for (int i = 0; i < 8; i++) yield return null;
            if (name == "navigation-narrow") CheckStacked(root, editor, root.Q<NavigationDetails>());
            CheckTools(root, "graph-commands", "graph-actions");
            var selected = editor.Q<Node>(id);
            Assert.That(selected.selected && editor.selection.Contains(selected), Is.True, $"Show the selection in {name}");
            Assert.That(editor.worldBound.Contains(selected.worldBound.center), Is.True, selected.name);
            Assert.That(editor.scale, Is.GreaterThanOrEqualTo(.75f));
            Assert.That(selected.Q<IntegerField>().worldBound.width, Is.GreaterThanOrEqualTo(40));
            Assert.That(selected.worldBound.height, Is.LessThan(name == "navigation-hub" ? 216 : 170),
                "Do not let a hub grow with the number of routes");
            Debug.Log($"USG-TEST {name} selected={selected.worldBound} visible={editor.worldBound} " +
                $"details={root.Q<NavigationDetails>().worldBound} zoom={editor.scale:F2} priorities={selected.Query<IntegerField>().ToList().Count}");
            if (name == "navigation-sessions")
            {
                foreach (var group in editor.graphElements.ToList().OfType<Group>())
                {
                    var label = group.Q<Label>("titleLabel");
                    Debug.Log($"USG-TEST Session {group.userData} bounds={group.worldBound} title={label.text} rect={label.worldBound} visible={label.visible}");
                    Assert.That(label.text, Is.EqualTo(group.userData));
                    Assert.That(label.visible && label.worldBound.width > 0 && editor.worldBound.Contains(label.worldBound.min));
                }
            }
            if (name == "navigation-hub")
            {
                yield return CheckHub(root, editor, selected, capture);
                yield break;
            }
            Assert.That(root.Q<DropdownField>("tree-parent"), Is.Not.Null);
            Assert.That(root.Q<EnumField>("shortcut").worldBound.width, Is.GreaterThan(100));
            if (name == "navigation-session-name")
            {
                var group = (Group)selected.GetContainingScope();
                var field = root.Q<DropdownField>("session");
                var show = field.parent.Children().OfType<Button>().Single();
                var details = root.Q<NavigationDetails>();
                Assert.That(group.Q<Label>("titleLabel").isElided);
                Assert.That(group.worldBound.Overlaps(editor.Q<Node>("Battle").worldBound), Is.False);
                Assert.That(field.tooltip, Is.EqualTo(group.title));
                Assert.That(show.worldBound.width, Is.GreaterThan(28));
                Assert.That(show.worldBound.xMax, Is.LessThanOrEqualTo(details.worldBound.xMax));
                Assert.That(field.worldBound.xMax, Is.LessThanOrEqualTo(show.worldBound.xMin));
            }
            capture(name);
            if (name == "navigation-sessions") yield return CheckSessionResize(selected);
            if (name == "navigation-narrow")
            {
                var pane = root.Q("navigation-window");
                pane.style.width = 360;
                for (int i = 0; i < 6; ++i) yield return null;
                CheckTools(root, "graph-commands", "graph-actions");
                CheckStacked(root, editor, root.Q<NavigationDetails>());
                Assert.That(editor.worldBound.Contains(selected.worldBound.center), Is.True);
            }
            if (name == "navigation-edit")
            {
                root.Q<NavigationDetails>().Q<Foldout>("view-options").value = true;
                for (int i = 0; i < 4; ++i) yield return null;
                Assert.That(root.Q<TextField>("arguments").worldBound.height, Is.GreaterThan(16));
                capture("navigation-options");
            }
        }

        /// <summary>可視フラグが有効でも文字が欠けることがあるため、枠線を含まないタイトル領域の描画も確認する。</summary>
        private static void CheckSessionTitles(NavigationCanvas canvas, Color32[] image, int width, int height, float scale)
        {
            foreach (var group in canvas.graphElements.ToList().OfType<Group>())
            {
                Rect area = group.Q<Label>("titleLabel").worldBound;
                Assert.That(canvas.worldBound.Contains(area.min) && canvas.worldBound.Contains(area.max),
                    Is.True, $"Session title outside the canvas: {group.title}");
                int left = Mathf.CeilToInt(area.xMin * scale);
                int right = Mathf.FloorToInt(area.xMax * scale);
                int top = Mathf.CeilToInt(area.yMin * scale);
                int bottom = Mathf.FloorToInt(area.yMax * scale);
                int darkest = 255;
                int lightest = 0;
                for (int y = top; y < bottom; ++y)
                for (int x = left; x < right; ++x)
                {
                    Color32 pixel = image[(height - 1 - y) * width + x];
                    int value = (pixel.r + pixel.g + pixel.b) / 3;
                    darkest = Math.Min(darkest, value);
                    lightest = Math.Max(lightest, value);
                }
                Assert.That(lightest - darkest, Is.GreaterThan(24), $"Missing title pixels for {group.title} at {area}");
            }
        }

        /// <summary>子画面の内容が後から増減しても、外側のセッションまで枠を更新する。</summary>
        private static IEnumerator CheckSessionResize(Node screen)
        {
            var child = screen.GetContainingScope();
            var parent = child.GetContainingScope();
            float childHeight = child.worldBound.height;
            float parentHeight = parent.worldBound.height;
            var height = screen.style.minHeight;
            screen.style.minHeight = screen.layout.height + 144;
            yield return GraphWindowTests.Until(() => child.worldBound.height > childHeight + 100, "child session grew");
            yield return GraphWindowTests.Until(() => parent.worldBound.Contains(child.worldBound.max),
                "outer session covers the resized child");
            screen.style.minHeight = height;
            yield return GraphWindowTests.Until(() => Mathf.Abs(parent.worldBound.height - parentHeight) < 2,
                "outer session shrank back with its child");
            Debug.Log("USG-TEST Nested session bounds followed the resized screen and returned to their initial size");
            var label = child.Q<Label>("titleLabel");
            float width = child.worldBound.width;
            label.text = "SeasonalWorldEventPartyLobbyForReturningPlayersAndFriends";
            yield return GraphWindowTests.Until(() => label.isElided && child.worldBound.width <= width + 1,
                "a long session name must fit within the content width");
            label.text = (string)child.userData;
            yield return GraphWindowTests.Until(() => !label.isElided, "the short title is restored");
            Debug.Log("USG-TEST Long session title elided without expanding the group");
        }

        private static IEnumerator CheckNavigationRuntime(VisualElement root, NavigationGraphWindow navigationWindow,
            LiveGraph activity, SceneRuntime runtime, Action<string> capture)
        {
            // Reuse the actual window controls on this render target. No desktop capture is involved.
            var navigation = AssetDatabase.LoadAssetAtPath<NavigationCatalogAsset>(Paths.Navigation);
            navigationWindow.Use(navigation);
            foreach (var element in navigationWindow.rootVisualElement.Children().ToArray()) root.Add(element);
            var routes = root.Q<NavigationCanvas>();
            for (int i = 0; i < 3; i++) yield return null;
            navigationWindow.Track();
            routes.UpdateViewTransform(Vector3.zero, Vector3.one);
            var page = navigation.screens.Single(s => s.id == "Confirm");
            Assert.That(routes.Q<Label>("status-Confirm").text, Does.Contain("入力中"));
            Assert.That(NavigationTracking.Describe(activity.Navigation, runtime, page).State, Does.Contain("Quest"));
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
            capture("navigation");
            navigationWindow.ShowScreen("Battle");
            navigationWindow.Track();
            routes.UpdateViewTransform(Vector3.zero, Vector3.one);
            for (int i = 0; i < 6; i++) yield return null;
            var details = root.Q<NavigationDetails>();
            var status = details.Q<Label>("navigation-state");
            var holds = details.Q<Label>("navigation-owners");
            var trace = details.Q<Foldout>("navigation-trace");
            Assert.That(status.text, Does.Contain("要求元").And.Contain("Party → Battle").And.Contain("優先度 10"));
            Assert.That(holds.text, Does.Contain("B　保持中").And.Contain("Hold").And.Contain("依存元　A")
                .And.Contain("依存元　B").And.Contain("所有者　App/Navigation/Preload"));
            Assert.That(trace.value, Is.False);
            Assert.That(trace.contentContainer.Q<Label>().text, Does.Contain("スコープ #").And.Contain("取得 #"));
            Assert.That(status.visible && status.worldBound.height > 0 &&
                root.worldBound.Contains(status.worldBound.center));
            Assert.That(holds.visible && holds.worldBound.height > 0 &&
                root.worldBound.Contains(holds.worldBound.center));
            Assert.That(holds.text.IndexOf("B　保持中", StringComparison.Ordinal),
                Is.LessThan(holds.text.IndexOf("Terrain", StringComparison.Ordinal)), "Selected scene comes first");
            capture("navigation-preload");
            trace.value = true;
            details.Q<Foldout>("navigation-history").value = true;
            navigationWindow.Track();
            for (int i = 0; i < 4; i++) yield return null;
            Assert.That(trace.contentContainer.Q<Label>().worldBound.height, Is.GreaterThan(10));
            capture("navigation-trace");
            Debug.Log("USG-TEST GraphView shows Party to Battle preload edge, priority, scope and physical hold");
        }

        private static IEnumerator CheckSceneNames(GraphPanel panel, GraphCanvas canvas, Action<string> capture)
        {
            var destination = canvas.Q<Node>("scene/" + GraphInteractionTests.TerrainKey);
            var incoming = destination.Query<Port>().ToList().First(p => p.portName == GraphInteractionTests.SourceKey);
            Assert.That(incoming.tooltip, Does.Contain(GraphInteractionTests.SourceKey));
            Assert.That(incoming.Q<Label>().worldBound.xMax, Is.LessThanOrEqualTo(destination.worldBound.xMax));
            Assert.That(incoming.Q<Label>().isElided, "long source name on a port");
            Assert.That(incoming.Q<Label>().resolvedStyle.unityTextOverflowPosition, Is.EqualTo(TextOverflowPosition.Middle));
            Assert.That(destination.titleContainer.Q<Label>().resolvedStyle.unityTextOverflowPosition,
                Is.EqualTo(TextOverflowPosition.Middle));
            var output = destination.outputContainer.Q<Port>();
            Assert.That(output.worldBound.xMax, Is.LessThanOrEqualTo(destination.worldBound.xMax + 1));
            Assert.That(incoming.Q<Label>().worldBound.xMax, Is.LessThanOrEqualTo(output.Q<Label>().worldBound.xMin));
            Assert.That(output.Q<Label>().isElided, Is.False, "relation name stays visible");
            var inspector = panel.Q<GraphInspector>();
            Assert.That(inspector.Q<Label>("selection").text, Is.EqualTo(GraphInteractionTests.SourceKey));
            panel.Edit(true);
            for (int i = 0; i < 10; ++i) yield return null;
            var remove = inspector.Q<Button>("remove-required-" + GraphInteractionTests.TerrainKey);
            var targetButton = remove.parent.Q<Button>(className: "link-target");
            Assert.That(targetButton.worldBound.xMax, Is.LessThanOrEqualTo(remove.worldBound.xMin));
            Assert.That(inspector.worldBound.Contains(remove.worldBound.center));
            Assert.That(targetButton.tooltip, Does.Contain(GraphInteractionTests.TerrainKey));
            capture("scene-links");
        }

        private static IEnumerator CheckDockedEditor(GraphPanel panel, GraphDocument graph, Action<string> capture)
        {
            var inspector = panel.Q<GraphInspector>();
            var options = inspector.Q<Foldout>("scene-settings");
            Assert.That(options.value, Is.False);
            var scroll = inspector.Q<ScrollView>();
            Debug.Log($"USG-TEST measured docked body={scroll.contentContainer.worldBound.height} viewport={scroll.contentViewport.worldBound.height}");
            Assert.That(scroll.contentContainer.worldBound.height, Is.LessThanOrEqualTo(scroll.contentViewport.worldBound.height + 1),
                "main settings fit without scrolling at 840 x 540");
            Assert.That(inspector.Q<Button>("remove-preload-B").worldBound.yMax,
                Is.LessThan(inspector.worldBound.yMax));
            options.value = true;
            panel.Display(graph, false);
            for (int i = 0; i < 6; i++) yield return null;
            Assert.That(inspector.Q<Foldout>("scene-settings").value);
            Assert.That(inspector.Q<TextField>("key").worldBound.height, Is.GreaterThan(16));
            capture("docked-settings");
            yield return ResizeSelection(panel, inspector);
        }

        private static IEnumerator CheckHub(VisualElement root, NavigationCanvas canvas, Node home, Action<string> capture)
        {
            var id = NavigationAuthoringTests.LongScreen;
            var toggle = home.Q<Toggle>("preload-" + id);
            Assert.That(toggle.labelElement.tooltip, Does.Contain(id));
            Assert.That(home.worldBound.Contains(toggle.worldBound.max), "preload stays inside the node");
            Assert.That(toggle.labelElement.isElided, "show the accessible tooltip for long IDs");
            var check = toggle.Q(className: Toggle.checkmarkUssClassName);
            var first = home.Q<Toggle>("preload-Party").Q(className: Toggle.checkmarkUssClassName);
            Assert.That(check.worldBound.center.x, Is.EqualTo(first.worldBound.center.x).Within(1),
                "long IDs must not displace the checkbox");
            Assert.That(toggle.labelElement.worldBound.xMax, Is.LessThanOrEqualTo(check.worldBound.xMin));
            Assert.That(check.worldBound.xMax, Is.LessThan(home.Q<IntegerField>("priority-" + id).worldBound.xMin));
            Assert.That(canvas.Q<Node>(id).titleContainer.Q<Label>().tooltip, Does.StartWith(id));
            var visible = root.Q<UnityEditor.UIElements.ToolbarToggle>("show-details");
            visible.value = false;
            for (int i = 0; i < 5; i++) yield return null;
            var all = home.Q<Button>("show-routes");
            yield return GraphWindowTests.Drag(all, all.worldBound.center, all.worldBound.center);
            for (int i = 0; i < 5; i++) yield return null;
            Assert.That(visible.value, Is.True);
            var group = root.Q<NavigationDetails>().Q<Foldout>("routes");
            Assert.That(group.value, Is.True);
            var list = group.Q<ListView>();
            Assert.That(list.itemsSource.Count, Is.EqualTo(9));
            Assert.That(list.worldBound.height, Is.InRange(110, 150));
            Assert.That(root.worldBound.Contains(list.worldBound.max));
            list.ScrollToItem(8);
            for (int i = 0; i < 5; i++) yield return null;
            var last = list.Query<Button>().ToList().Single(b => b.text.Contains("Shop7"));
            Assert.That(list.worldBound.Contains(last.worldBound.center));
            capture("navigation-hub");
            yield return GraphWindowTests.Drag(last, last.worldBound.center, last.worldBound.center);
            Assert.That(((Edge)canvas.selection.Single()).input.node.name, Is.EqualTo("Shop7"));
            Assert.That(toggle.value, Is.False);
            yield return GraphWindowTests.Drag(check, check.worldBound.center, check.worldBound.center);
            Assert.That(toggle.value, Is.True, "click the visible checkbox");
            Assert.That(home.Q<IntegerField>("priority-" + id).style.visibility.value, Is.EqualTo(Visibility.Visible));
        }

        private static IEnumerator ResizeSelection(GraphPanel panel, GraphInspector inspector)
        {
            var split = panel.Q<TwoPaneSplitView>();
            var details = panel.Q<UnityEditor.UIElements.ToolbarToggle>("details");
            var settings = inspector.Q<Foldout>("scene-settings");
            // Resize the existing element tree, including a round trip with
            // details hidden. A new panel at each size misses lost state.
            foreach (int width in new[] { 800, 799, 640, 360, 480, 840, 640, 840 })
            {
                panel.style.width = width;
                for (int i = 0; i < 6; ++i) yield return null;
                Assert.That(split.orientation, Is.EqualTo(width < 800
                    ? TwoPaneSplitViewOrientation.Vertical : TwoPaneSplitViewOrientation.Horizontal));
                Assert.That(panel.SelectionId, Is.EqualTo("scene/A"));
                Assert.That(inspector.Q<Foldout>("scene-settings"), Is.SameAs(settings));
                Assert.That(settings.value);
                var canvas = panel.Q<GraphCanvas>();
                Assert.That(canvas.worldBound.xMax, Is.LessThanOrEqualTo(width + 1));
                CheckTools(panel, "commands", "view-options", "navigation", "authoring");
                if (details.value)
                {
                    Assert.That(inspector.worldBound.width, Is.GreaterThan(260));
                    Assert.That(inspector.worldBound.height, Is.GreaterThan(140));
                    Assert.That(inspector.worldBound.xMax, Is.LessThanOrEqualTo(width + 1));
                    Assert.That(inspector.worldBound.yMax, Is.LessThanOrEqualTo(panel.worldBound.yMax + 1));
                }
                else
                {
                    Assert.That(canvas.worldBound.width, Is.GreaterThan(width - 5));
                    Assert.That(canvas.worldBound.height, Is.GreaterThan(300));
                }
                if (width == 480 || !details.value) details.value = !details.value;
            }
            panel.style.width = StyleKeyword.Null;
        }

        private static void CheckStacked(VisualElement root, VisualElement graph, VisualElement details)
        {
            var split = root.Q<TwoPaneSplitView>();
            Assert.That(split.orientation, Is.EqualTo(TwoPaneSplitViewOrientation.Vertical));
            Assert.That(graph.worldBound.yMax, Is.LessThanOrEqualTo(details.worldBound.yMin + 1));
            Assert.That(graph.worldBound.height, Is.GreaterThan(180));
            Assert.That(details.worldBound.height, Is.GreaterThan(200));
            Assert.That(details.worldBound.xMax, Is.LessThanOrEqualTo(root.worldBound.xMax + 1));
            Assert.That(details.worldBound.yMax, Is.LessThanOrEqualTo(root.worldBound.yMax + 1));
        }

        internal static void CheckTools(VisualElement root, params string[] names)
        {
            foreach (var toolbar in names)
            {
                var bar = root.Q(toolbar);
                if (bar.resolvedStyle.display == DisplayStyle.None) continue;
                foreach (var item in bar.Children().Where(e => e.resolvedStyle.display == DisplayStyle.Flex))
                {
                    Assert.That(item.worldBound.xMin, Is.GreaterThanOrEqualTo(bar.worldBound.xMin - 1),
                        $"control {item.name} before {toolbar}");
                    Assert.That(item.worldBound.xMax, Is.LessThanOrEqualTo(bar.worldBound.xMax + 1),
                        $"control {item.name} outside {toolbar}");
                    Assert.That(item.worldBound.yMax, Is.LessThanOrEqualTo(bar.worldBound.yMax + 1),
                        $"control {item.name} below {toolbar}");
                    if (item is TextElement text && !string.IsNullOrEmpty(text.text) && item.name != "current")
                        Assert.That(text.isElided, Is.False, $"truncated {text.text} in {toolbar}");
                    if (item is UnityEditor.UIElements.ToolbarSearchField field)
                    {
                        var glyphs = field.Q<TextField>().Q<TextElement>();
                        Assert.That(glyphs.contentRect.height, Is.GreaterThanOrEqualTo(glyphs.resolvedStyle.fontSize + 2),
                            $"Search text has insufficient space for descenders in {toolbar}");
                    }
                }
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
