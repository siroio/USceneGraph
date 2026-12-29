using System;
using System.Collections.Generic;
using System.Linq;

namespace USceneGraph.Navigation
{
    public enum RouterMode { Routes, Stack, Tree }
    public enum Shortcut { None, Scoped, Global }

    /// <summary>Scope is an ancestor of the departure screen, inclusive. Parent disambiguates multiple incoming edges.</summary>
    public sealed class ScreenRule
    {
        public ScreenDefinition Screen { get; }
        public bool BackTarget { get; }
        public ScreenDefinition? Parent { get; }
        public Shortcut Shortcut { get; }
        public ScreenDefinition? Scope { get; }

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

    /// <summary>Custom routing operates on immutable definitions, never on the host's live history.</summary>
    public interface IRouter
    {
        bool Allows(ScreenDefinition from, ScreenDefinition to);
        /// <summary>Oldest first, current screen last. Return -1 for an unhandled Back.</summary>
        int BackIndex(IReadOnlyList<ScreenDefinition> history, int steps);
    }

    public sealed partial class NavigationMap : IRouter
    {
        private readonly Dictionary<ScreenDefinition, ScreenRule> _rules = new();
        private readonly Dictionary<ScreenDefinition, ScreenDefinition> _parents = new();
        public RouterMode Mode { get; }

        public ScreenDefinition? ParentOf(ScreenDefinition screen) =>
            _parents.TryGetValue(screen, out var parent) ? parent : null;

        public bool IsBackTarget(ScreenDefinition screen) =>
            Contains(screen) && !screen.IsModal && (!_rules.TryGetValue(screen, out var rule) || rule.BackTarget);

        public int BackIndex(IReadOnlyList<ScreenDefinition> history, int steps)
        {
            if (steps <= 0) throw new ArgumentOutOfRangeException(nameof(steps));
            for (int i = history.Count - 2; i >= 0; --i)
                if (IsBackTarget(history[i]) && --steps == 0) return i;
            return -1;
        }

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

            // Linear validation even for a chain too deep for recursive traversal.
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
        // The writer prepares a new path outside the lock. A failed factory, guard, load or effect
        // never removes the current tab's history. Only CommitPath publishes the replacement.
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

        private void CommitPath(Change op, Entry entry, List<Entry>? path)
        {
            if (op.Tab != null) _tab = op.Tab;
            if (path != null) { _tabs[_tab] = path; return; }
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
