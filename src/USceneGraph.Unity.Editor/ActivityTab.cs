using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine.UIElements;
using USceneGraph.Navigation;
using USceneGraph.Streaming;

namespace USceneGraph.Unity.Editor
{
    /// <summary>画面履歴またはワールドの状態を診断結果から表示するタブ。表示用の行はゲームのオブジェクトを保持しない。</summary>
    internal sealed class ActivityTab
    {
        /// <summary>Inspector 側のタブ列に差し込む UI Toolkit のタブ。</summary>
        internal Tab Page { get; }

        /// <summary>一覧が表す内容を示す見出し。</summary>
        private readonly Label _head;

        /// <summary>現在の遷移やストリーミングの概況を表示するラベル。</summary>
        private readonly Label _state;

        /// <summary>操作の失敗など注意が必要な状態を表示するラベル。</summary>
        private readonly Label _warning;

        /// <summary>表示範囲にある行の生成と再利用を担う ListView。</summary>
        private readonly ListView _list;

        /// <summary>画面一覧と遷移履歴を切り替えるスイッチ。</summary>
        private readonly Toggle _history;

        /// <summary>最後の診断から組み立てた遷移履歴の表示値。</summary>
        private readonly List<(string Title, string Detail, string Target)> _events = new();

        /// <summary>指定されたシーンをグラフで選択する操作。</summary>
        private readonly Action<string> _go;

        /// <summary>項目名、詳細、移動先の ID だけを保持する一覧。</summary>
        private readonly List<(string Title, string Detail, string Target)> _rows = new();

        /// <summary>更新中の一覧で次に書き込む行番号。</summary>
        private int _next;

        /// <summary>前回の表示から行の内容や件数が変わったか。</summary>
        private bool _changed;

        /// <summary>タブと一覧を作り、行からグラフへ移動する操作を登録する。</summary>
        internal ActivityTab(string title, string id, Action<string> go)
        {
            _go = go;
            Page = new Tab(title) { name = id + "-tab" };
            Page.contentContainer.style.flexGrow = 1;
            Page.contentContainer.style.minHeight = 0;
            Page.AddToClassList("activity");
            var header = Page.Part("activity-header");
            _head = header.Line("", "scene-title");
            _head.name = id + "-summary";
            _state = Page.Line("");
            _warning = Page.Line("", "status");
            _list = Page.Append(new ListView
            {
                name = id + "-list", fixedItemHeight = 54, selectionType = SelectionType.None,
                showAlternatingRowBackgrounds = AlternatingRowBackground.ContentOnly,
                makeItem = MakeRow, bindItem = BindRow, itemsSource = _rows
            });
            _list.style.flexGrow = 1;
            _list.style.minHeight = 0;
            if (id == "stack")
            {
                _history = header.Append(new Toggle { name = "stack-history", text = "遷移履歴" });
                _history.RegisterValueChangedCallback(e =>
                {
                    _list.itemsSource = e.newValue ? _events : _rows;
                    if (_list.itemsSource.Count > 0) _list.ScrollToItem(0);
                });
            }
        }

        /// <summary>ListView が再利用する一行分のラベルと移動操作を作る。</summary>
        private VisualElement MakeRow()
        {
            var row = new VisualElement();
            row.AddToClassList("activity-row");
            var button = row.Action("", () => { if (row.userData is string target) _go(target); });
            button.enableRichText = false;
            row.Line("");
            row.Line("");
            return row;
        }

        /// <summary>再利用した行に現在の一覧の値と移動先を割り当てる。</summary>
        private void BindRow(VisualElement row, int index)
        {
            var item = (_history?.value == true ? _events : _rows)[index];
            row.userData = item.Target;
            var button = (Button)row[0];
            button.text = item.Title;
            button.style.display = item.Target != null ? DisplayStyle.Flex : DisplayStyle.None;
            row[1].style.display = item.Target != null ? DisplayStyle.None : DisplayStyle.Flex;
            ((Label)row[1]).text = item.Title;
            ((Label)row[2]).text = item.Detail;
            row.tooltip = button.tooltip = item.Title + "\n" + item.Detail +
                (item.Target == null ? "" : "\n選択シーンで保持経路を確認");
        }

        /// <summary>今回の取得結果を画面または区画の次の行に反映する。</summary>
        private void Add(string title, string detail, string target = null)
        {
            UpdateRow(_rows, _next, (title, detail, target));
            _next++;
        }

        /// <summary>状態と履歴のどちらも前回と異なる行だけを置き換え、一覧の更新を一回にまとめる。</summary>
        private void UpdateRow(List<(string Title, string Detail, string Target)> rows, int index,
            (string Title, string Detail, string Target) item)
        {
            if (index == rows.Count) rows.Add(item);
            else if (rows[index].Equals(item)) return;
            else rows[index] = item;
            _changed = true;
        }

