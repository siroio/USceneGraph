using System;
using System.Linq;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace USceneGraph.Unity.Editor
{
    internal sealed partial class GraphPanel
    {
        /// <summary>グラフとシーン一覧を切り替えるスイッチ。</summary>
        private ToolbarToggle _browse;

        /// <summary>モード別の絞り込み条件を選ぶ欄。</summary>
        private DropdownField _listFilter;

        /// <summary>一覧で選択したノードをグラフ上に表示するボタン。</summary>
        private ToolbarButton _revealRow;

        /// <summary>一覧の複数選択を作業セットへ追加するボタン。</summary>
        private ToolbarButton _addRows;

        /// <summary>グラフを表示するときだけ使う画角や配置の操作領域。</summary>
        private VisualElement _graphTools;

        /// <summary>グラフ検索中だけ表示する前後への移動と確定操作。</summary>
        private VisualElement _matchTools;

        /// <summary>描画上限を越えたノードも含む、現在の検索に一致した項目。</summary>
        private GraphNode[] _matches;

        /// <summary>全ノードから検索して表示する一覧。</summary>
        private GraphTable _table;

        /// <summary>一覧を表示しているか。</summary>
        private bool _browsing;

        /// <summary>グラフから一覧へ戻るときに検索語を復元するための選択と検索語。</summary>
        private (string Id, string Search) _lastList;

        /// <summary>一覧の表示切り替え、絞り込み、選択行の操作をツールバーに接続する。</summary>
        private void ConfigureBrowser(Toolbar bar, Toolbar bottom)
        {
            _browse = new ToolbarToggle { name = "browse", text = "一覧",
                tooltip = "全シーンを一覧で確認。検索中は直接一致した項目だけを表示します。" };
            bar.Insert(0, _browse);
            _browse.RegisterValueChangedCallback(e => Browse(e.newValue));
            _listFilter = new DropdownField { name = "list-filter", tooltip = "一覧の状態で絞り込み" };
            _listFilter.style.display = DisplayStyle.None;
            bar.Insert(1, _listFilter);
            _listFilter.RegisterValueChangedCallback(e =>
            {
                if (_browsing) FilterRows(_table.Filters.First(f => f.Value == e.newValue).Key);
            });
            _addRows = bottom.Append(new ToolbarButton(AddSelectionToWorkset)
            {
                name = "add-rows", text = "作業セットに追加",
                tooltip = "選択したシーンを作業セットに追加します。Ctrl / Cmd または Shift で複数選択できます。"
            });
            _addRows.style.display = DisplayStyle.None;
            _revealRow = bottom.Append(new ToolbarButton(RevealRow) { name = "reveal-row", text = "グラフで表示",
                tooltip = "選択した項目をグラフで表示します。ダブルクリックまたは Enter でも移動できます。" });
            _revealRow.style.display = DisplayStyle.None;
            _matchTools = bottom.Part("graph-tools");
            _matchTools.name = "match-tools";
            _matchTools.style.display = DisplayStyle.None;
            _matchTools.Append(new ToolbarButton(() => StepMatch(true)) { text = "前へ", tooltip = "前の一致へ (Shift + F3)" });
            _matchTools.Append(new ToolbarButton(() => StepMatch(false)) { text = "次へ", tooltip = "次の一致へ (F3)" });
            _matchTools.Append(new ToolbarButton(RevealRow) { text = "グラフで表示", tooltip = "検索を確定して移動 (Enter)" });
            _search.tooltip += "   ↓ 一覧   Enter グラフで表示";
            this.BindSearch(_search, StepMatch);
            _search.RegisterCallback<KeyDownEvent>(e =>
            {
                if (e.actionKey || e.altKey || e.shiftKey) return;
                if (e.keyCode == KeyCode.DownArrow)
                {
                    Browse(true);
                    _table.Focus();
                }
                else if (e.keyCode is KeyCode.Return or KeyCode.KeypadEnter)
                {
                    RevealRow();
                }
                else return;
                e.StopPropagation();
            }, TrickleDown.TrickleDown);
        }

        /// <summary>一致した件数と表示中の位置を表示する。一覧では標準の行移動を使う。</summary>
        private void UpdateMatches(GraphNode[] matches)
        {
            _matches = matches;
            bool many = matches is { Length: > 1 };
            _matchTools.style.display = many ? DisplayStyle.Flex : DisplayStyle.None;
            _graphTools.style.display = many || _browsing ? DisplayStyle.None : DisplayStyle.Flex;
            if (matches == null) return;
            int index = Array.FindIndex(matches, match => match.Id == _selected);
            _counter.text = index < 0 ? $"一致 {matches.Length} 件" : $"一致 {index + 1} / {matches.Length}";
        }

        /// <summary>検索語を残して直接一致だけを巡回し、描画範囲外の対象も表示に含める。</summary>
        internal void StepMatch(bool previous)
        {
            if (_browsing || _matches == null || _matches.Length == 0) return;
            int index = Array.FindIndex(_matches, match => match.Id == _selected);
            var node = _matches[GraphElements.NextMatch(index, _matches.Length, previous)];
            _selected = node.Id;
            if (_canvas.ShowsFullLayout)
            {
                _canvas.Highlight(node);
                _inspector.Show(Document, node);
                UpdateMatches(_matches);
            }
            else Redraw(false, false);
            _canvas.Reveal(_selected);
        }

        /// <summary>問題のあるノードへの絞り込みとその解除を切り替える。</summary>
        private void ToggleIssues()
        {
            if (_browsing)
                FilterRows(_table.Filter == GraphRowFilter.Problems ? GraphRowFilter.All : GraphRowFilter.Problems);
            else SetView(_query.Area == GraphArea.Problems ? GraphArea.All : GraphArea.Problems);
        }

        /// <summary>表示を一覧またはグラフに切り替え、対応する検索と選択を復元する。</summary>
        internal void Browse(bool enabled)
        {
            if (_browsing == enabled) return;
            if (enabled && _play) Tracking(false);
            _trail.Clear();
            _focus = null;
            if (enabled && _table != null)
            {
                if (_lastList.Id == _selected && string.IsNullOrEmpty(_query.Text))
                {
                    _query.Text = _lastList.Search ?? "";
                    _search.SetValueWithoutNotify(_query.Text);
                }
                else _table.Filter = GraphRowFilter.All;
            }
            SetBrowserVisible(enabled);
            if (!enabled)
            {
                ClearSearch();
                SetArea(Document?.Scenes.Count > 60 ? GraphArea.Nearby : GraphArea.All);
            }
            Redraw(false, true);
        }

        /// <summary>一覧で選択された条件を適用し、該当する行を再表示する。</summary>
        internal void FilterRows(GraphRowFilter filter)
        {
            if (!_browsing || !_table.Filters.TryGetValue(filter, out var label)) return;
            _table.Filter = filter;
            _listFilter.SetValueWithoutNotify(label);
            Redraw(false, true);
        }

        /// <summary>表示する領域とそのモードにだけ必要な操作をまとめて切り替える。</summary>
        private void SetBrowserVisible(bool enabled)
        {
            if (_browsing == enabled) return;
            _browsing = enabled;
            if (enabled)
            {
                if (_table == null)
                {
                    _table = new GraphTable(_play, InspectRow, RevealRow);
                    _canvas.parent.Insert(0, _table);
                    _listFilter.choices = _table.Filters.Values.ToList();
                }
                _listFilter.SetValueWithoutNotify(_table.Filters[_table.Filter]);
                _canvas.Show(null, _query, null, false, false);
            }
            else
            {
                _lastList = (_selected, _query.Text);
                _table.ClearRows();
            }
            _browse.SetValueWithoutNotify(enabled);
            var graph = enabled ? DisplayStyle.None : DisplayStyle.Flex;
            _area.style.display = graph;
            _graphTools.style.display = _canvas.style.display = graph;
            _addRows.style.display = enabled && !_play ? DisplayStyle.Flex : DisplayStyle.None;
            _table.style.display = _revealRow.style.display = _listFilter.style.display =
                enabled ? DisplayStyle.Flex : DisplayStyle.None;
            ShowTools();
        }

        /// <summary>一覧の絞り込み、復元用の記録、表示行をリセットする。</summary>
        private void ResetBrowser()
        {
            SetBrowserVisible(false);
            _table?.RemoveFromHierarchy();
            _table = null;
            _lastList = default;
        }

        /// <summary>一覧の選択を詳細欄に反映し、選択に応じた操作を更新する。</summary>
        private void InspectRow(GraphNode node)
        {
            if (!_browsing) return;
            _trail.Clear();
            _selected = node?.Id;
            UpdateRowActions(node);
            _counter.text = ListSummary();
            _inspector.Show(Document, node);
        }

        /// <summary>絞り込み結果の件数を表示用にまとめる。</summary>
        private string ListSummary()
        {
            int count = _table.selectedIndices.Count();
            return $"一覧   {_table.Count} 件" + (count > 1 ? $"   選択 {count} 件" : "");
        }

        /// <summary>選択中の行から実行できる操作だけを有効にする。</summary>
        private void UpdateRowActions(GraphNode node)
        {
            _revealRow.SetEnabled(node != null);
            _addRows.SetEnabled(!_play && _table.SelectedScenes().Any());
        }

        /// <summary>一覧から選択したノードの位置へ移り、グラフ表示に戻す。</summary>
        internal void RevealRow()
        {
            if (Document?.Find(_selected) == null) return;
            if (_browsing) Browse(false);
            else Select(_selected);
            _canvas.Reveal(_selected);
        }
    }
}
