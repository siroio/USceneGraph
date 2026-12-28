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
        private ToolbarToggle _edit, _track, _details;
        private ToolbarButton _save, _follow;
        private Toolbar _authoring;
        private IntegerField _depth, _limit, _budget;
        private ObjectField _testStart;
        private GraphEdge _current;
        private SceneCatalogAsset _asset;
        private Toolbar _previewBar;
        private Label _testName;
        private readonly GraphPreview _preview = new();
        private bool _busy;
        internal Action<string> StartTest;
        internal GraphPreview Preview => _preview;

        private void AddGraphTools(Toolbar bar)
        {
            _edit = bar.Append(new ToolbarToggle { name = "edit", text = "編集",
                tooltip = "カタログのシーン、必須依存、先読みと配置を編集します。" });
            _edit.RegisterValueChangedCallback(e => Edit(e.newValue));
            _save = bar.Append(new ToolbarButton(() => _canvas.TryEdit(edit => edit.Save()))
                { name = "save", text = "保存", tooltip = "選択中のカタログだけを保存します。" });
            _track = bar.Append(new ToolbarToggle { name = "tracking", text = "追跡", value = true,
                tooltip = "最後に直接 Run を取得した有効なシーンに追従します。別のノードを選ぶと解除します。" });
            _track.RegisterValueChangedCallback(e =>
            {
                Tracking(e.newValue);
                if (e.newValue) Follow();
            });
            _follow = bar.Append(new ToolbarButton(Follow) { name = "current" });
        }

        private void AddAuthoringTools()
        {
            _previewBar = this.Append(new Toolbar { name = "preview" });
            _previewBar.style.display = DisplayStyle.None;
            _testName = _previewBar.Line("");
            _previewBar.Part("spacer");
            _previewBar.Append(new ToolbarButton(EndTest) { text = "テスト用ホストを閉じる",
                tooltip = "このウィンドウから取得したシーンを返却します。Play Mode は維持します。" });
            _authoring = this.Append(new Toolbar { name = "authoring" });
            var add = _authoring.Append(new ObjectField("追加")
            {
                name = "add-scene", objectType = typeof(SceneAsset), allowSceneObjects = false,
                tooltip = "シーンを指定するか、Project からグラフにドロップします。"
            });
            add.RegisterValueChangedCallback(e =>
            {
                if (e.newValue is not SceneAsset scene) return;
                var nodes = _canvas.nodes.ToList();
                float x = nodes.Count == 0 ? 0 : nodes.Max(n => n.GetPosition().xMax) + 100;
                _canvas.TryEdit(edit => edit.AddScene(scene, new Vector2(x, 0)));
                add.SetValueWithoutNotify(null);
            });
            _authoring.Append(new ToolbarButton(() => _canvas.GroupSelection()) { text = "グループ化",
                tooltip = "選択したノードをまとめます。タイトルをダブルクリックで変更できます。" });
            _authoring.Append(new ToolbarButton(() => _canvas.UngroupSelection()) { text = "解除",
                tooltip = "選択したノードをグループから外します。" });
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

        private bool OwnsPreview => _preview.Runtime != null && Document?.Sample?.RuntimeId == _preview.Runtime.RuntimeId;

        private void PreviewControls(VisualElement actions, GraphNode node)
        {
            if (!_play)
            {
                actions.Action("テスト再生", () => StartTest?.Invoke(node.Key),
                    "テスト起点を指定すると、その起動シーンから今回だけ再生します。選択シーンを Run で取得します。")
                    .SetEnabled(Document?.Catalog != null && StartTest != null);
                return;
            }
            if (!OwnsPreview) return;
            actions.Action("ここへ移動", () =>
            {
                Tracking(true);
                TestAction(() => _preview.SwitchAsync(node.Key));
            }, "このシーンの Run 取得後に前の Run を返します。").SetEnabled(!_busy && _preview.Current != node.Key);
            actions.Action(_preview.Pinned(node.Key) ? "Hold を返却" : "Hold を追加",
                () => TestAction(() => _preview.TogglePinAsync(node.Key)), "自動先読みとは別に保持します。")
                .SetEnabled(!_busy);
        }

        private void UpdatePreviewBar()
        {
            _previewBar.style.display = OwnsPreview ? DisplayStyle.Flex : DisplayStyle.None;
            _testName.text = "テスト再生   " + (_preview.Current ?? "準備中") + (_busy ? "    処理中" : "");
        }

        internal void BeginTest(SceneCatalogAsset asset, string key) => TestAction(() => _preview.StartAsync(asset, key));
        internal async void EndTest()
        {
            try { await _preview.StopAsync(); }
            catch (Exception error) { if (Application.isPlaying) _canvas.OnError(error.Message); }
            UpdatePreviewBar();
        }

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

        private void ModeTools(bool play, SceneCatalogAsset asset)
        {
            if (play || asset != _asset || !asset)
            {
                _query.Authoring = false;
                _edit.SetValueWithoutNotify(false);
                _edit.text = "編集";
                _canvas.SetAuthoring(null);
                _asset = asset;
            }
            _edit.style.display = play ? DisplayStyle.None : DisplayStyle.Flex;
            _edit.SetEnabled(asset && !play);
            _authoring.style.display = _save.style.display = _query.Authoring ? DisplayStyle.Flex : DisplayStyle.None;
            _track.style.display = _follow.style.display = play ? DisplayStyle.Flex : DisplayStyle.None;
            if (play) Tracking(true);
            if (asset && !play)
            {
                _testStart.SetValueWithoutNotify(asset.testStartScene);
                _depth.SetValueWithoutNotify(asset.preloadDepth);
                _limit.SetValueWithoutNotify(asset.maxPreloads);
                _budget.SetValueWithoutNotify(asset.preloadBudgetMiB);
            }
        }

        private void Tracking(bool enabled)
        {
            _track.SetValueWithoutNotify(enabled);
            _track.text = enabled ? "追跡 ON" : "追跡 OFF";
        }

        internal void Edit(bool enable)
        {
            _query.Authoring = enable && !_play && _asset;
            _edit.SetValueWithoutNotify(_query.Authoring);
            _edit.text = _query.Authoring ? "編集中" : "編集";
            _canvas.SetAuthoring(_query.Authoring ? new SceneGraphAuthoring(_asset) : null);
            _authoring.style.display = _save.style.display = _query.Authoring ? DisplayStyle.Flex : DisplayStyle.None;
            Redraw(false, true);
        }

        private bool UpdateTracking(GraphDocument doc, bool reset)
        {
            if (!_play) return false;
            var previous = _current;
            _current = doc?.LatestRun;
            _follow.SetEnabled(_current != null);
            _follow.text = _current == null ? "Run 待機中" : _current.To.Key + "   " + _current.From.Path;
            _follow.tooltip = _current?.Demand.Reason;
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

        private void Follow()
        {
            if (_current == null) return;
            Select(_current.To.Id);
            _canvas.Reveal(_current.To.Id);
        }
    }
}