        /// <summary>前回より表示件数が減った場合に、今回の取得結果に含まれない末尾の行を取り除く。</summary>
        private void TrimRows(List<(string Title, string Detail, string Target)> rows, int count)
        {
            if (rows.Count <= count) return;
            rows.RemoveRange(count, rows.Count - count);
            _changed = true;
        }

        /// <summary>余った行を削除し、警告と更新が必要な一覧を反映する。</summary>
        private void Finish(string warning)
        {
            _state.style.display = string.IsNullOrEmpty(_state.text) ? DisplayStyle.None : DisplayStyle.Flex;
            _warning.text = warning ?? "";
            _warning.style.display = string.IsNullOrEmpty(warning) ? DisplayStyle.None : DisplayStyle.Flex;
            TrimRows(_rows, _next);
            if (_changed) _list.RefreshItems();
            _changed = false;
            _next = 0;
        }

        /// <summary>画面履歴、入力先、遷移の進捗をシーンの選択先に対応付けて表示する。</summary>
        internal void Show(NavigationSnapshot sample, GraphDocument graph)
        {
            var input = sample.Entries.FirstOrDefault(e => e.HasInput);
            _head.text = $"{sample.Tab}　{sample.Entries.Count} 画面";
            _state.text = sample.Emergency ? "復旧画面" : sample.Stage != NavigationStage.Idle
                ? $"#{sample.TransitionId}　{sample.Stage}　{sample.Elapsed.TotalSeconds:F1} 秒\n{sample.WaitingFor}"
                : input == null ? "入力停止中" : "";
            foreach (var entry in sample.Entries.Reverse())
            {
                string state = entry.HasInput ? "入力中" : entry.ScopeId.HasValue ? "背面" : "履歴";
                string target = null;
                if (entry.ScopeId is long id && graph.Scopes.ContainsKey(id)) target = "scope/" + id;
                else if (entry.OwnerScopeId is long owner && graph.Scopes.ContainsKey(owner)) target = "scope/" + owner;
                else if (entry.Scenes.Count > 0) target = "scene/" + entry.Scenes[0];
                string context = entry.Modal ? "モーダル　" + entry.Owner : entry.Tab == sample.Tab ? "" : entry.Tab;
                var scenes = string.Join(", ", entry.Scenes);
                var detail = string.IsNullOrEmpty(context) ? scenes : string.IsNullOrEmpty(scenes) ? context : context + "　" + scenes;
                Add($"{state}　{entry.Screen}　#{entry.EntryId}", detail, target);
            }
            foreach (var key in sample.Preloads)
            {
                var request = sample.PreloadReasons.FirstOrDefault(r => r.Key == key);
                var reason = request.RequestedBy == null ? "画面遷移候補" : request.RequestedBy + " → " + request.Screen;
                Add("先読み　" + key, reason, "scene/" + key);
            }
            int index = 0;
            foreach (var e in sample.History.Reverse().Where(e => e.Kind is NavigationEventKind.End or
                         NavigationEventKind.Rejected or NavigationEventKind.Diagnostic).Take(12))
            {
                var item = ($"#{e.TransitionId}　{e.Action}　{e.Target}",
                    $"{e.Outcome}　{e.Elapsed.TotalMilliseconds:F0} ms　{e.Error}", (string)null);
                UpdateRow(_events, index, item);
                index++;
            }
            TrimRows(_events, index);
            if (index == 0) _history.value = false;
            _history.style.display = index > 0 ? DisplayStyle.Flex : DisplayStyle.None;
            Finish(sample.Quarantined == 0 ? null : $"演出の終了待ち　{sample.Quarantined} 件");
        }

        /// <summary>ワールドの観測状態、エリアの処理状況、解放までの猶予を表示する。</summary>
        internal void Show(WorldSnapshot sample)
        {
            _head.text = $"観測点 {sample.Observers}　表示中 {sample.Areas.Count(a => a.Visible)} / {sample.Areas.Count}";
            _state.text = sample.TransferId.HasValue ? $"転送 #{sample.TransferId}　到着先を確認中" :
                $"検索候補 {sample.Inspected}　" + (sample.Busy ? "読み込み・解放中" : "待機中");
            foreach (var area in sample.Areas)
            {
                string state = area.State switch
                {
                    AreaState.Active => "利用可能",
                    AreaState.Held => "先読み",
                    AreaState.Grace => $"解放まで {area.RemainingSeconds:F1} 秒",
                    AreaState.Failed => "読み込み失敗",
                    AreaState.NotReady => "利用条件待ち",
                    AreaState.BudgetExceeded => "容量不足",
                    _ => "読み込み待ち"
                };
                Add($"{area.Key}　{state}", area.Error ??
                    $"観測点 {area.Observers}　{(area.Visible ? "表示対象" : "表示対象外")}　{(area.ScopeId.HasValue ? "所有 #" + area.ScopeId : "")}",
                    "scene/" + area.Key);
            }
            Finish(string.IsNullOrEmpty(sample.LastError) ? null : "直近のエラー　" + sample.LastError);
        }
    }
}
