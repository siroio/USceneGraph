using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.UIElements;
using UnityEngine.UIElements;
using UnityEngine.SceneManagement;

namespace USceneGraph.Unity.Editor
{
    internal sealed class WorksetView : VisualElement
    {
        private sealed class Row
        {
            internal string Key, Path, Status;
            internal bool CanRemove;
        }

        private readonly WorksetDraft _draft;
        private readonly WorksetSession _session = new();
        private readonly Func<IEnumerable<GraphNode>> _selected;
        private readonly Action<string> _navigate;
        private readonly Action _refresh;
        private readonly ObjectField _file;
        private readonly ToolbarButton _save;
        private readonly Button _add, _open, _replace, _restore, _test;
        internal Action<string> StartTest;
        private readonly ToolbarMenu _take;
        private readonly DropdownField _active;
        private readonly ListView _list;
        private readonly List<Row> _rows = new();
        private readonly Label _status, _summary, _current;
        private GraphDocument _document;
        private SceneCatalogAsset _catalog;
        private WorksetPlan _plan;
        private bool _focusActive;
        private int _fileRevision;
        private string _notice;
        internal bool Visible => _draft.visible;

        internal WorksetView(WorksetDraft draft, Func<IEnumerable<GraphNode>> selected, Action<string> navigate,
            Action refresh)
        {
            name = "workset";
            _draft = draft;
            _focusActive = draft.File;
            _selected = selected;
            _navigate = navigate;
            _refresh = refresh;
            var bar = this.Append(new Toolbar());
            _file = bar.Append(new ObjectField { name = "workset-asset", objectType = typeof(SceneWorkset),
                allowSceneObjects = false, tooltip = "このカタログの作業セット。他のカタログは Project でダブルクリックして開けます。" });
            _file.RegisterValueChangedCallback(e => Load((SceneWorkset)e.newValue));
            bar.Append(new ToolbarButton(NewDraft)
                { text = "新規", tooltip = "保存先を指定していない空の作業セットに切り替えます。" });
            _save = bar.Append(new ToolbarButton(Save) { name = "workset-save", text = "保存" });

            var tools = this.Part("workset-tools");
            _add = tools.Action("選択を追加", () => SetMembers(_selected(), true),
                "グラフで選択したシーンやグループを追加します。");
            _add.name = "workset-add";
            _take = tools.Append(new ToolbarMenu { text = "取り込み", name = "workset-import" });
            _take.menu.AppendAction("選択で置き換える", _ => SetMembers(_selected(), false));
            _take.menu.AppendAction("選択中のグループで置き換える", _ =>
            {
                var groups = _selected().Select(n => n.Layout.group).Where(g => !string.IsNullOrWhiteSpace(g)).ToHashSet();
                SetMembers(_document.Scenes.Values.Where(n => groups.Contains(n.Layout.group)), false);
            });
            _take.menu.AppendAction("開いている登録シーンで置き換える", _ =>
                SetMembers(_document.Scenes.Values.Where(n => !n.Missing &&
                    SceneManager.GetSceneByPath(n.Path).isLoaded), false));
            _current = this.Line("", "workset-current");
            var destination = this.Part("workset-destination");
            _active = destination.Append(new DropdownField("編集先") { name = "workset-active",
                tooltip = "Active Scene にして、新しい GameObject の配置先にします。" });
            _active.RegisterValueChangedCallback(e =>
            {
                if (!string.IsNullOrEmpty(e.newValue) &&
                    _document?.Scenes.TryGetValue(e.newValue, out var selectedNode) == true)
                {
                    ChangeMembers(_draft.Scenes, SceneAssetAt(selectedNode));
                    _navigate(selectedNode.Id);
                }
            });
            _test = destination.Action("テスト再生", () => StartTest?.Invoke(_active.value));
            _test.name = "workset-test";
            _summary = this.Line("", "workset-summary");
            _list = this.Append(new ListView(_rows, 27, MakeRow, BindRow)
            {
                name = "workset-list", selectionType = SelectionType.None,
                showAlternatingRowBackgrounds = AlternatingRowBackground.ContentOnly
            });
            _status = this.Line("", "workset-status");
            var buttons = this.Part("workset-tools");
            _open = buttons.Action("追加で開く", () => Apply(true), "今のシーンを残して、不足分を開きます。");
            _open.name = "workset-open";
            _replace = buttons.Action("切り替える…", () => Apply(false), "セット外のシーンを閉じます。");
            _replace.name = "workset-switch";
            _restore = this.Action("前の構成に戻す…", Restore, "順序、ロード状態、編集先を前回の操作前に戻します。");
            _restore.name = "workset-restore";
        }

        internal void UseCatalog(SceneCatalogAsset asset)
        {
            if (_catalog != asset)
            {
                _document = null;
                _notice = null;
            }
            _catalog = asset;
            _draft.UseCatalog(asset);
        }

