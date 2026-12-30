using System;
using System.Collections.Generic;
using System.Linq;

namespace USceneGraph.Navigation
{
    /// <summary>通常画面の遷移可否と、履歴を組み立てる方法。</summary>
    public enum RouterMode
    {
        /// <summary>登録した経路をたどり、実際の遷移を履歴に残す。</summary>
        Routes,

        /// <summary>登録済みの通常画面へ直接移動できる。再訪した画面から先の履歴を置き換える。</summary>
        Stack,

        /// <summary>親子関係から戻り先を構築し、ルートや許可した近道へも移動できる。</summary>
        Tree
    }

    /// <summary>ツリーで直接の経路がない画面へ移動するための許可範囲。</summary>
    public enum Shortcut
    {
        /// <summary>この画面への近道を追加しない。</summary>
        None,

        /// <summary>指定した祖先自身と、その配下の画面から許可する。</summary>
        Scoped,

        /// <summary>すべての通常画面から許可する。</summary>
        Global
    }

    /// <summary>一つの画面に対する戻り先とツリーの規則。</summary>
    public sealed class ScreenRule
    {
        /// <summary>この規則を適用する通常画面。</summary>
        public ScreenDefinition Screen { get; }

        /// <summary>戻る操作で停止できる画面か。</summary>
        public bool BackTarget { get; }

        /// <summary>ツリーで複数の入力経路がある場合に親として使う画面。</summary>
        public ScreenDefinition? Parent { get; }

        /// <summary>この画面へ直接移動できる範囲。</summary>
        public Shortcut Shortcut { get; }

        /// <summary>Scoped の出発地として許可する部分木の根。</summary>
        public ScreenDefinition? Scope { get; }

        /// <summary>戻る操作と、必要に応じてツリーでの親と近道を指定する。</summary>
        /// <param name="screen">設定する通常画面。</param>
        /// <param name="backTarget">戻り先の候補に含めるか。</param>
        /// <param name="parent">親として選ぶ入力経路の起点。</param>
        /// <param name="shortcut">直接移動を許す範囲。</param>
        /// <param name="scope">Scoped のときに指定する祖先。</param>
        public ScreenRule(ScreenDefinition screen, bool backTarget = true, ScreenDefinition? parent = null,
            Shortcut shortcut = Shortcut.None, ScreenDefinition? scope = null)
        {
            Screen = screen;
            BackTarget = backTarget;
            Parent = parent;
            Shortcut = shortcut;
            Scope = scope;
        }
    }

    /// <summary>ホストの履歴を書き換えず、画面定義と渡された履歴から経路を判断する。</summary>
    public interface IRouter
    {
        /// <summary>通常画面の間で移動を許可するか判定する。</summary>
        /// <param name="from">現在の画面。</param>
        /// <param name="to">移動先の候補。</param>
        /// <returns>移動できるときに true。</returns>
        bool Allows(ScreenDefinition from, ScreenDefinition to);

        /// <summary>指定した段数の戻り先を検索する。</summary>
        /// <param name="history">古い順の履歴。末尾は現在の画面。</param>
        /// <param name="steps">戻る段数。</param>
        /// <returns>戻り先の添字。対象がなければ -1。</returns>
        int BackIndex(IReadOnlyList<ScreenDefinition> history, int steps);
    }

    public sealed partial class NavigationMap : IRouter
    {
        /// <summary>画面ごとに明示された戻り先、親、ショートカットの設定。</summary>
        private readonly Dictionary<ScreenDefinition, ScreenRule> _rules = new();

        /// <summary>ツリー方式で履歴を組み立てる際の子画面から親画面への索引。</summary>
        private readonly Dictionary<ScreenDefinition, ScreenDefinition> _parents = new();

        /// <summary>履歴の構築と移動に使う規則。</summary>
        public RouterMode Mode { get; }

        /// <summary>ツリーでの親画面を取得する。</summary>
        /// <param name="screen">親を調べる画面。</param>
        /// <returns>選択された親。親を持たない場合は null。</returns>
        public ScreenDefinition? ParentOf(ScreenDefinition screen) =>
            _parents.TryGetValue(screen, out var parent) ? parent : null;

        /// <summary>戻る操作の停止先に含まれるかを判定する。</summary>
        /// <param name="screen">履歴上の候補画面。</param>
        /// <returns>登録された通常画面で戻り先から除外されていなければ true。</returns>
        public bool IsBackTarget(ScreenDefinition screen) =>
            Contains(screen) && !screen.IsModal && (!_rules.TryGetValue(screen, out var rule) || rule.BackTarget);

        /// <summary>戻り先として有効な項目だけを数えて履歴をさかのぼる。</summary>
        /// <param name="history">古い順に並んだ画面。末尾は現在地。</param>
        /// <param name="steps">戻る段数。</param>
        /// <returns>戻り先の添字。該当項目がなければ -1。</returns>
        public int BackIndex(IReadOnlyList<ScreenDefinition> history, int steps)
        {
            if (steps <= 0) throw new ArgumentOutOfRangeException(nameof(steps));
            for (int i = history.Count - 2; i >= 0; --i)
                if (IsBackTarget(history[i]) && --steps == 0) return i;
            return -1;
        }

