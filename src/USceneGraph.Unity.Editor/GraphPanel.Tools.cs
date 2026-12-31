using System;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace USceneGraph.Unity.Editor
{
    internal sealed partial class GraphPanel
    {
        /// <summary>カタログの編集モードを切り替えるスイッチ。</summary>
        private ToolbarToggle _edit;

        /// <summary>最新の実行用保持へ選択を追従させるスイッチ。</summary>
        private ToolbarToggle _track;

        /// <summary>詳細ペインの表示と折りたたみを切り替えるスイッチ。</summary>
        private ToolbarToggle _details;

        /// <summary>編集中のカタログを保存するボタン。</summary>
        private ToolbarButton _save;

        /// <summary>直近の実行用保持を示し、そのシーンへ移動するボタン。</summary>
        private ToolbarButton _follow;

        /// <summary>カタログにシーンを追加する検索を開くボタン。</summary>
        private ToolbarButton _addScene;

        /// <summary>カタログ共通の設定欄を開閉するスイッチ。</summary>
        private ToolbarToggle _settings;

        /// <summary>選択したシーンのグループを編集するメニュー。</summary>
        private ToolbarMenu _groups;

        /// <summary>カタログと関連する画面遷移やワールドの定義を開くメニュー。</summary>
        private ToolbarMenu _related;

        /// <summary>テスト起点と先読み制限を編集するツールバー。</summary>
        private Toolbar _authoring;

        /// <summary>先読みの経路をたどる最大段数。</summary>
        private IntegerField _depth;

        /// <summary>先読みで選択するシーン数の上限。</summary>
        private IntegerField _limit;

        /// <summary>必須依存の増分を含む先読み予算の入力欄。単位は MiB。</summary>
        private IntegerField _budget;

        /// <summary>グラフからのテスト再生で最初に開くシーンの指定欄。</summary>
        private ObjectField _testStart;

        /// <summary>追従の候補となる最新の直接の実行要求。</summary>
        private GraphEdge _current;

        /// <summary>現在の編集操作が対象とするシーンカタログ。</summary>
        private SceneCatalogAsset _asset;

        /// <summary>ウィンドウが開始したテストの状態と終了操作を表示する領域。</summary>
        private Toolbar _previewBar;

        /// <summary>テストで実行しているシーン名の表示先。</summary>
        private Label _testName;

        /// <summary>テスト中のシーンと固定した保持を管理するセッション。</summary>
        private readonly GraphPreview _preview = new();

        /// <summary>テスト操作の完了を待つ間に次の操作を重ねないための状態。</summary>
        private bool _busy;

        /// <summary>キーを指定してテスト再生を開始するウィンドウ側の処理。</summary>
        internal Action<string> StartTest
        {
            get => _workset.StartTest;
            set => _workset.StartTest = value;
        }

        /// <summary>ウィンドウを閉じる際にテストを終了するための操作先。</summary>
        internal GraphPreview Preview => _preview;

        /// <summary>カタログ、編集、追跡に関する操作をツールバーへ追加する。</summary>
        private void AddGraphTools(Toolbar bar)
        {
            _related = bar.Append(new ToolbarMenu { name = "linked-assets", text = "カタログ" });
            _related.menu.AppendAction("新規作成…", _ => CreateCatalog());
            _related.menu.AppendAction("Inspector で開く", _ => Selection.activeObject = _asset);
            _related.menu.AppendSeparator();
            _related.menu.AppendAction("画面遷移グラフ", _ => NavigationGraphWindow.Open(_asset.navigation),
                _ => _asset && _asset.navigation ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Disabled);
            _related.menu.AppendAction("ワールドを編集", _ => Selection.activeObject = _asset.world,
                _ => _asset && _asset.world ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Disabled);
            _edit = bar.Append(new ToolbarToggle { name = "edit", text = "編集",
                tooltip = "カタログのシーン、必須依存、先読みと配置を編集します。" });
            _edit.RegisterValueChangedCallback(e => Edit(e.newValue));
            _save = bar.Append(new ToolbarButton(() =>
            {
                if (_canvas.TryEdit(edit => edit.Save())) ShowTools();
            })
                { name = "save", text = "保存", tooltip = "選択中のカタログだけを保存します。" });
            _addScene = bar.Append(new ToolbarButton(() => Choose(null, default, Below(_addScene)))
                { name = "add-scene", text = "＋ シーン", tooltip = "シーンを検索して追加。Project からのドロップにも対応します。" });
            _groups = new ToolbarMenu { name = "groups", text = "グループ" };
            _groups.menu.AppendAction("選択をまとめる", _ => _canvas.GroupSelection());
            _groups.menu.AppendAction("グループから外す", _ => _canvas.UngroupSelection());
            _settings = bar.Append(new ToolbarToggle { text = "設定", name = "settings",
                tooltip = "このカタログのテスト起点と自動先読みの上限を変更します。" });
            _settings.RegisterValueChangedCallback(_ => ShowTools());
            _track = bar.Append(new ToolbarToggle { name = "tracking", text = "追跡", value = true,
                tooltip = "最後に直接 Run を取得した有効なシーンに追従します。別のノードを選ぶと解除します。" });
            _track.RegisterValueChangedCallback(e =>
            {
                Tracking(e.newValue);
                if (e.newValue) Follow();
            });
            _follow = bar.Append(new ToolbarButton(Follow) { name = "current" });
        }

        /// <summary>テスト起点と先読み制限の入力欄を作り、検証付きの編集処理に接続する。</summary>
        private void AddAuthoringTools()
        {
            _previewBar = this.Append(new Toolbar { name = "preview" });
            _previewBar.style.display = DisplayStyle.None;
            _testName = _previewBar.Line("", "counter");
            _previewBar.Part("spacer");
            _previewBar.Append(new ToolbarButton(EndTest) { text = "テスト用ホストを閉じる",
                tooltip = "このウィンドウから取得したシーンを返却します。Play Mode は維持します。" });
            _authoring = this.Append(new Toolbar { name = "authoring" });
            _testStart = _authoring.Append(new ObjectField("テスト起点")
            {
                name = "start-scene", objectType = typeof(SceneAsset), allowSceneObjects = false,
                tooltip = "「テスト再生」でだけ使う起動シーンです。空なら通常の起動設定を使います。"
            });
            _testStart.RegisterValueChangedCallback(e =>
            {
                if (!_canvas.TryEdit(edit => edit.SetTestStartScene((SceneAsset)e.newValue)))
                    _testStart.SetValueWithoutNotify(e.previousValue);
            });
            _authoring.Part("spacer");
            _authoring.Line("自動先読み");
            _depth = Limit("深さ", "depth", "0 で無効。先読みの接続だけをたどる段数です。");
            _limit = Limit("件数", "limit", "同時に選択する先読み候補の上限です。");
            _budget = Limit("予算 MiB", "budget", "必須依存の追加分を含む先読み予算です。");
        }

        /// <summary>先読み制限に使う整数入力欄を作る。</summary>
        private IntegerField Limit(string label, string id, string tip)
        {
            var field = _authoring.Append(new IntegerField(label) { name = id, isDelayed = true, tooltip = tip });
            field.RegisterValueChangedCallback(e =>
            {
                if (!_canvas.TryEdit(edit => edit.SetLimits(_depth.value, _limit.value, _budget.value)))
                    field.SetValueWithoutNotify(e.previousValue);
            });
            return field;
        }

        /// <summary>現在表示しているランタイムがこのウィンドウから始めたテストか。</summary>
        private bool OwnsPreview => _preview.Runtime != null && Document?.Sample?.RuntimeId == _preview.Runtime.RuntimeId;

        /// <summary>選択対象とホストの所有者に応じて、切り替え、固定、デバッグの操作を表示する。</summary>
        private void PreviewControls(VisualElement actions, GraphNode node)
        {
            if (!_play)
            {
                var start = actions.Action("テスト再生", () => StartTest?.Invoke(node.Key),
                    "今回だけ選択シーンを Run で取得します。起動シーンは上部の「設定」で指定します。");
                start.name = "test-play";
                start.SetEnabled(Document?.Catalog != null && StartTest != null);
                return;
            }
            if (Document?.Sample == null || (!OwnsPreview && !node.DebugOnly)) return;
            if (Frozen)
            {
                actions.Line("表示を固定中。解除すると操作できます。");
                return;
            }
            if (node.DebugOnly)
            {
                var runtime = Document.Sample.RuntimeId;
                var active = _preview.Debugging(runtime, node.Key);
                var button = actions.Action(active ? "デバッグ解除" : "デバッグ追加",
                    () => TestAction(() => _preview.ToggleDebugAsync(runtime, node.Key)),
                    "選択したホストに、このウィンドウ専用の Run を追加または返却します。");
                button.name = "debug-scene";
                button.SetEnabled(!_busy);
                return;
            }
            actions.Action("ここへ移動", () =>
            {
                Tracking(true);
                TestAction(() => _preview.SwitchAsync(node.Key));
            }, "このシーンの Run 取得後に前の Run を返します。").SetEnabled(!_busy && _preview.Current != node.Key);
            actions.Action(_preview.Pinned(node.Key) ? "Hold を返却" : "Hold を追加",
                () => TestAction(() => _preview.TogglePinAsync(node.Key)), "自動先読みとは別に保持します。")
                .SetEnabled(!_busy);
        }

        /// <summary>テストの実行対象と操作の可否を最新の状態に揃える。</summary>
        private void UpdatePreviewBar()
        {
            _previewBar.style.display = OwnsPreview ? DisplayStyle.Flex : DisplayStyle.None;
            _testName.tooltip = _testName.text = "テスト再生   " + (_preview.Current ?? "準備中") + (_busy ? "    処理中" : "");
        }

        /// <summary>選択シーンとカタログを指定してテストセッションを開始する。</summary>
        internal void BeginTest(SceneCatalogAsset asset, string key) => TestAction(() => _preview.StartAsync(asset, key));

        /// <summary>テスト用に取得した保持を手放してセッションを終了する。</summary>
        internal async void EndTest()
        {
            try { await _preview.StopAsync(); }
            catch (Exception error) { if (Application.isPlaying) _canvas.OnError(error.Message); }
            UpdatePreviewBar();
        }

        /// <summary>テスト操作の重複を防ぎ、成否にかかわらず操作後に表示を更新する。</summary>
        private async void TestAction(Func<Task> execute)
        {
            if (_busy || !_play || !Application.isPlaying) return;
            _busy = true;
            try
            {
                var task = execute();
                UpdatePreviewBar();
                await task;
            }
            catch (Exception error)
            {
                if (Application.isPlaying) _canvas.OnError(error.GetBaseException().Message);
            }
            finally
            {
                _busy = false;
                UpdatePreviewBar();
                if (_play && Application.isPlaying) _inspector.Show(Document, Document?.Find(_selected));
            }
        }

        /// <summary>現在の編集状態と表示モードで使えるツールだけを表示する。</summary>
        private void ShowTools()
        {
            var display = _query.Authoring ? DisplayStyle.Flex : DisplayStyle.None;
            _addScene.style.display = _settings.style.display = _save.style.display = display;
            _groups.style.display = _browsing ? DisplayStyle.None : display;
            _authoring.style.display = _settings.value ? display : DisplayStyle.None;
            _save.text = _asset && EditorUtility.IsDirty(_asset) ? "保存 *" : "保存";
            _inspector.EditControls = _query.Authoring ? EditControls : null;
        }

        /// <summary>モード変更に応じて操作の表示とカタログの各設定値を同期する。</summary>
        private void ModeTools(bool play, SceneCatalogAsset asset)
        {
            if (play || asset != _asset || !asset)
            {
                _pendingSelection = null;
                ClearSearch();
                _settings.SetValueWithoutNotify(false);
                _query.Authoring = false;
                _edit.SetValueWithoutNotify(false);
                _edit.text = "編集";
                _canvas.SetAuthoring(null);
                _asset = asset;
            }
            _related.style.display = _edit.style.display = !play && asset ? DisplayStyle.Flex : DisplayStyle.None;
            bool writable = GraphElements.CanEdit(asset);
            _edit.SetEnabled(writable && !play);
            _edit.tooltip = asset && !writable ? "カタログは読み取り専用です。" : "シーン、必須依存、先読みと配置を編集します。";
            if (!writable && _query.Authoring) Edit(false);
            ShowTools();
            _track.style.display = _follow.style.display = play ? DisplayStyle.Flex : DisplayStyle.None;
            if (play) Tracking(true);
            if (asset && !play)
            {
                Sync(_testStart, (UnityEngine.Object)asset.testStartScene);
                Sync(_depth, asset.preloadDepth);
                Sync(_limit, asset.maxPreloads);
                Sync(_budget, asset.preloadBudgetMiB);
            }
        }

        /// <summary>実行対象への自動追従を切り替える。</summary>
        private void Tracking(bool enabled)
        {
            _track.SetValueWithoutNotify(enabled);
            _track.text = enabled ? "追跡 ON" : "追跡 OFF";
            RefreshFollowButton();
        }

        /// <summary>追跡中は直近の取得元も表示し、別の項目を調べる間は移動先だけを示す。</summary>
        private void RefreshFollowButton()
        {
            _follow.SetEnabled(_current != null);
            if (_current == null)
            {
                _follow.tooltip = _follow.text = "Run 待機中";
                return;
            }
            var owner = _current.From.Path;
            var key = _current.To.Key;
            _follow.text = _track.value ? $"直近の Run　{key}　{owner}" : $"直近の Run　{key}";
            _follow.tooltip = $"{owner} → {key}\n{_current.Demand.Reason}\nクリックでこのシーンへ移動";
        }

        /// <summary>編集の可否を確かめ、入力欄とグラフ上の編集操作をまとめて切り替える。</summary>
        internal void Edit(bool enable)
        {
            _query.Authoring = enable && !_play && _asset && _edit.enabledSelf;
            _edit.SetValueWithoutNotify(_query.Authoring);
            _edit.text = _query.Authoring ? "編集中" : "編集";
            _canvas.SetAuthoring(_query.Authoring ? new SceneGraphAuthoring(_asset) : null);
            ShowTools();
            if (_query.Authoring && !_details.value) _details.value = true;
            Redraw(false, true);
        }

        /// <summary>最新の直接取得を追従対象として記録し、表示位置を移す必要があるか判定する。</summary>
        private bool UpdateTracking(GraphDocument doc, bool reset)
        {
            if (!_play) return false;
            var previous = _current;
            _current = doc?.LatestRun;
            RefreshFollowButton();
            if (_current == null || !_track.value || (!reset && previous?.Demand.LeaseId == _current.Demand.LeaseId))
                return false;
            _selected = _current.To.Id;
            ClearSearch();
            if (_query.Area == GraphArea.Problems && !_current.To.IsProblem)
            {
                _query.Area = GraphArea.All;
                _area.SetValueWithoutNotify(_area.choices[0]);
            }
            return true;
        }

        /// <summary>自動追従の有無にかかわらず直近の実行対象へ移動する。</summary>
        private void Follow()
        {
            if (_current == null) return;
            Select(_current.To.Id);
            _canvas.Reveal(_current.To.Id);
        }
    }
}