        internal void Load(SceneWorkset asset)
        {
            try { _draft.Load(asset); }
            catch (InvalidOperationException)
            {
                _file.SetValueWithoutNotify(_draft.File);
                Message("別のカタログの作業セットです。Project でダブルクリックしてください。");
                return;
            }
            _focusActive = asset;
            _notice = null;
            Refresh();
        }

        internal void Display(GraphDocument document)
        {
            _document = document;
            Refresh();
        }

        internal void SetVisible(bool visible)
        {
            _draft.visible = visible;
            Refresh();
        }

        internal void SetMembers(IEnumerable<GraphNode> nodes, bool append)
        {
            if (!_draft.Writable || _draft.File && _draft.File.catalog != _catalog)
            {
                Message("作業セットは読み取り専用です。");
                return;
            }
            var added = nodes.Select(SceneAssetAt).Where(scene => scene).Distinct().ToArray();
            if (added.Length == 0)
            {
                Message("対象のシーンを選択してください。");
                return;
            }
            ChangeMembers(append ? _draft.Scenes.Concat(added) : added,
                append && _draft.Active ? _draft.Active : added[0]);
        }

        private static SceneAsset SceneAssetAt(GraphNode node) => AssetDatabase.LoadAssetAtPath<SceneAsset>(node.Path);

        private void ChangeMembers(IEnumerable<SceneAsset> scenes, SceneAsset active)
        {
            _notice = null;
            var members = scenes.ToArray();
            _draft.Set(members, active ? active : members.FirstOrDefault());
            Refresh();
        }

        private void NewDraft()
        {
            if (!_draft.File && _draft.Scenes.Length > 0 &&
                !EditorUtility.DisplayDialog("作業セット", "現在の下書きをクリアしますか？", "クリア", "キャンセル")) return;
            _draft.Load(null);
            _draft.Set(Array.Empty<SceneAsset>(), null);
            _notice = null;
            _focusActive = false;
            Refresh();
        }

        private void Save()
        {
            if (_draft.File) AssetDatabase.SaveAssetIfDirty(_draft.File);
            else
            {
                var path = EditorUtility.SaveFilePanelInProject("作業セットを保存", "SceneWorkset", "asset",
                    "共有する作業セットの保存先を選んでください。");
                if (string.IsNullOrEmpty(path)) return;
                _draft.Create(path);
            }
            Refresh();
        }

        private void Message(string text)
        {
            _status.text = text ?? "";
            _status.tooltip = _status.text;
            _status.style.display = string.IsNullOrEmpty(text) ? DisplayStyle.None : DisplayStyle.Flex;
        }

        private VisualElement MakeRow()
        {
            var row = new VisualElement();
            row.AddToClassList("workset-item");
            row.Action("", () =>
            {
                if (row.userData is Row r && r.Key != null) _navigate("scene/" + r.Key);
            }).name = "jump";
            row.Line("").name = "state";
            row.Action("外す", () =>
            {
                if (row.userData is not Row item || !item.CanRemove) return;
                bool Keep(SceneAsset scene) => (scene ? AssetDatabase.GetAssetPath(scene) : "") != item.Path;
                ChangeMembers(_draft.Scenes.Where(Keep), Keep(_draft.Active) ? _draft.Active : null);
            }, "作業セットから外します。シーンファイルは残ります。").name = "remove";
            return row;
        }

        private void BindRow(VisualElement row, int index)
        {
            var item = _rows[index];
            row.userData = item;
            var jump = row.Q<Button>("jump");
            jump.text = item.Key ?? (item.Path.Length == 0 ? "Missing" : Path.GetFileNameWithoutExtension(item.Path));
            jump.tooltip = item.Path;
            jump.SetEnabled(item.Key != null);
            row.Q<Label>("state").text = item.Status;
            row.Q<Button>("remove").style.visibility = item.CanRemove ? Visibility.Visible : Visibility.Hidden;
        }