        /// <summary>マップの経路、ルーターの種類と近道の設定で通常画面への移動可否を判定する。</summary>
        /// <param name="from">現在の画面。</param>
        /// <param name="to">移動先の候補。</param>
        /// <returns>現在のルーターの規則で指定の通常画面へ移動できる場合に true。</returns>
        public bool Allows(ScreenDefinition from, ScreenDefinition to)
        {
            if (!Contains(from) || !Contains(to) || from.IsModal || to.IsModal) return false;
            if (Mode == RouterMode.Stack || _edges[from].Any(edge => edge.To == to)) return true;
            if (Mode != RouterMode.Tree) return false;
            if (to.IsRoot) return true;
            if (!_rules.TryGetValue(to, out var rule)) return false;
            if (rule.Shortcut == Shortcut.Global) return true;
            if (rule.Shortcut == Shortcut.Scoped)
                for (ScreenDefinition? current = from; current != null; current = ParentOf(current))
                    if (current == rule.Scope) return true;
            return false;
        }

        /// <summary>各画面の親を解決し、検証済みの経路を再利用しながら深いツリーでも再帰せず循環を検出する。</summary>
        private void ConfigureRouter(IEnumerable<ScreenRule>? rules)
        {
            if (!Enum.IsDefined(typeof(RouterMode), Mode)) throw new ArgumentOutOfRangeException(nameof(Mode));
            foreach (var rule in rules ?? Array.Empty<ScreenRule>())
            {
                if (rule == null || !Contains(rule.Screen) || rule.Screen.IsModal || !_rules.TryAdd(rule.Screen, rule))
                    throw new ArgumentException("Invalid or duplicate screen rule: " + rule?.Screen?.Id);
                if (Mode != RouterMode.Tree && (rule.Parent != null || rule.Shortcut != Shortcut.None))
                    throw new ArgumentException("Parents and shortcuts require Tree mode: " + rule.Screen.Id);
                if (!Enum.IsDefined(typeof(Shortcut), rule.Shortcut) ||
                    (rule.Shortcut == Shortcut.Scoped) != (rule.Scope != null) ||
                    rule.Scope != null && (!Contains(rule.Scope) || rule.Scope.IsModal))
                    throw new ArgumentException("Invalid shortcut scope: " + rule.Screen.Id);
                if (rule.Screen.IsRoot && rule.Parent != null)
                    throw new ArgumentException("Root cannot have a parent: " + rule.Screen.Id);
            }
            if (Mode != RouterMode.Tree) return;
            var incoming = Routes.ToLookup(r => r.To, r => r.From);
            foreach (var child in Screens)
            {
                if (child.IsRoot || child.IsModal) continue;
                _rules.TryGetValue(child, out var rule);
                var parents = incoming[child];
                var parent = rule?.Parent ?? (parents.Count() == 1 ? parents.First() : null);
                if (parent == null || !parents.Contains(parent))
                    throw new ArgumentException("Choose one incoming route as the tree parent of " + child.Id);
                _parents.Add(child, parent);
            }

            var verified = new HashSet<ScreenDefinition>();
            var path = new HashSet<ScreenDefinition>();
            foreach (var screen in _parents.Keys)
            {
                path.Clear();
                for (var node = screen; node != null && !verified.Contains(node); node = ParentOf(node))
                    if (!path.Add(node)) throw new ArgumentException("Tree parent cycle at " + node.Id);
                verified.UnionWith(path);
            }
        }
    }

    public sealed partial class NavigationHost
    {
        /// <summary>現在のタブと共通の祖先を再利用して新しい経路を仮組みする。準備や演出が失敗しても元の履歴は残る。</summary>
        private List<Entry>? PlanTree(Change op, Entry entry)
        {
            if (Map.Mode != RouterMode.Tree ||
                (op.Action != NavigationAction.Push && op.Action != NavigationAction.Replace)) return null;
            var previous = _tabs[_tab];
            var ancestors = new Stack<ScreenDefinition>();
            for (var node = Map.ParentOf(entry.Screen); node != null; node = Map.ParentOf(node)) ancestors.Push(node);
            var path = new List<Entry>(ancestors.Count + 1);
            foreach (var ancestor in ancestors)
                path.Add(path.Count < previous.Count && previous[path.Count].Screen == ancestor
                    ? previous[path.Count] : new Entry(++_nextEntry, ancestor, ancestor.DefaultArguments(),
                        SessionValues.Select(ancestor, entry.Values, null)));
            path.Add(entry);
            return path;
        }

        /// <summary>遷移の確定時にだけ、操作に応じてタブの履歴を置き換えるか追加・短縮する。</summary>
        private void CommitPath(Change op, Entry entry, List<Entry>? path)
        {
            if (op.Tab != null) _tab = op.Tab;
            if (path != null)
            {
                _tabs[_tab] = path;
                return;
            }
            if (!_tabs.TryGetValue(_tab, out var history)) _tabs.Add(_tab, history = new List<Entry>());
            if (op.Action == NavigationAction.Back)
            {
                int index = history.LastIndexOf(entry);
                history.RemoveRange(index + 1, history.Count - index - 1);
                return;
            }
            if (history.Count > 0 && history[history.Count - 1] == entry) return;
            if (op.Action == NavigationAction.Replace) history.RemoveAt(history.Count - 1);
            if (Map.Mode == RouterMode.Stack || entry.Screen.SingleInstance || entry.Screen.IsRoot)
            {
                int index = history.FindIndex(e => e.Screen == entry.Screen);
                if (index >= 0) history.RemoveRange(index, history.Count - index);
            }
            history.Add(entry);
        }
    }
}
