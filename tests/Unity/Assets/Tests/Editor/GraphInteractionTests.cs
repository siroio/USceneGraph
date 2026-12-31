using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Experimental.GraphView;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using USceneGraph.Fixtures;
using USceneGraph.Unity;
using USceneGraph.Unity.Editor;
using Object = UnityEngine.Object;

namespace USceneGraph.Tests
{
    public sealed class GraphInteractionTests
    {
        private SceneCatalogAsset _asset;
        private GraphPanel _panel;
        private GraphCanvas _canvas;
        private Dictionary<string, IndexedScene> _index;

        [SetUp]
        public void Create()
        {
            _asset = Object.Instantiate(AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>(Paths.GraphCatalog));
            _panel = new GraphPanel(_ => { }, _ => { }, () => { });
            _panel.Mode(false, _asset);
            _index = new Dictionary<string, IndexedScene> { [Paths.East] = new SceneIndex().Read(Paths.East) };
            Refresh();
            _canvas = _panel.Q<GraphCanvas>();
        }

        private void Refresh() => _panel.Display(GraphDocument.Authoring(_asset, _index), false);
        private Node Node(string id) => _canvas.Q<Node>("scene/" + id);

        [Test]
        public void SearchCyclesOnlyThroughMatchesAndKeepsTheQuery()
        {
            _panel.Search("Area.unity");
            string first = _panel.SelectionId;
            var wire = _canvas.edges.ToList().First();
            Assert.That(_panel.Q("match-tools").style.display.value, Is.EqualTo(DisplayStyle.Flex));
            _panel.StepMatch(true);
            Assert.That(_canvas.edges.ToList(), Does.Contain(wire), "Changing selection should reuse the current edges");
            Assert.That(_panel.Q<Label>("match-count").text, Is.EqualTo("一致 2 / 2"));
            Assert.That(_panel.SelectionId, Is.Not.EqualTo(first));
            Assert.That(new[] { "scene/A", "scene/B" }, Does.Contain(_panel.SelectionId));
            Assert.That(_panel.Q<ToolbarSearchField>("search").value, Is.EqualTo("Area.unity"));
            _panel.StepMatch(false);
            Assert.That(_panel.SelectionId, Is.EqualTo(first));
            _panel.RevealRow();
            Assert.That(_panel.Q<ToolbarSearchField>("search").value, Is.Empty);
            Assert.That(_panel.Q("match-tools").style.display.value, Is.EqualTo(DisplayStyle.None));
            _panel.Search("NoSuchScene");
            _panel.StepMatch(false);
            Assert.IsNull(_panel.SelectionId);
        }

        [Test]
        public void SearchCanRevealASceneOutsideTheGraphDrawingLimit()
        {
            _asset.scenes = Enumerable.Range(0, GraphLayout.Limit + 15)
                .Select(i => new SceneCatalogAsset.Entry($"Zone{i:D3}", $"Assets/Zone{i:D3}.unity")).ToArray();
            var doc = GraphDocument.Authoring(_asset, new Dictionary<string, IndexedScene>());
            var query = new GraphQuery { Text = "Zone" };
            var initial = new GraphLayout(doc, query, null);
            var target = initial.Matches.Last();
            Assert.AreEqual(15, initial.Omitted);
            Assert.IsFalse(initial.Boxes.ContainsKey(target));
            var focused = new GraphLayout(doc, query, target);
            Assert.That(focused.Matches, Is.EqualTo(initial.Matches));
            Assert.IsTrue(focused.Boxes.ContainsKey(target));
            Assert.AreEqual(GraphLayout.Limit, focused.Boxes.Count);

            _panel.Display(doc, true);
            _panel.Search("Zone");
            _panel.StepMatch(true);
            Assert.That(_panel.SelectionId, Is.EqualTo(target.Id));
            Assert.That(_canvas.Q<Node>(target.Id), Is.Not.Null);
            Assert.That(_panel.Q<Label>("match-count").text, Is.EqualTo("一致 165 / 165"));
            _panel.StepMatch(false);
            Assert.That(_panel.SelectionId, Is.EqualTo(initial.Matches.First().Id));
        }

