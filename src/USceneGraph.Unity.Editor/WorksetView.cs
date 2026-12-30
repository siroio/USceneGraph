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
    /// <summary>選んだシーンと必須依存を現在の構成と比較し、開く前に変更内容を確認する作業セットのタブ。</summary>
    internal sealed class WorksetView : VisualElement
    {
        /// <summary>変更内容の一覧に表示するシーンと操作の可否。</summary>
        private sealed class Row
        {
            /// <summary>グラフでこのシーンを選択するためのキー。</summary>
            internal string Key;

            /// <summary>シーンアセットのパス。未登録のシーンを取り除く場合にも使う。</summary>
            internal string Path;

            /// <summary>追加、維持、未登録、切り替え時に閉じるなどの状態を示す表示名。</summary>
            internal string Status;

            /// <summary>直接指定した項目として作業セットから削除できるか。</summary>
            internal bool CanRemove;
        }

        /// <summary>保存済みアセットまたは一時選択の編集対象。</summary>
        private readonly WorksetDraft _draft;

        /// <summary>Editor の構成変更と直前の構成への復元を担当する操作先。</summary>
        private readonly WorksetSession _session = new();

        /// <summary>グラフや一覧で現在選択されているシーンを取り出す関数。</summary>
        private readonly Func<IEnumerable<GraphNode>> _selected;

        /// <summary>作業セットの行からグラフのシーンへ移る操作。</summary>
        private readonly Action<string> _navigate;

        /// <summary>カタログとシーンの検査結果を再取得する処理。</summary>
        private readonly Action _refresh;

        /// <summary>保存済みの作業セットを選ぶアセット欄。</summary>
        private readonly ObjectField _file;

        /// <summary>現在の選択を作成または保存するボタン。</summary>
        private readonly ToolbarButton _save;

        /// <summary>グラフの選択を既存の作業セットに追加するボタン。</summary>
        private readonly Button _add;

        /// <summary>他のシーンを維持したまま必要なシーンを開くボタン。</summary>
        private readonly Button _open;

        /// <summary>現在のシーン構成を作業セットに切り替えるボタン。</summary>
        private readonly Button _replace;

        /// <summary>直前の構成を確認して復元するボタン。</summary>
        private readonly Button _restore;

        /// <summary>指定した編集先をテスト再生するボタン。</summary>
        private readonly Button _test;

        /// <summary>選択中のシーンキーをウィンドウのテスト操作へ渡す処理。</summary>
        internal Action<string> StartTest;

        /// <summary>選択、グループ、開いているシーンから対象を取り込むメニュー。</summary>
        private readonly ToolbarMenu _take;

        /// <summary>作業セットを開いたときの編集先を選ぶ欄。</summary>
        private readonly DropdownField _active;

        /// <summary>作業セットの差分を行単位で表示する ListView。</summary>
        private readonly ListView _list;

        /// <summary>現在の差分と未登録シーンを含む表示用の行。</summary>
        private readonly List<Row> _rows = new();

        /// <summary>操作結果や切り替えられない理由を知らせるラベル。</summary>
        private readonly Label _status;

        /// <summary>追加、維持、切り替え時に閉じるシーンの件数表示。</summary>
        private readonly Label _summary;

        /// <summary>現在 Editor の編集先となっているシーンの表示。</summary>
        private readonly Label _current;

        /// <summary>必須依存の解決に使う編集用グラフ。</summary>
        private GraphDocument _document;

        /// <summary>このタブで作業セットを選択できるシーンカタログ。</summary>
        private SceneCatalogAsset _catalog;

        /// <summary>現在の差分表示の根拠となる変更予定。</summary>
        private WorksetPlan _plan;

        /// <summary>作業セットの読み込み後に編集先をグラフで一度選択するか。</summary>
        private bool _focusActive;

        /// <summary>差分の確認中に作業セットが編集されていないか照合する変更回数。</summary>
        private int _fileRevision;

        /// <summary>次の表示更新でも残す操作の結果やエラー。</summary>
        private string _notice;

        /// <summary>このウィンドウで作業セットタブを表示しているか。</summary>
        internal bool Visible => _draft.visible;

        /// <summary>作業セットの選択、変更の確認、テスト再生に使う操作欄と差分一覧を組み立てる。</summary>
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

        /// <summary>対象カタログを切り替え、作業セットの選択を同期する。</summary>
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

        /// <summary>保存済みの作業セットを選び、次の表示更新で編集先への移動を予約する。</summary>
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

        /// <summary>新しいグラフから依存とシーンの状態を取得して差分を更新する。</summary>
        internal void Display(GraphDocument document)
        {
            _document = document;
            Refresh();
        }

        /// <summary>タブの表示状態を記録し、開いたときに最新の差分を反映する。</summary>
        internal void SetVisible(bool visible)
        {
            _draft.visible = visible;
            Refresh();
        }

        /// <summary>選択したシーンを作業セットへ追加するか、選択だけで置き換える。</summary>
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

        /// <summary>グラフ上のシーンを Project のシーンアセットへ解決する。</summary>
        private static SceneAsset SceneAssetAt(GraphNode node) => AssetDatabase.LoadAssetAtPath<SceneAsset>(node.Path);

        /// <summary>対象と編集先を一緒に更新し、失敗時は理由をタブに表示する。</summary>
        private void ChangeMembers(IEnumerable<SceneAsset> scenes, SceneAsset active)
        {
            _notice = null;
            var members = scenes.ToArray();
            _draft.Set(members, active ? active : members.FirstOrDefault());
            Refresh();
        }

        /// <summary>保存済みアセットからウィンドウ内の一時選択へ戻る。</summary>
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

        /// <summary>新しい保存先を選ぶか、選択中の作業セットだけを保存する。</summary>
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

        /// <summary>操作結果を表示し、メッセージがない場合は表示領域を隠す。</summary>
        private void Message(string text)
        {
            _status.text = text ?? "";
            _status.tooltip = _status.text;
            _status.style.display = string.IsNullOrEmpty(text) ? DisplayStyle.None : DisplayStyle.Flex;
        }

        /// <summary>シーンへの移動と選択からの削除を行える再利用用の行を作る。</summary>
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

        /// <summary>一覧で再利用した行に最新のシーンと削除可否を割り当てる。</summary>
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

        /// <summary>現在のシーン構成から差分を作り、操作の可否、一覧、注意事項、選択先を更新する。</summary>
        internal void Refresh()
        {
            if (!Visible) return;
            bool mismatch = _draft.File && _draft.File.catalog != _catalog;
            bool present = _catalog && !mismatch && _document != null && _document.Sample == null;
            UpdateCurrentScene();
            bool editable = present && _draft.Writable;
            _plan = present ? WorksetPlan.Build(_document, _draft.Scenes, _draft.Active) : null;
            bool valid = _plan != null && _plan.Errors.Count == 0;
            string blocked = WorksetSession.Blocker();

            UpdateActions(editable, valid, blocked);
            UpdateRows(editable, valid);
            Message(mismatch ? "作業セットのカタログが変更されました。再度開いてください。" :
                !present ? "カタログを選択してください。" : _notice ?? _plan.Errors.FirstOrDefault() ?? blocked);
            if (valid && _focusActive)
            {
                _focusActive = false;
                _navigate("scene/" + _active.value);
            }
        }

        /// <summary>開いているシーンのうち現在の編集先と、選択中の作業セットの保存状態を表示する。</summary>
        private void UpdateCurrentScene()
        {
            var current = SceneManager.GetActiveScene();
            string currentKey = _document?.Scenes.Values.FirstOrDefault(n => n.Path == current.path)?.Key;
            _current.text = "現在の編集先   " + (currentKey ?? current.name ?? "未設定");
            _current.tooltip = current.path;
            _file.SetValueWithoutNotify(_draft.File);
            _fileRevision = _draft.File ? EditorUtility.GetDirtyCount(_draft.File) : 0;
            _save.text = !_draft.File ? "保存…" : EditorUtility.IsDirty(_draft.File) ? "保存 *" : "保存";
        }

        /// <summary>作業セットの編集可否と差分を適用できるかを別々に判定し、テスト起点が必要な理由も示す。</summary>
        private void UpdateActions(bool editable, bool valid, string blocked)
        {
            _add.SetEnabled(editable);
            _take.SetEnabled(editable);
            _save.SetEnabled(editable && valid);
            _open.SetEnabled(valid && blocked == null);
            _replace.SetEnabled(valid && blocked == null);
            _restore.style.display = _session.CanRestore ? DisplayStyle.Flex : DisplayStyle.None;
            _restore.SetEnabled(_session.CanRestore && blocked == null);
            _active.SetEnabled(editable && _plan?.Scenes.Count > 0);
            bool needsStart = _plan != null && !_catalog.testStartScene &&
                _document.Scenes.Values.Any(s => !s.Missing && SceneManager.GetSceneByPath(s.Path).isLoaded);
            _test.SetEnabled(valid && StartTest != null && blocked == null && !needsStart);
            _test.tooltip = needsStart ? "管理シーンを開いたまま試すには「設定」でテスト起点を指定してください。" :
                "編集先を Run で取得します。テスト起点  " + (_catalog && _catalog.testStartScene ? _catalog.testStartScene.name : "通常の再生設定");
        }

        /// <summary>追加、維持、未登録、切り替え時に閉じるシーンを列挙し、編集先の候補と件数を更新する。</summary>
        private void UpdateRows(bool editable, bool valid)
        {
            _active.choices = _plan?.Scenes.Select(n => n.Key).ToList() ?? new List<string>();
            _active.SetValueWithoutNotify(_plan?.Scenes.FirstOrDefault(n => n.Path == _plan.Active)?.Key ?? "");
            _rows.Clear();
            if (_plan != null)
            {
                AddMembers(editable);
                if (valid)
                {
                        foreach (var closing in _plan.Closing)
                        {
                            bool dirty = SceneManager.GetSceneByPath(closing.path).isDirty;
                            _rows.Add(new Row { Path = closing.path, Status = dirty ? "切替で閉じる *" : "切替で閉じる" });
                        }
                }
            }

            _summary.text = valid ? DescribeChanges() : "グラフから選択して追加";
            _list.RefreshItems();
        }

        /// <summary>必須依存により加わったシーンを削除不可とし、カタログ外の項目も修正できるよう一覧に残す。</summary>
        private void AddMembers(bool editable)
        {
            foreach (var scene in _plan.Scenes)
            {
                _rows.Add(new Row
                {
                    Key = scene.Key,
                    Path = scene.Path,
                    CanRemove = editable && !scene.Required,
                    Status = (scene.Required ? "必須  " : "") + (scene.Loaded ? "開いている" : "追加")
                });
            }
            var validPaths = new HashSet<string>(_plan.Scenes.Select(n => n.Path));
            foreach (var asset in _draft.Scenes)
            {
                var path = asset ? AssetDatabase.GetAssetPath(asset) : "";
                if (!validPaths.Contains(path))
                    _rows.Add(new Row { Path = path, Status = "未登録", CanRemove = editable });
            }
        }

        /// <summary>差分がある種類だけを取り上げて、変更件数を一行で表示する。</summary>
        private string DescribeChanges()
        {
            var counts = new List<string>();
            int loaded = _plan.Scenes.Count(s => s.Loaded);
            if (loaded < _plan.Scenes.Count) counts.Add($"追加 {_plan.Scenes.Count - loaded}");
            if (loaded > 0) counts.Add($"開いている {loaded}");
            if (_plan.Closing.Length > 0) counts.Add($"切替で閉じる {_plan.Closing.Length}");
            return string.Join("　", counts);
        }

        /// <summary>置き換えまたは復元によって閉じるシーンを操作前に提示し、続行を確認する。</summary>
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

        /// <summary>確認時と同じ作業セットであることを確認し、プレビューした差分を適用する。</summary>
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

        /// <summary>現在の構成と保存済みの復元先を比較して確認後に戻す。</summary>
        private void Restore()
        {
            var before = EditorSceneManager.GetSceneManagerSetup();
            var target = _session.Previous();
            if (!Confirm(before, target, "戻す")) return;
            bool success = _session.Restore(before, target, out var result);
            Finish(success, result);
        }

        /// <summary>適用結果を表示し、成功時にはグラフの選択を新しい編集先に揃える。</summary>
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
