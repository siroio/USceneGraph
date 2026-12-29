using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace USceneGraph.Unity.Editor
{
    internal sealed partial class GraphPanel : VisualElement
    {
        private readonly GraphCanvas _canvas;
        private readonly GraphInspector _inspector;
        private readonly VisualElement _sidebar;
        private readonly TabView _tabs;
        private readonly Tab _selectionTab, _worksetTab;
        private readonly WorksetView _workset;
        private readonly GraphQuery _query = new();
        private readonly ObjectField _catalog;
        private readonly DropdownField _hosts;
        private readonly DropdownField _area;
        private readonly ToolbarSearchField _search;
        private readonly Label _counter;
        private readonly ToolbarButton _zoom;
        private readonly Label _mode;
        private readonly Label _empty;
        private readonly Label _progress;
        private readonly ToolbarButton _issues;
        private readonly VisualElement _create;
        private readonly Toggle _claims, _dependencies, _preloads, _references;
        private readonly ToolbarToggle _freeze;
        internal bool Frozen => _play && _freeze.value;
        private readonly List<Guid> _ids = new();
        private readonly Action<Guid> _switch;
        private string _selected;
        private readonly List<(string Id, GraphArea Area, string Search, RetentionFocus Focus, GraphRowFilter? Filter)> _trail = new();
        private RetentionFocus _focus;
        internal RetentionReason ActiveRoute => _inspector.ActiveRoute;
        private bool _play;
        internal string SelectionId => _selected;
        internal bool Editing => _query.Authoring;
        internal GraphDocument Document { get; private set; }

        internal GraphPanel(Action<SceneCatalogAsset> change, Action<Guid> switchHost, Action refresh,
            WorksetDraft draft = null)
        {
            _switch = switchHost;
            AddToClassList("usg");
            var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(
                "Packages/com.siroio.uscenegraph/USceneGraph.Unity.Editor/SceneGraph.uss");
            if (sheet) styleSheets.Add(sheet);

            var top = this.Append(new Toolbar { name = "commands" });
            _mode = top.Line("");
            _catalog = top.Append(new ObjectField
            {
                name = "catalog", objectType = typeof(SceneCatalogAsset), allowSceneObjects = false
            });
            _catalog.RegisterValueChangedCallback(e =>
            {
                var chosen = (SceneCatalogAsset)e.newValue;
                change(chosen);
                if (chosen && !_play) Edit(true);
            });
            _create = top.Append(new ToolbarButton(CreateCatalog)
                { text = "新規", tooltip = "Scene Catalog を作成" });
            _hosts = top.Append(new DropdownField { name = "hosts" });
            _hosts.RegisterValueChangedCallback(e =>
            {
                if (_hosts.index >= 0 && _hosts.index < _ids.Count) _switch(_ids[_hosts.index]);
            });
            AddGraphTools(top);
            top.Part("spacer");
            _freeze = top.Append(new ToolbarToggle { text = "表示を固定", name = "freeze",
                tooltip = "グラフの更新だけを止めます。ゲームの進行には影響しません" });
            _freeze.RegisterValueChangedCallback(e =>
            {
                _hosts.SetEnabled(!e.newValue && _ids.Count > 1);
                if (!e.newValue) refresh();
                _inspector.Show(Document, Document?.Find(_selected));
            });
            _details = top.Append(new ToolbarToggle { text = "詳細", value = true, name = "details",
                tooltip = "選択したシーンの詳細を表示" });
            _search = top.Append(new ToolbarSearchField
                { name = "search", tooltip = "シーン、パス、保持者、理由、公開 ID、コンポーネントやフィールドを検索" });
            var input = _search.Q<TextField>();
            if (input != null) input.textEdition.placeholder = "シーン・保持者・理由";
            _search.RegisterValueChangedCallback(e => Search(e.newValue));
            top.Append(new ToolbarButton(() =>
            {
                _freeze.SetValueWithoutNotify(false);
                refresh();
            }) { name = "refresh", text = "再検査", tooltip = "最新の状態と参照フィールドを確認" });

            AddAuthoringTools();
            var split = this.Append(new TwoPaneSplitView(1, 350, TwoPaneSplitViewOrientation.Horizontal)
                { viewDataKey = "USceneGraph.SelectionPane" });
            _details.RegisterValueChangedCallback(e =>
            {
                if (e.newValue) split.UnCollapse();
                else split.CollapseChild(1);
            });
            split.style.flexGrow = 1;
            var main = split.Part("main");
            var bar = main.Append(new Toolbar { name = "view-options" });
            _area = bar.Append(new DropdownField { name = "area" });
            _area.RegisterValueChangedCallback(e =>
            {
                SetArea((GraphArea)Math.Max(0, _area.index));
                ClearSearch();
                Redraw(false, true);
            });
            _claims = Filter(bar, "保持", v => _query.Claims = v, "Run・Hold と成立前の予約を表示", Relation.Lease);
            _dependencies = Filter(bar, "必須", v => _query.Dependencies = v, "必須依存の宣言を表示", Relation.Dependency);
            _preloads = Filter(bar, "先読み", v => _query.Preloads = v, "自動先読みの候補を表示", Relation.Preload);
            _references = Filter(bar, "参照", v => _query.References = v, "保存参照・Require・監視を表示", Relation.Serialized);
            bar.Part("spacer");
            _issues = bar.Append(new ToolbarButton(ToggleIssues) { name = "issues", tooltip = "問題があるノードを表示" });
            var viewport = main.Part("viewport");
            _canvas = viewport.Append(new GraphCanvas(Select, value => _zoom.text = Mathf.RoundToInt(value * 100) + "%"));
            _canvas.OnError = message =>
            {
                _progress.text = message;
                _progress.tooltip = message;
                EditorWindow.focusedWindow?.ShowNotification(new GUIContent(message));
            };
            _empty = viewport.Line("", "empty");
            _empty.pickingMode = PickingMode.Ignore;
            var bottom = main.Append(new Toolbar { name = "navigation" });
            _progress = bottom.Line("", "counter");
            _counter = bottom.Line("", "counter");
            bottom.Part("spacer");
            _graphTools = bottom.Part("graph-tools");
            _zoom = _graphTools.Append(new ToolbarButton(_canvas.ActualSize)
                { name = "zoom", text = "100%", tooltip = "選択したシーンを等倍で表示" });
            _graphTools.Append(new ToolbarButton(() => _canvas.FrameSelection()) { text = "選択", tooltip = "選択を中央に表示" });
            _graphTools.Append(new ToolbarButton(_canvas.Overview) { name = "overview", text = "全体表示", tooltip = "全体に合わせる" });
            var map = _graphTools.Append(new ToolbarToggle { text = "ミニマップ", name = "map", tooltip = "グラフ上の現在位置を表示" });
            _canvas.MapVisibilityChanged = map.SetValueWithoutNotify;
            map.RegisterValueChangedCallback(e => _canvas.ToggleMap(e.newValue));
            _graphTools.Append(new ToolbarButton(_canvas.Arrange) { text = "整列", tooltip = "依存順に再配置。編集時は位置をカタログに反映します。" });
            ConfigureBrowser(bar, bottom);
            _sidebar = split.Part("sidebar");
            _tabs = _sidebar.Append(new TabView { name = "detail-tabs" });
            _selectionTab = _tabs.Append(new Tab("選択シーン"));
            _worksetTab = _tabs.Append(new Tab("作業セット") { name = "workset-tab" });
            foreach (var item in new[] { _tabs.contentContainer, _selectionTab.contentContainer, _worksetTab.contentContainer })
            {
                item.style.flexGrow = 1;
                item.style.minHeight = 0;
            }
            _inspector = _selectionTab.Append(new GraphInspector(Navigate));
            _workset = _worksetTab.Append(new WorksetView(draft ?? new WorksetDraft(),
                SelectedScenes, Jump, refresh));
            _canvas.AddToWorkset = AddSelectionToWorkset;
            _tabs.activeTabChanged += (_, tab) =>
            {
                if (!_play) _workset.SetVisible(tab == _worksetTab);
            };
            _inspector.Breadcrumbs = ShowTrail;
            _inspector.ToggleTrace = () => SetView(_inspector.Tracing && ActiveRoute == null ? GraphArea.All : GraphArea.Owners);
            _inspector.TraceReason = TraceReason;
            ConfigureSearch();
            _inspector.PreviewControls = PreviewControls;
        }

        private IEnumerable<GraphNode> SelectedScenes() => _browsing ? _table.SelectedScenes() : _canvas.SelectedScenes();

        internal void AddSelectionToWorkset()
        {
            if (_play) return;
            var nodes = SelectedScenes().ToArray();
            if (nodes.Length == 0) return;
            ShowWorkset();
            _workset.SetMembers(nodes, true);
        }

        internal void ShowWorkset(SceneWorkset asset = null)
        {
            if (_play) return;
            if (!_details.value) _details.value = true;
            if (asset) _workset.Load(asset);
            _tabs.activeTab = _worksetTab;
            _workset.SetVisible(true);
        }

        internal void RefreshWorkset() => _workset.Refresh();

        private void CreateCatalog()
        {
            var path = EditorUtility.SaveFilePanelInProject("新しいカタログ", "SceneCatalog", "asset", "保存先を選んでください。");
            if (string.IsNullOrEmpty(path)) return;
            var asset = ScriptableObject.CreateInstance<SceneCatalogAsset>();
            AssetDatabase.CreateAsset(asset, AssetDatabase.GenerateUniqueAssetPath(path));
            _catalog.value = asset;
        }

        private Toggle Filter(VisualElement parent, string label, Action<bool> set, string tip, Relation kind)
        {
            var toggle = parent.Append(new Toggle { name = "filter-" + kind, text = label, value = true, tooltip = tip });
            toggle.AddToClassList("filter");
            toggle.style.borderBottomColor = GraphWire.Tint(kind);
            toggle.RegisterValueChangedCallback(e =>
            {
                set(e.newValue);
                if (_query.Area == GraphArea.Owners) SetArea(GraphArea.All);
                Redraw(false, false);
            });
            return toggle;
        }

        internal void Mode(bool play, SceneCatalogAsset asset)
        {
            if (_play != play || asset != _asset) ResetBrowser();
            if (_play != play)
            {
                _dependencies.SetValueWithoutNotify(_query.Dependencies = !play);
                _preloads.SetValueWithoutNotify(_query.Preloads = !play);
                _references.SetValueWithoutNotify(_query.References = !play);
                _claims.SetValueWithoutNotify(_query.Claims = true);
                _play = play;
                if (play)
                {
                    _tabs.activeTab = _selectionTab;
                    _worksetTab.RemoveFromHierarchy();
                    SetActivityTabs(false, false);
                }
                else
                {
                    SetActivityTabs(false, false);
                    _tabs.Add(_worksetTab);
                    _selectionTab.Add(_inspector);
                    _tabs.style.display = DisplayStyle.Flex;
                }
            }
            if (!play)
            {
                _workset.UseCatalog(asset);
                _tabs.activeTab = _workset.Visible ? _worksetTab : _selectionTab;
            }
            _mode.text = play ? "再生中" : "";
            _dependencies.text = play ? "必須定義" : "必須";
            _preloads.text = play ? "先読み候補" : "先読み";
            ModeTools(play, asset);
            _freeze.SetValueWithoutNotify(false);
            _freeze.style.display = play ? DisplayStyle.Flex : DisplayStyle.None;
            _catalog.SetValueWithoutNotify(asset);
            _catalog.style.display = _create.style.display = play ? DisplayStyle.None : DisplayStyle.Flex;
            _hosts.style.display = play ? DisplayStyle.Flex : DisplayStyle.None;
            _claims.style.display = play && !_browsing ? DisplayStyle.Flex : DisplayStyle.None;
            _area.choices = new List<string> { "すべて", "選択の周辺", play ? "保持経路" : "依存経路", "問題のみ" };
            _area.SetValueWithoutNotify(_area.choices[(int)_query.Area]);
        }

        internal void Hosts(IReadOnlyList<Guid> ids, Guid current)
        {
            if (!_ids.SequenceEqual(ids))
            {
                _ids.Clear();
                _ids.AddRange(ids);
                _preview.ForgetRetiredHosts();
                _hosts.choices = ids.Select((id, i) => $"Host {i + 1}   ·   {id.ToString("N").Substring(0, 8)}").ToList();
            }
            int index = _ids.IndexOf(current);
            _hosts.SetValueWithoutNotify(index < 0 ? "Host 待機中" : _hosts.choices[index]);
            _hosts.tooltip = current.ToString();
            _hosts.SetEnabled(ids.Count > 1);
        }

        internal void Progress(string text)
        {
            _progress.text = text;
            _counter.style.display = string.IsNullOrEmpty(text) ? DisplayStyle.Flex : DisplayStyle.None;
        }
        internal void Tick(double sinceSample) => _inspector.Tick(sinceSample);

        internal void Display(GraphDocument doc, bool reset, string restoreSelection = null)
        {
            Document = doc;
            if (reset)
            {
                _trail.Clear();
                _focus = null;
                _selected = restoreSelection;
                _query.Area = doc?.Scenes.Count > 60 ? GraphArea.Nearby : GraphArea.All;
                _area.SetValueWithoutNotify(_area.choices[(int)_query.Area]);
            }
            bool edited = _pendingSelection != null && doc?.Find(_pendingSelection) != null;
            if (edited)
            {
                _selected = _pendingSelection;
                _pendingSelection = null;
            }
            if (doc?.Find(_selected) == null)
                _selected = doc?.Scenes.Values.OrderByDescending(n => n.IsProblem)
                    .ThenByDescending(n => n.State?.Owners.Count ?? 0)
                    .ThenByDescending(n => n.State == null ? n.Outgoing.Count(e => e.Kind is Relation.Dependency or Relation.Preload) :
                        n.Incoming.Count(e => e.Demand != null))
                    .ThenBy(n => n.Key, StringComparer.Ordinal).FirstOrDefault()?.Id;
            bool reveal = UpdateTracking(doc, reset);
            if (reveal) _trail.Clear();
            else _trail.RemoveAll(entry => doc?.Find(entry.Id) == null);
            Redraw(reset, false);
            _workset.Display(_play ? null : doc);
            if (_browsing && edited) _table.ScrollToSelection();
            else if (reveal || edited) _canvas.Reveal(_selected);
        }

        private void SetArea(GraphArea area)
        {
            _focus = null;
            if (_play && area != GraphArea.All) Tracking(false);
            _query.Area = area;
            _area.SetValueWithoutNotify(_area.choices[(int)area]);
        }

        internal void SetView(GraphArea area)
        {
            SetBrowserVisible(false);
            SetArea(area);
            ClearSearch();
            Redraw(false, true);
        }

        internal void TraceReason(RetentionReason reason)
        {
            var selected = Document?.Find(_selected);
            if (!_play || selected?.State == null || reason == null) return;
            var focus = new RetentionFocus(reason);
            var resolved = focus.Resolve(selected);
            if (resolved == null) return;
            SetArea(GraphArea.Owners);
            _focus = focus;
            SetBrowserVisible(false);
            ClearSearch();
            Redraw(false, true);
        }

        private void Jump(string id)
        {
            Select(id);
            _canvas.Reveal(id);
        }

        // This is the inspection path, never a second source of ownership information.
        internal void Navigate(string id)
        {
            if (Document?.Find(id) == null || _selected == id) return;
            var previous = _trail.FindIndex(entry => entry.Id == id);
            if (previous >= 0)
            {
                ReturnTo(previous);
                return;
            }
            if (Document.Find(_selected) != null)
            {
                _trail.Add((_selected, _query.Area, _query.Text, _focus, _browsing ? _table.Filter : null));
                if (_trail.Count > 32) _trail.RemoveAt(0);
            }
            SetBrowserVisible(false);
            if (_play) Tracking(false);
            ClearSearch();
            SetArea(_query.Area == GraphArea.Nearby ? GraphArea.Nearby : GraphArea.All);
            _selected = id;
            Redraw(false, false);
            _canvas.Reveal(id);
        }

        private void ShowTrail(VisualElement header, GraphNode current)
        {
            if (_trail.Count == 0) return;
            var bar = header.Append(new Toolbar { name = "inspection-path", tooltip = "詳細欄の移動履歴。選ぶと絞り込みも戻ります。" });
            var crumbs = bar.Append(new ToolbarBreadcrumbs());
            // Keep the most recent hops in the narrow inspector. Returning reveals earlier hops.
            for (int i = Math.Max(0, _trail.Count - 2); i < _trail.Count; i++)
            {
                int index = i;
                var node = Document?.Find(_trail[i].Id);
                if (node != null) crumbs.PushItem(node.Key, () => ReturnTo(index));
            }
            crumbs.PushItem(current.Key);
        }

        internal void ReturnTo(int index)
        {
            if (index < 0 || index >= _trail.Count) return;
            var entry = _trail[index];
            _trail.RemoveRange(index, _trail.Count - index);
            if (Document?.Find(entry.Id) == null) return;
            if (_play) Tracking(false);
            _selected = entry.Id;
            SetArea(entry.Area);
            _focus = entry.Focus;
            _query.Text = entry.Search;
            _search.SetValueWithoutNotify(entry.Search);
            if (entry.Filter.HasValue && _table != null) _table.Filter = entry.Filter.Value;
            SetBrowserVisible(entry.Filter.HasValue);
            Redraw(false, false);
            if (_browsing) _table.ScrollToSelection();
            else _canvas.Reveal(_selected);
        }

        internal void Select(string id)
        {
            _trail.Clear();
            var node = Document?.Find(id);
            if (node == null) return;
            if (_play && id != _current?.To.Id) Tracking(false);
            SetBrowserVisible(false);
            _selected = id;
            if (!string.IsNullOrWhiteSpace(_query.Text) || _query.Area != GraphArea.All ||
                _canvas.Q(id) == null)
            {
                ClearSearch();
                if (_query.Area == GraphArea.Problems && !node.IsProblem)
                {
                    _query.Area = GraphArea.All;
                    _area.SetValueWithoutNotify(_area.choices[0]);
                }
                Redraw(false, true);
            }
            else
            {
                _canvas.Highlight(node);
                _inspector.Show(Document, node);
            }
        }

        internal void Search(string text)
        {
            _trail.Clear();
            _focus = null;
            _query.Text = text ?? "";
            if (!_browsing) _lastList = default;
            if (_play && !string.IsNullOrEmpty(_query.Text)) Tracking(false);
            _search.SetValueWithoutNotify(_query.Text);
            Redraw(false, true);
        }

        private void ClearSearch()
        {
            _search.SetValueWithoutNotify("");
            _query.Text = "";
        }

        private void Redraw(bool reset, bool fit)
        {
            var node = Document?.Find(_selected);
            bool wasFocused = _focus != null;
            _inspector.ActiveRoute = _focus?.Resolve(node);
            if (ActiveRoute == null) _focus = null;
            GraphLayout plan = null;
            var search = !string.IsNullOrWhiteSpace(_query.Text);
            if (_browsing)
            {
                bool newQuery = fit && search && _table.itemsSource != null;
                node = _table.Display(Document, _query.Text, newQuery ? null : _selected, reset || fit, reset || fit);
                UpdateRowActions(node);
            }
            else
            {
                plan = Document == null ? null : new GraphLayout(Document, _query, node, ActiveRoute);
                if (plan?.Boxes.Count > 0)
                {
                    if (node == null || !plan.Boxes.ContainsKey(node) || (fit && search)) node = plan.First;
                }
                else node = null;
                _canvas.Show(plan, _query, node, reset, fit || wasFocused && _focus == null);
            }
            _selected = node?.Id;
            _inspector.Tracing = !_browsing && _query.Area == GraphArea.Owners && !search;
            UpdatePreviewBar();
            _inspector.Show(Document, node);
            int issues = Document?.Issues.Count ?? 0;
            _issues.text = "問題  " + issues;
            _issues.SetEnabled(issues > 0 || (_browsing ? _table.Filter == GraphRowFilter.Problems : _query.Area == GraphArea.Problems));
            bool empty = node == null;
            _empty.style.display = empty ? DisplayStyle.Flex : DisplayStyle.None;
            _empty.text = Document == null ? _play ?
                "UnitySceneHost の生成を待っています\nゲームからシーンを取得すると、ここに保持経路が表示されます。" :
                "カタログを選ぶか「新規」で作成してください。" :
                Document.Scenes.Count == 0 ? _query.Authoring ? "「＋ シーン」で追加  /  Project からここへドロップ" :
                    "「編集」でシーンを追加できます。" :
                "表示条件に一致するノードはありません。";
            _counter.text = _browsing ? ListSummary() :
                plan == null ? "" : plan.Omitted > 0 || plan.OmittedWires > 0 ?
                $"表示外  ノード {plan.Omitted}  接続 {plan.OmittedWires}  (検索で絞り込み)" :
                $"シーン {plan.Boxes.Count(b => !b.Key.IsScope)} / {Document.Scenes.Count}     接続 {plan.Edges.Count}";
        }
    }
}