        [TearDown]
        public void Remove()
        {
            Undo.ClearUndo(_asset);
            Object.DestroyImmediate(_asset);
        }

        [UnityEngine.TestTools.UnityTest]
        public System.Collections.IEnumerator NewProjectsOnlyOfferApplicableCatalogCommands()
        {
            var document = _panel.Document;
            _panel.Mode(false, null);
            _panel.Display(null, true);
            Assert.That(_panel.ClassListContains("no-catalog"));
            Assert.That(_panel.Q<Button>("new-catalog").style.display.value, Is.EqualTo(DisplayStyle.Flex));
            _panel.Mode(false, _asset);
            Assert.That(_panel.ClassListContains("no-catalog"), Is.False);
            Assert.That(_panel.Q<Button>("new-catalog").style.display.value, Is.EqualTo(DisplayStyle.None));
            yield return GraphCapture.Save(document, null, "empty-scene", _asset);
            yield return GraphCapture.Save(null, null, "empty-navigation");
        }

        internal const string SourceKey = "FestivalTownNorthVillageMarketplaceIndoorStalls";
        internal const string TerrainKey = "FestivalTownNorthVillageSharedTerrainAndLighting";

        [UnityEngine.TestTools.UnityTest]
        public System.Collections.IEnumerator LongSceneKeysLeaveRoomForConnectorsAndActions()
        {
            var edit = new SceneGraphAuthoring(_asset);
            edit.Rename("A", SourceKey);
            edit.Rename("Terrain", TerrainKey);
            edit.Connect(TerrainKey, "Audio", SceneLink.Required);
            Refresh();
            var reference = _canvas.edges.ToList().Single(e => e.output.portName.Contains("Door"));
            Assert.That(reference.output.orientation, Is.EqualTo(Orientation.Vertical));
            var input = Node(TerrainKey).Query<Port>().ToList().Single(p => p.portName == SourceKey);
            Assert.That(input.tooltip, Does.Contain(SourceKey));
            yield return GraphCapture.Save(_panel.Document, "scene/" + SourceKey, "scene-labels", _asset,
                _ => Assert.Fail("Capturing the button must never start play"));
        }

        [UnityEngine.TestTools.UnityTest]
        public System.Collections.IEnumerator ManyDependenciesKeepPreloadReachableAndDisconnectOnlyTheChosenScene()
        {
            // This is an in-memory catalog. None of the test scenes are opened.
            _asset.scenes = _asset.scenes.Concat(new[] { Paths.Bootstrap, Paths.Plain, Paths.Missing,
                    Paths.Duplicate, Paths.Debug }
                .Select(path => new SceneCatalogAsset.Entry(System.IO.Path.GetFileNameWithoutExtension(path), path)))
                .ToArray();
            var source = _asset.scenes.Single(s => s.key == "A");
            var keys = _asset.scenes.Where(s => s != source).Select(s => s.key).ToArray();
            source.requires = keys;
            Refresh();
            _panel.Edit(true);
            _panel.Select("scene/A");
            var list = _panel.Q<GraphInspector>().Q<ListView>();
            Assert.That(list, Is.Not.Null, "long dependency list uses virtualized rows");
            Assert.That(list.itemsSource.Count, Is.EqualTo(8));
            yield return GraphCapture.Save(_panel.Document, "scene/A", "scene-hub", _asset,
                _ => Assert.Fail("Deleting a link must not start a test run"));
            if (GraphCapture.Requested)
                Assert.That(source.requires, Is.EquivalentTo(keys.Except(new[] { "DebugOverlay" })));
        }