        internal void Refresh()
        {
            if (!Visible) return;
            bool mismatch = _draft.File && _draft.File.catalog != _catalog;
            bool present = _catalog && !mismatch && _document != null && _document.Sample == null;
            var current = SceneManager.GetActiveScene();
            string currentKey = _document?.Scenes.Values.FirstOrDefault(n => n.Path == current.path)?.Key;
            _current.text = "現在の編集先   " + (currentKey ?? current.name ?? "未設定");
            _current.tooltip = current.path;
            _file.SetValueWithoutNotify(_draft.File);
            _fileRevision = _draft.File ? EditorUtility.GetDirtyCount(_draft.File) : 0;
            bool editable = present && _draft.Writable;
            _add.SetEnabled(editable);
            _take.SetEnabled(editable);
            _save.text = !_draft.File ? "保存…" : EditorUtility.IsDirty(_draft.File) ? "保存 *" : "保存";
            _plan = present ? WorksetPlan.Build(_document, _draft.Scenes, _draft.Active) : null;
            bool valid = _plan != null && _plan.Errors.Count == 0;
            _save.SetEnabled(editable && valid);
            string blocked = WorksetSession.Blocker();
            _open.SetEnabled(valid && blocked == null);
            _replace.SetEnabled(valid && blocked == null);
            _restore.SetEnabled(_session.CanRestore && blocked == null);
            _active.SetEnabled(editable && _plan?.Scenes.Count > 0);
            bool needsStart = present && !_catalog.testStartScene &&
                _document.Scenes.Values.Any(s => !s.Missing && SceneManager.GetSceneByPath(s.Path).isLoaded);
            _test.SetEnabled(valid && StartTest != null && blocked == null && !needsStart);
            _test.tooltip = needsStart ? "管理シーンを開いたまま試すには「設定」でテスト起点を指定してください。" :
                "編集先を Run で取得します。テスト起点  " + (_catalog && _catalog.testStartScene ? _catalog.testStartScene.name : "通常の再生設定");
            _active.choices = _plan?.Scenes.Select(n => n.Key).ToList() ?? new List<string>();
            _active.SetValueWithoutNotify(_plan?.Scenes.FirstOrDefault(n => n.Path == _plan.Active)?.Key ?? "");
            _rows.Clear();
            if (present)
            {
                foreach (var scene in _plan.Scenes)
                    _rows.Add(new Row { Key = scene.Key, Path = scene.Path, CanRemove = editable && !scene.Required,
                        Status = (scene.Required ? "必須  " : "") + (scene.Loaded ? "開いている" : "追加") });
                var validPaths = new HashSet<string>(_plan.Scenes.Select(n => n.Path));
                foreach (var asset in _draft.Scenes)
                {
                    var path = asset ? AssetDatabase.GetAssetPath(asset) : "";
                    if (!validPaths.Contains(path))
                        _rows.Add(new Row { Path = path, Status = "未登録", CanRemove = editable });
                }
                if (valid)
                    foreach (var closing in _plan.Closing)
                    {
                        bool dirty = SceneManager.GetSceneByPath(closing.path).isDirty;
                        _rows.Add(new Row { Path = closing.path, Status = dirty ? "切替で閉じる *" : "切替で閉じる" });
                    }
            }
            _summary.text = valid ? $"追加 {_plan.Scenes.Count(s => !s.Loaded)}   開いている {_plan.Scenes.Count(s => s.Loaded)}   切替で閉じる {_plan.Closing.Length}" :
                "グラフから選択して追加";
            _list.RefreshItems();
            Message(mismatch ? "作業セットのカタログが変更されました。再度開いてください。" :
                !present ? "カタログを選択してください。" : _notice ?? _plan.Errors.FirstOrDefault() ?? blocked);
            if (valid && _focusActive)
            {
                _focusActive = false;
                _navigate("scene/" + _active.value);
            }
        }

        private static bool Confirm(SceneSetup[] current, SceneSetup[] next, string action)
        {
            var paths = WorksetSession.Closing(current, next).Select(s => s.path +
                (SceneManager.GetSceneByPath(s.path).isDirty ? "  (未保存)" : "")).ToArray();
            var active = next.FirstOrDefault(s => s.isActive)?.path;
            string summary = $"編集先  {active}\n\n閉じる・アンロードするシーン  {paths.Length} 件";
            if (paths.Length != 0) summary += "\n" + string.Join("\n", paths) +
                "\n\n未保存の変更は別途確認します。破棄した内容は復元できません。";
            return EditorUtility.DisplayDialog("作業セット", summary, action, "キャンセル");
        }

        private void Apply(bool additive)
        {
            var preview = _plan;
            if (preview == null || !additive && !Confirm(preview.Before, preview.Target(false), "切り替える")) return;
            if (preview != _plan || (_draft.File && _fileRevision != EditorUtility.GetDirtyCount(_draft.File)))
            {
                Finish(false, "作業セットが変更されました。差分を再確認してください。");
                return;
            }
            bool success = _session.Apply(preview, additive, out var result);
            Finish(success, result);
        }

        private void Restore()
        {
            var before = EditorSceneManager.GetSceneManagerSetup();
            var target = _session.Previous();
            if (!Confirm(before, target, "戻す")) return;
            bool success = _session.Restore(before, target, out var result);
            Finish(success, result);
        }

        private void Finish(bool success, string result)
        {
            _notice = success ? null : result;
            Refresh();
            if (success)
            {
                var scene = SceneManager.GetActiveScene();
                var node = _document?.Scenes.Values.FirstOrDefault(n => n.Path == scene.path);
                if (node != null) _navigate(node.Id);
            }
            _refresh();
        }
    }
}
