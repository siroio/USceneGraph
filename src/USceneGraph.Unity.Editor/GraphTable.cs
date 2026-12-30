using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace USceneGraph.Unity.Editor
{
    /// <summary>編集時のシーンや実行中の保持状態から一覧に含める行を選ぶ条件。</summary>
    internal enum GraphRowFilter
    {
        /// <summary>検索条件に一致するすべての行。</summary>
        All,

        /// <summary>Editor で開いているシーン。</summary>
        Open,

        /// <summary>検査時に未保存の変更があったシーン。</summary>
        Dirty,

        /// <summary>取得待ちを含めてランタイムに存在するシーン。</summary>
        Present,

        /// <summary>実行せず保持されているシーン。</summary>
        Held,

        /// <summary>取得を待っている要求があるシーン。</summary>
        Pending,

        /// <summary>先読みの読み込み中または保持中のシーン。</summary>
        Preloaded,

        /// <summary>所有者となるスコープ。</summary>
        Scopes,

        /// <summary>検査の指摘があるノードまたは隔離中のシーン。</summary>
        Problems
    }

    /// <summary>キャンバスの描画上限に関係なく全件を検索・並べ替えできる Unity 標準の複数列一覧。</summary>
    internal sealed class GraphTable : MultiColumnListView
    {
        /// <summary>実行時の保持と編集時の依存のどちらを列に表示するか。</summary>
        private readonly bool _play;

        /// <summary>編集時に開かれているシーンのパス。</summary>
        private readonly HashSet<string> _loaded = new(StringComparer.Ordinal);

        /// <summary>行の再構築に伴う通知でユーザーの選択が上書きされるのを防ぐ状態。</summary>
        private bool _syncing;

        /// <summary>現在の表示モードで使える絞り込み条件とその表示名。</summary>
        internal readonly Dictionary<GraphRowFilter, string> Filters = new() { [GraphRowFilter.All] = "すべて" };

        /// <summary>検索語と合わせて適用する行の表示条件。</summary>
        internal GraphRowFilter Filter { get; set; }

        /// <summary>絞り込み後の行数。</summary>
        internal int Count => itemsSource?.Count ?? 0;

        /// <summary>表示する列と並べ替えを設定し、行を選択する操作とグラフを表示する操作を登録する。</summary>
        internal GraphTable(bool play, Action<GraphNode> select, Action reveal)
        {
            _play = play;
            name = "scene-list";
            selectionType = play ? SelectionType.Single : SelectionType.Multiple;
            showAlternatingRowBackgrounds = AlternatingRowBackground.ContentOnly;
            fixedItemHeight = 27;
            makeNoneElement = () => new VisualElement();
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

        /// <summary>同じノードの情報を表示と並べ替えに使う列を追加する。</summary>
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
                    if (id == "key") cell.AddToClassList("scene-key");
                    if (id == "path")
                    {
                        cell.style.unityTextOverflowPosition = TextOverflowPosition.Start;
                        cell.displayTooltipWhenElided = false;
                        cell.RegisterCallback<GeometryChangedEvent>(_ => ShowPath(cell));
                    }
                    return cell;
                },
                bindCell = (cell, index) =>
                {
                    var node = At(index);
                    var label = (Label)cell;
                    label.text = value(node) ?? "";
                    label.tooltip = id == "key" ? node.Key + "\n" + node.Path : label.text;
                    if (id == "path")
                    {
                        label.userData = label.text;
                        ShowPath(label);
                    }
                    if (id == "status" && node.IsProblem) label.tooltip = string.Join("\n", node.Problems);
                }
            });
        }

        /// <summary>列幅が狭いときも親フォルダーとファイル名を優先し、完全なパスは補足に残す。</summary>
        private static void ShowPath(Label cell)
        {
            if (cell.userData is not string path || !(cell.contentRect.width > 0)) return;
            var compact = path.StartsWith("Assets/", StringComparison.Ordinal) &&
                cell.MeasureTextSize(path, 0, MeasureMode.Undefined, 0, MeasureMode.Undefined).x > cell.contentRect.width;
            var tail = compact ? GraphElements.SceneName(path) : path;
            cell.text = tail.Length < path.Length ? "…/" + tail : path;
        }

        /// <summary>編集時は必須依存、実行時は取得済みの保持だけを数える。</summary>
        private static int CountLinks(GraphNode node) => node.IsScope
            ? node.Outgoing.Count(e => e.Demand != null && !e.Pending)
            : node.State?.Owners.Count ?? node.Outgoing.Count(e => e.Kind == Relation.Dependency);

        /// <summary>シーンの状態または保持元が監視だけを行っているかを表示する。</summary>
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

        /// <summary>指定された表示条件にこのノードが一致するか判定する。</summary>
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

        /// <summary>選択行から作業セットに追加できるシーンだけを返す。</summary>
        internal IEnumerable<GraphNode> SelectedScenes() =>
            selectedItems.OfType<GraphNode>().Where(n => !n.Missing && !n.IsScope);

        /// <summary>並べ替え後の表示順で選択した行までスクロールする。</summary>
        internal void ScrollToSelection()
        {
            if (panel != null && selectedIndex >= 0) ScrollToItem(selectedIndex);
        }

        /// <summary>表示中の行と選択を取り除く。</summary>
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

        /// <summary>検索と絞り込みを反映し、取得のたびに行番号が変わってもノード ID で選択を復元する。</summary>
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
            var previous = !reset && !_play && itemsSource != null
                ? new HashSet<string>(SelectedScenes().Select(n => n.Id)) : null;
            _syncing = true;
            try
            {
                if (itemsSource != null) SetSelectionWithoutNotify(Array.Empty<int>());
                itemsSource = rows;
                if (rows.Count == 0) return null;
                int chosen = rows.FindIndex(n => n.Id == selection);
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