        [Test]
        public void TraceOnlyShowsRelevantControlsAndRestoresTheUsersFilter()
        {
            var edit = new SceneGraphAuthoring(_asset);
            edit.Connect("A", "B", SceneLink.Preload);
            edit.SetLimits(1, 1, 15);
            Refresh();
            _panel.Edit(true);
            _panel.Select("scene/A");
            var filter = _panel.Q<Toggle>("filter-Preload");
            bool before = filter.value;
            Assert.That(_panel.Q<Foldout>("scene-settings").value, Is.False);
            Assert.That(_panel.Q<Foldout>("preload-estimate").value, Is.False);
            Assert.That(_panel.Q<Button>("remove-preload-B"), Is.Not.Null);
            _panel.SetView(GraphArea.Owners);
            Assert.That(filter.style.display.value, Is.EqualTo(DisplayStyle.None));
            _panel.Search("A");
            Assert.That(filter.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            _panel.Browse(true);
            Assert.That(filter.style.display.value, Is.EqualTo(DisplayStyle.None));
            _panel.Browse(false);
            Assert.That(filter.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(filter.value, Is.EqualTo(before));
        }

        [Test]
        public void SameColumnReferenceUsesNativeVerticalPortsAndLeavesNoStaleInputs()
        {
            var first = _canvas.edges.ToList().Single(e => e.output.portName.Contains("Door"));
            Assert.That(first.output.orientation, Is.EqualTo(Orientation.Vertical));
            Assert.That(first.input.node, Is.SameAs(Node("B")));
            Refresh();
            Assert.That(Node("B").Query<Port>("reference-in").ToList(), Has.Count.EqualTo(1));
            _panel.SetView(GraphArea.Owners);
            Assert.That(_canvas.Q<Port>("reference-in"), Is.Null);
            _panel.SetView(GraphArea.All);
            Assert.That(_canvas.Query<Port>("reference-in").ToList(), Has.Count.EqualTo(1));
        }

        [Test]
        public void DeliveryControlsAreOptionalAndUseTheNativeGroupsMenu()
        {
            var original = SceneDelivery.Lookup;
            try
            {
                SceneDelivery.Lookup = null;
                _panel.Edit(true);
                _panel.Select("scene/A");
                Assert.That(_panel.Q<Toggle>("debug-only"), Is.Not.Null);
                Assert.That(_panel.Q<Toggle>("addressable"), Is.Null);
                SceneDelivery.Lookup = _ => default;
                _panel.Select("scene/B");
                Assert.That(_panel.Q<Toggle>("addressable"), Is.Not.Null);
                var actions = _panel.Q<ToolbarMenu>("related").menu.MenuItems().OfType<DropdownMenuAction>();
                Assert.That(actions.Any(a => a.name.Contains("Addressables Groups")));
            }
            finally { SceneDelivery.Lookup = original; }
        }

        [Test]
        public void SceneListFindsSameNamedAssetsWithoutNeighborsAndRevealsTheChosenOne()
        {
            _panel.Browse(true);
            var list = _panel.Q<MultiColumnListView>("scene-list");
            Assert.That(list.sortingMode, Is.EqualTo(ColumnSortingMode.Default));
            Assert.That(list.itemsSource.Count, Is.EqualTo(4));
            _panel.Search("Area.unity");
            Assert.That(list.itemsSource.Cast<GraphNode>().Select(n => n.Path),
                Is.EquivalentTo(new[] { Paths.East, Paths.West }));
            int west = list.itemsSource.IndexOf(_panel.Document.Scenes["B"]);
            list.SetSelection(west);
            Assert.That(_panel.SelectionId, Is.EqualTo("scene/B"));
            Assert.That(_panel.Q<Label>("selection").text, Is.EqualTo("B"));
            Assert.That(_panel.Q<ToolbarSearchField>("search").value, Is.EqualTo("Area.unity"));
            Refresh();
            Assert.That(list.selectedItem, Is.SameAs(_panel.Document.Scenes["B"]));
            _panel.RevealRow();
            Assert.That(_panel.Q<ToolbarToggle>("browse").value, Is.False);
            Assert.That(_panel.Q<ToolbarSearchField>("search").value, Is.Empty);
            Assert.That(_canvas.selection.Single(), Is.SameAs(Node("B")));
            _panel.Browse(true);
            Assert.That(_panel.Q<ToolbarSearchField>("search").value, Is.EqualTo("Area.unity"));
            Assert.That(list.itemsSource.Count, Is.EqualTo(2));
            Assert.That(((GraphNode)list.selectedItem).Key, Is.EqualTo("B"));
            _panel.RevealRow();
            _panel.Search("Terrain");
            _panel.Browse(true);
            Assert.That(_panel.SelectionId, Is.EqualTo("scene/Terrain"), "a new graph search takes priority");
        }

        [Test]
        public void NoListResultsNeverLeavesAnActionPointingAtThePreviousRow()
        {
            _panel.Edit(true);
            _panel.Browse(true);
            _panel.Search("does-not-exist");
            Assert.That(_panel.Q<MultiColumnListView>().itemsSource.Count, Is.Zero);
            Assert.That(_panel.Q<Button>("test-play"), Is.Null);
            Assert.That(_panel.Q<ToolbarButton>("reveal-row").enabledSelf, Is.False);
            _panel.RevealRow();
            Assert.That(_panel.Q<ToolbarToggle>("browse").value, Is.True);
            _panel.Search("West/Area");
            Assert.That(_panel.SelectionId, Is.EqualTo("scene/B"));
            Assert.That(_panel.Q<GraphInspector>().Q<TextField>("key").value, Is.EqualTo("B"));
            _panel.FilterRows(GraphRowFilter.Problems);
            Assert.That(_panel.Q<MultiColumnListView>().itemsSource.Count, Is.Zero);
            _panel.FilterRows(GraphRowFilter.All);
            Assert.That(_panel.Q<Label>("selection").text, Is.EqualTo("B"));
        }

        [Test]
        public void SceneListReachesRowsPastTheGraphLimitAndKeepsSelectionOnRefresh()
        {
            var doc = new GraphDocument();
            for (int i = 0; i < 1200; i++)
            {
                string key = $"Area{i:0000}";
                doc.Scenes[key] = new GraphNode { Key = key, Path = "World/" + key };
            }
            _panel.Browse(true);
            _panel.Display(doc, true);
            _panel.Search("Area");
            var list = _panel.Q<MultiColumnListView>("scene-list");
            Assert.That(list.itemsSource.Count, Is.EqualTo(1200));
            Assert.That(_canvas.nodes.ToList(), Is.Empty, "a hidden graph must not rebuild hundreds of controls");
            list.SetSelection(list.itemsSource.IndexOf(doc.Scenes["Area1199"]));
            Assert.That(_panel.SelectionId, Is.EqualTo("scene/Area1199"));
            _panel.Display(doc, false);
            Assert.That(list.selectedItem, Is.SameAs(doc.Scenes["Area1199"]));
            _panel.RevealRow();
            Assert.That(_canvas.selection.Single(), Is.SameAs(Node("Area1199")));
            Assert.That(_canvas.nodes.ToList().Count, Is.LessThanOrEqualTo(150));
        }

        [Test]
        public void EditablePortsUseGraphViewAndDoNotPermitReferenceEditsOrRequiredCycles()
        {
            Assert.That(_canvas.Q<Port>("out-preload"), Is.Null);
            _panel.Edit(true);
            var port = Node("A").Q<Port>("out-preload");
            var compatible = _canvas.GetCompatiblePorts(port, null);
            Assert.That(compatible, Has.Member(Node("B").Q<Port>("in-preload")));
            Assert.That(compatible, Has.No.Member(Node("A").Q<Port>("in-preload")));
            Assert.That(compatible, Has.No.Member(Node("B").Q<Port>("in-required")));
            Assert.That(_canvas.GetCompatiblePorts(Node("Terrain").Q<Port>("out-required"), null),
                Has.No.Member(Node("A").Q<Port>("in-required")));
            Assert.That(_canvas.GetCompatiblePorts(Node("A").Q<Port>("in-required"), null),
                Has.No.Member(Node("Terrain").Q<Port>("out-required")));
            var gesture = new Edge { output = port, input = Node("B").Q<Port>("in-preload") };
            _canvas.graphViewChanged(new GraphViewChange { edgesToCreate = new List<Edge> { gesture } });
            Assert.That(_asset.Build()["A"].PreloadTargets.Single().Value, Is.EqualTo("B"));
            Refresh();
            Assert.That(_canvas.edges.ToList().Count, Is.EqualTo(4));
            var drawn = _canvas.edges.ToList().Single(e => e.output.name == "out-preload");
            var reference = _canvas.edges.ToList().Single(e => e.output.portName.Contains("Door"));
            Assert.That((reference.capabilities & Capabilities.Deletable) == 0);
            Assert.That((drawn.capabilities & Capabilities.Deletable) != 0);
            _canvas.DeleteElements(new[] { drawn });
            Refresh();
            Assert.That(_asset.Build()["A"].PreloadTargets, Is.Empty);
            Assert.That(_panel.Document.Edges.Count(e => e.Kind == Relation.Serialized), Is.EqualTo(1));
            Assert.That(_canvas.edges.ToList().Count, Is.EqualTo(3));
        }

        [Test]
        public void GroupAndPositionSurviveRefreshAndAuthoringCanBeSwitchedOff()
        {
            _panel.Edit(true);
            _panel.Select("scene/A");
            var detail = _panel.Q<GraphInspector>();
            Assert.That(detail.Q<ObjectField>("asset")?.value, Is.EqualTo(AssetDatabase.LoadAssetAtPath<SceneAsset>(Paths.East)));
            Assert.That(detail.Q<IntegerField>("estimate"), Is.Not.Null);
            Assert.That(_canvas.Q<IntegerField>("estimate"), Is.Null, "edit fields must stay legible at any zoom");
            Assert.That(_panel.Q<IntegerField>("depth"), Is.Not.Null);
            _canvas.ClearSelection();
            _canvas.AddToSelection(Node("A"));
            _canvas.AddToSelection(Node("B"));
            _canvas.GroupSelection();
            Refresh();
            var group = _canvas.Query<Group>().ToList().Single();
            Assert.That(group.containedElements.Count(), Is.EqualTo(2));
            Assert.That(group.ContainsElement(Node("A")), Is.True);
            var at = new Vector2(520, -320);
            Node("A").SetPosition(new Rect(at, new Vector2(280, 225)));
            _canvas.graphViewChanged(new GraphViewChange { movedElements = new List<GraphElement> { Node("A") } });
            Refresh();
            Assert.That(_panel.Document.Scenes["A"].Layout.position, Is.EqualTo(at));
            Assert.That(_canvas.Query<Group>().ToList().Single().containedElements.Count(), Is.EqualTo(2));
            _panel.Edit(false);
            Assert.That(detail.Q<IntegerField>("estimate"), Is.Null);
            Assert.That(_canvas.graphElements.ToList().All(e => (e.capabilities & Capabilities.Deletable) == 0), Is.True);
            Assert.That(_canvas.Query<Group>().ToList().Count, Is.EqualTo(1));
            Assert.That(_panel.Q<ToolbarButton>("save"), Is.Not.Null);
        }

        [Test]
        public void SceneCreationAndConnectionsAreAccessibleWithoutDraggingAcrossTheGraph()
        {
            _panel.Edit(true);
            _panel.Select("scene/A");
            Assert.That(_panel.Q<ToolbarButton>("add-scene"), Is.Not.Null);
            Assert.That(_canvas.nodeCreationRequest, Is.Not.Null, "native Create Node search");
            var detail = _panel.Q<GraphInspector>();
            Assert.That(detail.Q<Button>("add-required"), Is.Not.Null);
            Assert.That(detail.Q<Button>("add-preload"), Is.Not.Null);
            Assert.That(detail.Q<Button>("remove-required-Terrain"), Is.Not.Null);
            var required = Node("A").Q<Port>("out-required");
            var preload = Node("A").Q<Port>("out-preload");
            Assert.That(required.portColor, Is.Not.EqualTo(preload.portColor));
            _panel.Select("scene/B");
            Assert.That(detail.Q<TextField>("key").value, Is.EqualTo("B"));
            _panel.Edit(false);
            Assert.That(_canvas.nodeCreationRequest, Is.Null);
            Assert.That(detail.Q<Button>("add-preload"), Is.Null);
        }

        [Test]
        public void RefreshKeepsTheSameEditControlsAcrossUndoAndAdjacentEdits()
        {
            _panel.Edit(true);
            _panel.Select("scene/A");
            var detail = _panel.Q<GraphInspector>();
            var estimate = detail.Q<IntegerField>("estimate");
            var priority = detail.Q<IntegerField>("priority");
            var editor = new SceneGraphAuthoring(_asset);
            editor.SetEstimate("A", 8, 3);
            Undo.FlushUndoRecordObjects();
            Refresh();
            Assert.That(detail.Q<IntegerField>("priority"), Is.SameAs(priority), "tabbing should not destroy the next field");
            Assert.That(estimate.value, Is.EqualTo(8));
            Assert.That(priority.value, Is.EqualTo(3));
            Undo.PerformUndo();
            Refresh();
            Assert.That(detail.Q<IntegerField>("estimate"), Is.SameAs(estimate));
            Assert.That(estimate.value, Is.EqualTo(0));
        }

        [Test]
        public void NativeSearchSeparatesSameNamedScenesAndExcludesRegisteredOrCyclicTargets()
        {
            var picker = ScriptableObject.CreateInstance<SceneGraphSearch>();
            var edit = new SceneGraphAuthoring(_asset);
            var context = new SearchWindowContext(Vector2.zero);
            try
            {
                SceneGraphSearch.Choice picked = null;
                picker.Populate(edit, "Terrain", SceneLink.Required, choice => picked = choice);
                var tree = picker.CreateSearchTree(context);
                Assert.That(tree.Any(e => e.content.tooltip == Paths.East || e.content.tooltip == Paths.West), Is.False);
                Assert.That(tree.Any(e => e.content.tooltip == Paths.Audio));
                var plain = tree.Single(e => e.content.tooltip == Paths.Plain);
                Assert.That(picker.OnSelectEntry(plain, context), Is.True);
                Assert.That(picked.Path, Is.EqualTo(Paths.Plain));
                Assert.That(picker.OnSelectEntry(plain, context), Is.False, "consume the user's choice once");
                edit.RemoveScenes(new[] { "A", "B" });
                edit.SetTestStartScene(AssetDatabase.LoadAssetAtPath<SceneAsset>(Paths.Bootstrap));
                picker.Populate(edit, null, SceneLink.Required, choice => picked = choice);
                var scenes = picker.CreateSearchTree(context);
                Assert.That(scenes.Any(e => e.content.tooltip == Paths.Audio || e.content.tooltip == Paths.Bootstrap), Is.False);
                Assert.That(scenes.Single(e => e.content.tooltip == Paths.East).name, Does.Contain("East"));
                Assert.That(scenes.Single(e => e.content.tooltip == Paths.West).name, Does.Contain("West"));
            }
            finally { Object.DestroyImmediate(picker); }
        }

        [Test]
        public void AddingFromTheListUsesAutomaticPositionsAndRevealsTheNewScene()
        {
            _panel.Edit(true);
            _panel.Browse(true);
            _panel.FilterRows(GraphRowFilter.Problems);
            var picker = ScriptableObject.CreateInstance<SceneGraphSearch>();
            var context = new SearchWindowContext(Vector2.zero);
            try
            {
                _panel.PopulateSearch(picker, null, default, Vector2.zero);
                var option = picker.CreateSearchTree(context).Single(e => e.content.tooltip == Paths.Plain);
                Assert.That(picker.OnSelectEntry(option, context), Is.True);
                Refresh();
                var added = _asset.scenes.Single(e => e.assetPath == Paths.Plain);
                Assert.That(added.layout.positioned, Is.False);
                var table = _panel.Q<GraphTable>();
                Assert.That(table.Filter, Is.EqualTo(GraphRowFilter.All));
                Assert.That(((GraphNode)table.selectedItem).Path, Is.EqualTo(Paths.Plain));
                Assert.That(_panel.SelectionId, Is.EqualTo("scene/" + added.key));
            }
            finally { Object.DestroyImmediate(picker); }
        }

        [Test]
        public void SearchCanAddAndConnectInOneUndoAndLeaveTheSourceVisible()
        {
            _panel.Edit(true);
            _panel.Search("A");
            var picker = ScriptableObject.CreateInstance<SceneGraphSearch>();
            var context = new SearchWindowContext(Vector2.zero);
            void Pick(string path)
            {
                _panel.PopulateSearch(picker, "A", SceneLink.Preload, new Vector2(780, 300));
                var option = picker.CreateSearchTree(context).Single(e => e.content.tooltip == path);
                Assert.That(picker.OnSelectEntry(option, context), Is.True);
                Undo.FlushUndoRecordObjects();
                Refresh();
            }
            try
            {
                Pick(Paths.West);
                Assert.That(_panel.Q<ToolbarSearchField>("search").value, Is.Empty);
                Assert.That(_panel.Q<Label>("selection").text, Is.EqualTo("A"));
                Assert.That(_panel.Q<Button>("remove-preload-B"), Is.Not.Null);
                Undo.IncrementCurrentGroup();
                Pick(Paths.Plain);
                var added = _asset.scenes.Single(e => e.assetPath == Paths.Plain);
                Assert.That(added.layout.position, Is.EqualTo(new Vector2(780, 300)));
                Assert.That(_asset.scenes.Single(e => e.key == "A").preloadTargets,
                    Is.EquivalentTo(new[] { "B", added.key }));
                Assert.That(Node(added.key), Is.Not.Null);
                Undo.PerformUndo();
                Refresh();
                Assert.That(_asset.scenes.Any(e => e.assetPath == Paths.Plain), Is.False);
                Assert.That(_asset.Build()["A"].PreloadTargets.Single().Value, Is.EqualTo("B"));
            }
            finally { Object.DestroyImmediate(picker); }
        }

        [Test]
        public void StalePickerCannotLeaveAnOrphanScene()
        {
            _panel.Edit(true);
            string error = null;
            _canvas.OnError = message => error = message;
            var picker = ScriptableObject.CreateInstance<SceneGraphSearch>();
            var context = new SearchWindowContext(Vector2.zero);
            try
            {
                _panel.PopulateSearch(picker, "A", SceneLink.Required, Vector2.zero);
                var option = picker.CreateSearchTree(context).Single(e => e.content.tooltip == Paths.Plain);
                _asset.scenes = _asset.scenes.Append(_asset.scenes.Single(e => e.key == "A")).ToArray();
                picker.OnSelectEntry(option, context);
                Assert.That(error, Is.Not.Empty);
                Assert.That(_asset.scenes.Any(e => e.assetPath == Paths.Plain), Is.False);
            }
            finally { Object.DestroyImmediate(picker); }
        }

        [Test]
        public void FollowingLinksCanReturnToSearchAndTraceWithoutCrossingCatalogs()
        {
            _panel.Search("East/Area");
            Assert.That(_panel.SelectionId, Is.EqualTo("scene/A"));
            _panel.Navigate("scene/Terrain");
            Assert.That(_panel.Q<ToolbarBreadcrumbs>(), Is.Not.Null);
            _panel.ReturnTo(0);
            Assert.That(_panel.Q<ToolbarSearchField>("search").value, Is.EqualTo("East/Area"));
            Assert.That(_panel.SelectionId, Is.EqualTo("scene/A"));
            _panel.SetView(GraphArea.Owners);
            _panel.Navigate("scene/Terrain");
            _panel.Navigate("scene/B");
            _panel.ReturnTo(0);
            Assert.That(_panel.Q<DropdownField>("area").index, Is.EqualTo((int)GraphArea.Owners));
            Assert.That(_panel.SelectionId, Is.EqualTo("scene/A"));
            Assert.That(Node("B"), Is.Null);
            _panel.Navigate("scene/Terrain");
            _panel.Display(GraphDocument.Authoring(_asset, _index), true);
            Assert.That(_panel.Q<ToolbarBreadcrumbs>(), Is.Null);
        }

        [Test]
        public void DependencyTraceKeepsContextWithoutCreatingEditablePortsWhenTheFilterIsOff()
        {
            _panel.Edit(true);
            var query = new GraphQuery { Authoring = true, Area = GraphArea.Owners, Dependencies = false };
            var selected = _panel.Document.Scenes["A"];
            var plan = new GraphLayout(_panel.Document, query, selected);
            _canvas.Show(plan, query, selected, false, true);
            Assert.That(Node("A").Q<Port>("out-required"), Is.Null);
            Assert.That(_canvas.edges.ToList().Single().capabilities & Capabilities.Deletable, Is.EqualTo((Capabilities)0));
        }

        [Test]
        public void DeletingAGroupedSceneKeepsItsAssetAndCanBeUndone()
        {
            _panel.Edit(true);
            var edit = new SceneGraphAuthoring(_asset);
            edit.SetGroup(new[] { "A", "B" }, "World");
            edit.Connect("B", "A", SceneLink.Preload);
            Undo.FlushUndoRecordObjects();
            Refresh();
            Undo.IncrementCurrentGroup();
            string error = null;
            _canvas.OnError = message => error = message;
            _canvas.DeleteElements(new[] { Node("A") });
            Undo.FlushUndoRecordObjects();
            Refresh();
            Assert.That(error, Is.Null);
            Assert.That(Node("A"), Is.Null);
            Assert.That(_asset.Build()["B"].PreloadTargets, Is.Empty);
            Assert.That(AssetDatabase.LoadAssetAtPath<SceneAsset>(Paths.East), Is.Not.Null);
            Undo.PerformUndo();
            Refresh();
            Assert.That(_canvas.Query<Group>().ToList().Single().containedElements.Count(), Is.EqualTo(2));
            Assert.That(_asset.Build()["B"].PreloadTargets.Single().Value, Is.EqualTo("A"));
        }

        [Test]
        public void PreloadPreviewShowsTheReasonForSkippingAndCanBeFilteredIndependently()
        {
            var edit = new SceneGraphAuthoring(_asset);
            edit.Connect("A", "B", SceneLink.Preload);
            edit.SetLimits(1, 1, 15);
            Refresh();
            _panel.Select("scene/A");
            Assert.That(_panel.Query<Label>().ToList().Any(e => e.text.Contains("見積もり未設定")), Is.True);
            edit.SetEstimate("B", 10, 5);
            Refresh();
            Assert.That(_panel.Query<Label>().ToList().Any(e => e.text.Contains("10 MiB")), Is.True);
            var plan = new GraphLayout(_panel.Document, new GraphQuery { Preloads = false }, _panel.Document.Scenes["A"]);
            Assert.That(plan.Edges.Count, Is.EqualTo(3));
            Assert.That(plan.Edges.Any(e => e.Edge.Kind == Relation.Preload), Is.False);
        }
    }
}
