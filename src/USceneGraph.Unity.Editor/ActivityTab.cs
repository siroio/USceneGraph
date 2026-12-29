using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine.UIElements;
using USceneGraph.Navigation;
using USceneGraph.Streaming;

namespace USceneGraph.Unity.Editor
{
    // Rows are data only. No subscription, scene reference, lease or callback into gameplay.
    internal sealed class ActivityTab
    {
        internal Tab Page { get; }
        private readonly Label _head, _state, _warning;
        private readonly ListView _list;
        private readonly Action<string> _go;
        private readonly List<(string Title, string Detail, string Target)> _rows = new();
        private int _next;
        private bool _changed;

        internal ActivityTab(string title, string id, Action<string> go)
        {
            _go = go;
            Page = new Tab(title) { name = id + "-tab" };
            Page.contentContainer.style.flexGrow = 1;
            Page.contentContainer.style.minHeight = 0;
            Page.AddToClassList("activity");
            _head = Page.Line("", "scene-title");
            _head.name = id + "-summary";
            _state = Page.Line("");
            _warning = Page.Line("", "status");
            _list = Page.Append(new ListView
            {
                name = id + "-list", fixedItemHeight = 50, selectionType = SelectionType.None,
                showAlternatingRowBackgrounds = AlternatingRowBackground.ContentOnly,
                makeItem = MakeRow, bindItem = BindRow, itemsSource = _rows
            });
            _list.style.flexGrow = 1;
            _list.style.minHeight = 0;
        }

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

        private void BindRow(VisualElement row, int index)
        {
            var item = _rows[index];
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

        private void Add(string title, string detail, string target = null)
        {
            var row = (title, detail, target);
            if (_rows.Count == _next) { _rows.Add(row); _changed = true; }
            else if (!_rows[_next].Equals(row)) { _rows[_next] = row; _changed = true; }
            _next++;
        }

        private void Finish(string warning)
        {
            _warning.text = warning ?? "";
            _warning.style.display = string.IsNullOrEmpty(warning) ? DisplayStyle.None : DisplayStyle.Flex;
            if (_rows.Count > _next) { _rows.RemoveRange(_next, _rows.Count - _next); _changed = true; }
            if (_changed) _list.RefreshItems();
            _changed = false;
            _next = 0;
        }

        internal void Show(NavigationSnapshot sample, GraphDocument graph)
        {
            var input = sample.Entries.FirstOrDefault(e => e.HasInput);
            _head.text = sample.Emergency ? "復旧画面" : input == null ? "入力停止中" : "入力中　" + input.Screen;
            _state.text = sample.Stage == NavigationStage.Idle
                ? $"タブ  {sample.Tab}　履歴 {sample.Entries.Count} 件"
                : $"#{sample.TransitionId}　{sample.Stage}　{sample.Elapsed.TotalSeconds:F1} 秒\n{sample.WaitingFor}";
            foreach (var entry in sample.Entries.Reverse())
            {
                string state = entry.HasInput ? "入力中" : entry.ScopeId.HasValue ? "背面" : "履歴";
                string target = null;
                if (entry.ScopeId is long id && graph.Scopes.ContainsKey(id)) target = "scope/" + id;
                else if (entry.OwnerScopeId is long owner && graph.Scopes.ContainsKey(owner)) target = "scope/" + owner;
                else if (entry.Scenes.Count > 0) target = "scene/" + entry.Scenes[0];
                var scenes = entry.Scenes.Count == 0 ? "シーン指定なし" : string.Join(", ", entry.Scenes);
                Add($"{state}　{entry.Screen}　#{entry.EntryId}",
                    (entry.Modal ? "モーダル　" + entry.Owner : entry.Tab) + "　" + scenes, target);
            }
            foreach (var key in sample.Preloads)
                Add("先読み　" + key, "画面遷移候補", "scene/" + key);
            var recent = sample.History.Reverse().Where(e => e.Kind is NavigationEventKind.End or
                NavigationEventKind.Rejected or NavigationEventKind.Diagnostic).Take(12);
            foreach (var e in recent)
                Add($"#{e.TransitionId}　{e.Action}　{e.Target}",
                    $"{e.Outcome}　{e.Elapsed.TotalMilliseconds:F0} ms　{e.Error}");
            Finish(sample.Quarantined == 0 ? null : $"演出の終了待ち　{sample.Quarantined} 件");
        }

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
