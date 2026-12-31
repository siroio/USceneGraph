using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace USceneGraph.Unity.Editor
{
    /// <summary>シーングラフ、一覧、詳細、作業セットの選択と表示範囲を一つのウィンドウ内で同期する。</summary>
    internal sealed partial class GraphPanel : VisualElement
    {
        /// <summary>シーンと保持元の関係を表示する GraphView。</summary>
        private readonly GraphCanvas _canvas;

        /// <summary>グラフと詳細ペインの寸法を調整する分割ビュー。</summary>
        private readonly TwoPaneSplitView _split;

        /// <summary>グラフまたは一覧で選んだ項目を表示する詳細欄。</summary>
        private readonly GraphInspector _inspector;

        /// <summary>詳細と作業セット、実行中の情報を収める領域。</summary>
        private readonly VisualElement _sidebar;

        /// <summary>選択情報、作業セット、実行状態を切り替えるタブ列。</summary>
        private readonly TabView _tabs;

        /// <summary>現在のシーンまたはスコープの詳細を表示するタブ。</summary>
        private readonly Tab _selectionTab;

        /// <summary>複数のシーンをまとめて開くための作業セットタブ。</summary>
        private readonly Tab _worksetTab;

        /// <summary>作業セットの編集と変更内容の確認を行うビュー。</summary>
        private readonly WorksetView _workset;

        /// <summary>グラフと一覧が共有する検索語や表示条件。</summary>
        private readonly GraphQuery _query = new();

        /// <summary>編集するカタログアセットの選択欄。</summary>
        private readonly ObjectField _catalog;

        /// <summary>再生中に調査するランタイムの選択欄。</summary>
        private readonly DropdownField _hosts;

        /// <summary>全体、近隣、保持元など表示する範囲の選択欄。</summary>
        private readonly DropdownField _area;

        /// <summary>シーンと保持元に共通の検索欄。</summary>
        private readonly ToolbarSearchField _search;

        /// <summary>表示件数と描画上限による省略を知らせるラベル。</summary>
        private readonly Label _counter;

        /// <summary>現在の倍率を表示し、等倍に戻せるボタン。</summary>
        private readonly ToolbarButton _zoom;

        /// <summary>編集中か再生中かを示すラベル。</summary>
        private readonly Label _mode;

        /// <summary>表示できる項目がない理由を示すラベル。</summary>
        private readonly Label _empty;

        /// <summary>シーンの検査など実行中の処理の進捗表示。</summary>
        private readonly Label _progress;

        /// <summary>問題の件数を表示し、該当項目への絞り込みを切り替えるボタン。</summary>
        private readonly ToolbarButton _issues;

        /// <summary>カタログが未選択のときに新規作成を案内する領域。</summary>
        private readonly VisualElement _create;

        /// <summary>実行時の保持要求の線を表示するスイッチ。</summary>
        private readonly Toggle _claims;

        /// <summary>必須の依存を表示するスイッチ。</summary>
        private readonly Toggle _dependencies;

        /// <summary>先読みの候補を表示するスイッチ。</summary>
        private readonly Toggle _preloads;

        /// <summary>公開値への参照と監視を表示するスイッチ。</summary>
        private readonly Toggle _references;

        /// <summary>再生を続けたまま診断表示の更新だけを止めるスイッチ。</summary>
        private readonly ToolbarToggle _freeze;

        /// <summary>再生中の取得結果を固定しているか。</summary>
        internal bool Frozen => _play && _freeze.value;

        /// <summary>ランタイム選択欄の表示順に対応する ID の一覧。</summary>
        private readonly List<Guid> _ids = new();

        /// <summary>選択したランタイムをウィンドウ側の取得元に設定する操作。</summary>
        private readonly Action<Guid> _switch;

        /// <summary>表示を作り直す際に復元するノードの ID。</summary>
        private string _selected;

        /// <summary>詳細欄からたどったノードと表示条件。ゲーム側の保持や画面履歴には影響しない。</summary>
        private readonly List<(string Id, GraphArea Area, string Search, RetentionFocus Focus, GraphRowFilter? Filter)> _trail = new();

        /// <summary>更新後も同じ保持理由の経路を追うための識別情報。</summary>
        private RetentionFocus _focus;

        /// <summary>詳細欄で調査中の一つの保持経路。</summary>
        internal RetentionReason ActiveRoute => _inspector.ActiveRoute;

        /// <summary>再生中の診断モードを表示しているか。</summary>
        private bool _play;

        /// <summary>現在選択されたノードを再取得するための ID。</summary>
        internal string SelectionId => _selected;

        /// <summary>グラフ上でカタログの編集操作を受け付けているか。</summary>
        internal bool Editing => _query.Authoring;

        /// <summary>一覧とグラフ、詳細欄が同時に参照する表示データ。</summary>
        internal GraphDocument Document { get; private set; }

        /// <summary>グラフと詳細の分割ビューを構成し、ツールバーや各タブの操作を接続する。</summary>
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
            _create = top.Append(new ToolbarButton(CreateCatalog)
                { name = "new-catalog", text = "新規", tooltip = "Scene Catalog を作成" });
            _hosts = top.Append(new DropdownField { name = "hosts" });
            AddGraphTools(top);
            top.Part("spacer");
            _freeze = top.Append(new ToolbarToggle { text = "表示を固定", name = "freeze",
                tooltip = "グラフの更新だけを止めます。ゲームの進行には影響しません" });
            _details = top.Append(new ToolbarToggle { text = "詳細", value = true, name = "details",
                tooltip = "選択したシーンの詳細を表示" });
            _search = top.Append(new ToolbarSearchField
                { name = "search", tooltip = "シーン、パス、保持者、理由、公開 ID、コンポーネントやフィールドを検索" });
            ConfigureCommands(top, change, refresh);
            AddAuthoringTools();

            _split = this.DetailSplit("USceneGraph.SelectionPane", 350, 800);
            var main = _split.Part("main");
            var bar = main.Append(new Toolbar { name = "view-options" });
            _area = bar.Append(new DropdownField { name = "area" });
            _claims = Filter(bar, "保持", v => _query.Claims = v, "Run・Hold と成立前の予約を表示", Relation.Lease);
            _dependencies = Filter(bar, "必須", v => _query.Dependencies = v, "必須依存の宣言を表示", Relation.Dependency);
            _preloads = Filter(bar, "先読み", v => _query.Preloads = v, "自動先読みの候補を表示", Relation.Preload);
            _references = Filter(bar, "参照", v => _query.References = v, "保存参照・Require・監視を表示", Relation.Serialized);
            bar.Part("spacer");
            bar.Add(_groups);
            _issues = bar.Append(new ToolbarButton(ToggleIssues) { name = "issues", tooltip = "問題があるノードを表示" });

            var viewport = main.Part("viewport");
            _canvas = viewport.Append(new GraphCanvas(Select, value => _zoom.text = Mathf.RoundToInt(value * 100) + "%"));
            _canvas.OnError = ShowCanvasError;
            _empty = viewport.Line("", "empty");
            _empty.pickingMode = PickingMode.Ignore;
            var bottom = main.Append(new Toolbar { name = "navigation" });
            _progress = bottom.Line("", "counter");
            _counter = bottom.Line("", "counter");
            _counter.name = "match-count";
            bottom.Part("spacer");
            _zoom = AddViewportTools(bottom);
            ConfigureBrowser(bar, bottom);

            _sidebar = _split.Part("sidebar");
            _tabs = _sidebar.Append(new TabView { name = "detail-tabs" });
            _selectionTab = _tabs.Append(new Tab("選択シーン"));
            _worksetTab = _tabs.Append(new Tab("作業セット") { name = "workset-tab" });
            _inspector = _selectionTab.Append(new GraphInspector(Navigate));
            _workset = _worksetTab.Append(new WorksetView(draft ?? new WorksetDraft(),
                SelectedScenes, Jump, refresh));
            ConnectPanels();
        }

        /// <summary>カタログと再生ホストの切り替え、更新の固定、検索を上部のツールバーに接続する。</summary>
        private void ConfigureCommands(Toolbar top, Action<SceneCatalogAsset> change, Action refresh)
        {
            _catalog.RegisterValueChangedCallback(e =>
            {
                var chosen = (SceneCatalogAsset)e.newValue;
                change(chosen);
                if (chosen && !_play) Edit(true);
            });
            _hosts.RegisterValueChangedCallback(e =>
            {
                if (_hosts.index >= 0 && _hosts.index < _ids.Count) _switch(_ids[_hosts.index]);
            });
            _freeze.RegisterValueChangedCallback(e =>
            {
                _hosts.SetEnabled(!e.newValue && _ids.Count > 1);
                if (!e.newValue) refresh();
                _inspector.Show(Document, Document?.Find(_selected));
            });
            var input = _search.Q<TextField>();
            if (input != null) input.textEdition.placeholder = "シーン・保持者・理由";
            _search.RegisterValueChangedCallback(e => Search(e.newValue));
            top.Append(new ToolbarButton(() =>
            {
                _freeze.SetValueWithoutNotify(false);
                refresh();
            }) { name = "refresh", text = "再検査", tooltip = "最新の状態と参照フィールドを確認" });
        }

        /// <summary>GraphView の拡縮、選択範囲への移動、ミニマップ、整列の操作をまとめる。</summary>
        private ToolbarButton AddViewportTools(Toolbar bottom)
        {
            _graphTools = bottom.Part("graph-tools");
            var zoom = _graphTools.Append(new ToolbarButton(_canvas.ActualSize)
                { name = "zoom", text = "100%", tooltip = "選択したシーンを等倍で表示" });
            _graphTools.Append(new ToolbarButton(() => _canvas.FrameSelection()) { text = "選択", tooltip = "選択を中央に表示" });
            _graphTools.Append(new ToolbarButton(_canvas.Overview) { name = "overview", text = "全体表示", tooltip = "全体に合わせる" });
            var map = _graphTools.Append(new ToolbarToggle { text = "ミニマップ", name = "map", tooltip = "グラフ上の現在位置を表示" });
            _canvas.MapVisibilityChanged = map.SetValueWithoutNotify;
            map.RegisterValueChangedCallback(e => _canvas.ToggleMap(e.newValue));
            _graphTools.Append(new ToolbarButton(_canvas.Arrange) { text = "整列", tooltip = "依存順に再配置。編集時は位置をカタログに反映します。" });
            return zoom;
        }

        /// <summary>領域の変更と詳細ペインの開閉を、グラフ、選択表示、作業セットに反映する。</summary>
        private void ConnectPanels()
        {
            _details.RegisterValueChangedCallback(e =>
            {
                if (e.newValue) _split.UnCollapse();
                else _split.CollapseChild(1);
            });
            _area.RegisterValueChangedCallback(e =>
            {
                SetArea((GraphArea)Math.Max(0, _area.index));
                ClearSearch();
                Redraw(false, true);
            });
            foreach (var item in new[] { _tabs.contentContainer, _selectionTab.contentContainer, _worksetTab.contentContainer })
            {
                item.style.flexGrow = 1;
                item.style.minHeight = 0;
            }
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

        /// <summary>キャンバス上の編集エラーを進行表示とウィンドウの通知に反映する。</summary>
        private void ShowCanvasError(string message)
        {
            _progress.text = message;
            _progress.tooltip = message;
            EditorWindow.focusedWindow?.ShowNotification(new GUIContent(message));
        }

        /// <summary>表示中の一覧またはキャンバスから選択したシーンを取得する。</summary>
        private IEnumerable<GraphNode> SelectedScenes() => _browsing ? _table.SelectedScenes() : _canvas.SelectedScenes();

        /// <summary>選択したシーンを作業セットに追加して確認用のタブを開く。</summary>
        internal void AddSelectionToWorkset()
        {
            if (_play) return;
            var nodes = SelectedScenes().ToArray();
            if (nodes.Length == 0) return;
            ShowWorkset();
            _workset.SetMembers(nodes, true);
        }

        /// <summary>作業セットのタブを開き、必要なら指定アセットを選択する。</summary>
        internal void ShowWorkset(SceneWorkset asset = null)
        {
            if (_play) return;
            if (!_details.value) _details.value = true;
            if (asset) _workset.Load(asset);
            _tabs.activeTab = _worksetTab;
            _workset.SetVisible(true);
        }

        /// <summary>現在のカタログと Editor の状態を作業セットのプレビューに反映する。</summary>
        internal void RefreshWorkset() => _workset.Refresh();

        /// <summary>新規カタログを作成して編集対象に設定する。</summary>
        private void CreateCatalog()
        {
            var asset = GraphElements.NewCatalog<SceneCatalogAsset>("新しいカタログ", "SceneCatalog");
            if (asset) _catalog.value = asset;
        }

        /// <summary>関係の種類に対応する表示スイッチを作り、変更時にグラフを更新する。</summary>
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

        /// <summary>編集と再生を切り替え、それぞれで使用できる操作と選択欄を表示する。</summary>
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
            _mode.style.display = play ? DisplayStyle.Flex : DisplayStyle.None;
            _mode.text = "再生中";
            ModeTools(play, asset);
            _freeze.SetValueWithoutNotify(false);
            _freeze.style.display = play ? DisplayStyle.Flex : DisplayStyle.None;
            _catalog.SetValueWithoutNotify(asset);
            _catalog.style.display = play ? DisplayStyle.None : DisplayStyle.Flex;
            _catalog.tooltip = asset ? asset.name : "Scene Catalog";
            bool empty = !play && !asset;
            _create.style.display = empty ? DisplayStyle.Flex : DisplayStyle.None;
            if (empty != ClassListContains("no-catalog"))
            {
                EnableInClassList("no-catalog", empty);
                if (empty) _split.CollapseChild(1);
                else if (_details.value) _split.UnCollapse();
            }
            _hosts.style.display = play && _ids.Count > 1 ? DisplayStyle.Flex : DisplayStyle.None;
            _area.choices = new List<string> { "すべて", "選択の周辺", play ? "保持経路" : "依存経路", "問題のみ" };
            _area.SetValueWithoutNotify(_area.choices[(int)_query.Area]);
        }

        /// <summary>ランタイム一覧と現在の選択を通知の再入なしに反映する。</summary>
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
            _hosts.tooltip = _mode.tooltip = index < 0 ? "Host 待機中" : current.ToString();
            _hosts.style.display = _play && ids.Count > 1 ? DisplayStyle.Flex : DisplayStyle.None;
            _hosts.SetEnabled(!Frozen && ids.Count > 1);
        }

        /// <summary>検査の進捗を表示し、完了後はその領域を隠す。</summary>
        internal void Progress(string text)
        {
            _progress.tooltip = _progress.text = text;
            _counter.style.display = string.IsNullOrEmpty(text) ? DisplayStyle.Flex : DisplayStyle.None;
        }

        /// <summary>直近の取得時点からの経過時間を詳細欄へ渡す。</summary>
        internal void Tick(double sinceSample) => _inspector.Tick(sinceSample);

        /// <summary>新しい取得結果に選択、追跡中の保持理由、編集中のキーを対応付けて表示する。</summary>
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

        /// <summary>表示範囲の変更を選択欄と検索条件に反映する。</summary>
        private void SetArea(GraphArea area)
        {
            _focus = null;
            if (_play && area != GraphArea.All) Tracking(false);
            _query.Area = area;
            _area.SetValueWithoutNotify(_area.choices[(int)area]);
        }

        /// <summary>指定範囲に表示を切り替えてグラフを描画し直す。</summary>
        internal void SetView(GraphArea area)
        {
            SetBrowserVisible(false);
            SetArea(area);
            ClearSearch();
            Redraw(false, true);
        }

        /// <summary>選択された保持原因だけに表示を絞り、その経路を追跡する。</summary>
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

        /// <summary>指定されたノードを表示範囲に入れて選択する。</summary>
        private void Jump(string id)
        {
            Select(id);
            _canvas.Reveal(id);
        }

        /// <summary>現在の表示条件を戻り先として記録してから接続相手へ移動する。</summary>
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

        /// <summary>詳細欄の幅に収まるよう直前の移動先だけを表示し、それ以前の履歴は保持する。</summary>
        private void ShowTrail(VisualElement header, GraphNode current)
        {
            if (_trail.Count == 0) return;
            var bar = header.Append(new Toolbar { name = "inspection-path", tooltip = "詳細欄の移動履歴。選ぶと絞り込みも戻ります。" });
            var crumbs = bar.Append(new ToolbarBreadcrumbs());
            for (int i = Math.Max(0, _trail.Count - 2); i < _trail.Count; i++)
            {
                int index = i;
                var node = Document?.Find(_trail[i].Id);
                if (node != null) crumbs.PushItem(node.Key, () => ReturnTo(index));
            }
            crumbs.PushItem(current.Key);
        }

        /// <summary>指定した調査履歴の位置へ戻り、検索、範囲、追跡中の経路を復元する。</summary>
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

        /// <summary>ユーザーの選択を基準に詳細とグラフを更新する。</summary>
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

        /// <summary>検索語を反映し、一致した項目を表示する。</summary>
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

        /// <summary>検索欄とグラフの検索条件をまとめて空にする。</summary>
        private void ClearSearch()
        {
            _search.SetValueWithoutNotify("");
            _query.Text = "";
        }

        /// <summary>一覧またはグラフと詳細欄を同期し、件数、注意事項、現在有効な操作を更新する。</summary>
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
                plan = Document == null ? null : new GraphLayout(Document, _query, fit && search ? null : node, ActiveRoute);
                if (plan?.Boxes.Count > 0)
                {
                    if (node == null || !plan.Boxes.ContainsKey(node) || (fit && search)) node = plan.First;
                }
                else node = null;
                _canvas.Show(plan, _query, node, reset, fit || wasFocused && _focus == null);
            }
            _selected = node?.Id;
            _inspector.Tracing = !_browsing && _query.Area == GraphArea.Owners && !search;
            var lines = !_browsing && !_inspector.Tracing ? DisplayStyle.Flex : DisplayStyle.None;
            _dependencies.style.display = _preloads.style.display = _references.style.display = lines;
            _claims.style.display = _play ? lines : DisplayStyle.None;
            UpdatePreviewBar();
            _inspector.Show(Document, node);
            int issues = Document?.Issues.Count ?? 0;
            _issues.text = "問題  " + issues;
            bool problems = _browsing ? _table.Filter == GraphRowFilter.Problems : _query.Area == GraphArea.Problems;
            _issues.style.display = issues > 0 || problems ? DisplayStyle.Flex : DisplayStyle.None;
            if (problems) _issues.text = "絞り込み解除";
            bool empty = node == null;
            _empty.style.display = empty ? DisplayStyle.Flex : DisplayStyle.None;
            _empty.text = Document == null ? _play ?
                "UnitySceneHost の生成を待っています\nゲームからシーンを取得すると、ここに保持経路が表示されます。" :
                "カタログを選ぶか「新規」で作成してください。" :
                Document.Scenes.Count == 0 ? _query.Authoring ? "「＋ シーン」を選ぶか、Project からシーンをドロップしてください。" :
                    "「編集」でシーンを追加できます。" :
                "表示条件に一致するノードはありません。";
            _counter.tooltip = _counter.text = _browsing ? ListSummary() :
                plan == null ? "" : plan.Omitted > 0 || plan.OmittedWires > 0 ?
                $"表示外  ノード {plan.Omitted}  接続 {plan.OmittedWires}  (検索で絞り込み)" :
                $"シーン {plan.Boxes.Count(b => !b.Key.IsScope)} / {Document.Scenes.Count}     接続 {plan.Edges.Count}";
            UpdateMatches(plan?.Matches);
        }
    }
}
