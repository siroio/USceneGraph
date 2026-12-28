using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace USceneGraph.Unity.Editor
{
    internal enum GraphRowFilter { All, Open, Dirty, Present, Held, Pending, Preloaded, Scopes, Problems }

    // Uses the full document. The graph's node/edge limits are rendering limits only.
    internal sealed class GraphTable : MultiColumnListView
    {
        private readonly bool _play;
        private readonly HashSet<string> _loaded = new(StringComparer.Ordinal);
        private bool _syncing;
        internal readonly Dictionary<GraphRowFilter, string> Filters = new() { [GraphRowFilter.All] = "すべて" };
        internal GraphRowFilter Filter { get; set; }
        internal int Count => itemsSource?.Count ?? 0;

        internal GraphTable(bool play, Action<GraphNode> select, Action reveal)
        {
            _play = play;
            name = "scene-list";
            selectionType = play ? SelectionType.Single : SelectionType.Multiple;
            showAlternatingRowBackgrounds = AlternatingRowBackground.ContentOnly;
            fixedItemHeight = 27;
            makeNoneElement = () => new VisualElement(); // The panel already shows the empty state.
            horizontalScrollingEnabled = true;
            sortingMode = ColumnSortingMode.Default;
            columns.stretchMode = Columns.StretchMode.GrowAndFill;
            if (play)
            {
                Filters.Add(GraphRowFilter.Present, "ロード済み・処理中");
                Filters.Add(GraphRowFilter.Held, "保持中 (Hold)");
                Filters.Add(GraphRowFilter.Pending, "予約あり");
                Filters.Add(GraphRowFilter.Preloaded, "自動先読み中・済み");
                Filters.Add(GraphRowFilter.Scopes, "スコープ");
            }
            else
            {
                Filters.Add(GraphRowFilter.Open, "開いている");
                Filters.Add(GraphRowFilter.Dirty, "未保存");
            }
            Filters.Add(GraphRowFilter.Problems, "問題あり");

            AddColumn("key", play ? "シーン / スコープ" : "シーン", 126, 86, n => (n.IsProblem ? "!  " : "") + n.Key,
                (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Key, b.Key));
            AddColumn("status", "状態", 112, 88, Status);
            AddColumn("count", play ? "保持" : "必須", 60, 50, n => CountLinks(n).ToString(),
                (a, b) => CountLinks(a).CompareTo(CountLinks(b)));
            if (play) AddColumn("holders", "保持元 / 保持先", 232, 106, n => n.Holdings);
            else AddColumn("group", "グループ", 90, 65, n => n.Layout.group);
            AddColumn("path", "パス", 260, 147, n => n.Path);
            selectionChanged += items =>
            {
                if (!_syncing) select(items.OfType<GraphNode>().LastOrDefault());
            };
            itemsChosen += _ => { if (!_syncing) reveal(); };
        }

        private void AddColumn(string id, string title, int width, int min, Func<GraphNode, string> value,
            Comparison<GraphNode> compare = null)
        {
            GraphNode At(int i) => (GraphNode)itemsSource[i];
            columns.Add(new Column
            {
                name = id, title = title, width = width, minWidth = min, stretchable = id != "count",
                sortable = true,
                comparison = (i, j) => compare != null ? compare(At(i), At(j)) :
                    StringComparer.OrdinalIgnoreCase.Compare(value(At(i)), value(At(j))),
                makeCell = () =>
                {
                    var cell = new Label { enableRichText = false };
                    cell.AddToClassList("scene-cell");
                    if (id == "path") cell.style.unityTextOverflowPosition = TextOverflowPosition.Start;
                    return cell;
                },
                bindCell = (cell, index) =>
                {
                    var node = At(index);
                    var label = (Label)cell;
                    label.text = value(node) ?? "";
                    label.tooltip = id == "key" ? node.Path : label.text;
                    if (id == "status" && node.IsProblem) label.tooltip = string.Join("\n", node.Problems);
                }
            });
        }

        private static int CountLinks(GraphNode node) => node.IsScope
            ? node.Outgoing.Count(e => e.Demand != null && !e.Pending)
            : node.State?.Owners.Count ?? node.Outgoing.Count(e => e.Kind == Relation.Dependency);

        private string Status(GraphNode node)
        {
            if (node.Missing) return "未登録";
            if (node.IsScope)
            {
                var status = node.Outgoing.Any(e => e.Pending) ? "予約あり" :
                    CountLinks(node) > 0 ? "スコープ" : "監視のみ";
                return $"{status}  #{node.ScopeId}";
            }
            if (node.State != null)
            {
                if (node.State.Preload?.State == ScenePreloadState.Held) return "先読み済み";
                return GraphElements.Status(node.State);
            }
            if (node.Index?.Unsaved == true) return "未保存";
            return _loaded.Contains(node.Path) ? "開いている" : "閉じている";
        }

        private bool Include(GraphNode n) => Filter switch
        {
            GraphRowFilter.Open => _loaded.Contains(n.Path),
            GraphRowFilter.Dirty => n.Index?.Unsaved == true,
            GraphRowFilter.Present => n.IsPresent,
            GraphRowFilter.Held => n.State?.Phase == ScenePhase.Held,
            GraphRowFilter.Pending => n.State?.Pending.Count > 0,
            GraphRowFilter.Preloaded => n.State?.Preload?.State is ScenePreloadState.Loading or ScenePreloadState.Held,
            GraphRowFilter.Scopes => n.IsScope,
            GraphRowFilter.Problems => n.IsProblem,
            _ => true
        };

        internal IEnumerable<GraphNode> SelectedScenes() =>
            selectedItems.OfType<GraphNode>().Where(n => !n.Missing && !n.IsScope);

        internal void ScrollToSelection()
        {
            if (panel != null && selectedIndex >= 0) ScrollToItem(selectedIndex);
        }

        internal void ClearRows()
        {
            _syncing = true;
            try
            {
                SetSelectionWithoutNotify(Array.Empty<int>());
                itemsSource = null;
            }
            finally { _syncing = false; }
        }

        internal GraphNode Display(GraphDocument doc, string search, string selection, bool reset, bool reveal)
        {
            _loaded.Clear();
            if (!_play)
                for (int i = 0; i < SceneManager.sceneCount; i++)
                {
                    var scene = SceneManager.GetSceneAt(i);
                    if (scene.isLoaded && !string.IsNullOrEmpty(scene.path)) _loaded.Add(scene.path);
                }

            var rows = doc == null ? new List<GraphNode>() :
                GraphQuery.Matches(doc.Nodes.Where(Include).OrderBy(n => n.IsScope)
                    .ThenBy(n => n.Key, StringComparer.OrdinalIgnoreCase), search).ToList();
            // Rebind by node identity. A live sample may remove a scope and shift every index.
            var previous = !reset && !_play && itemsSource != null
                ? new HashSet<string>(SelectedScenes().Select(n => n.Id)) : null;
            _syncing = true;
            try
            {
                if (itemsSource != null) SetSelectionWithoutNotify(Array.Empty<int>());
                itemsSource = rows;
                if (rows.Count == 0) return null;
                int chosen = rows.FindIndex(n => n.Id == selection);
                // Unity's built-in column sort remaps source IDs to visual indices.
                if (chosen < 0) chosen = viewController.GetIdForIndex(0);
                var indices = new List<int>();
                if (previous?.Contains(rows[chosen].Id) == true)
                    for (int i = 0; i < rows.Count; i++)
                        if (i != chosen && previous.Contains(rows[i].Id)) indices.Add(viewController.GetIndexForId(i));
                int visualIndex = viewController.GetIndexForId(chosen);
                indices.Add(visualIndex);
                SetSelectionWithoutNotify(indices);
                if (reveal) ScrollToSelection();
                return rows[chosen];
            }
            finally { _syncing = false; }
        }
    }
}
