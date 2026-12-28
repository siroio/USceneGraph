using System;
using System.Collections.Generic;
using System.Linq;

namespace USceneGraph
{
    public sealed class SceneCatalogIssue
    {
        internal SceneCatalogIssue(string code, params SceneKey[] path)
        {
            Code = code;
            Path = Array.AsReadOnly(path);
        }

        public string Code { get; }
        public IReadOnlyList<SceneKey> Path { get; }
        public override string ToString() => Code + " " + string.Join(" -> ", Path);
    }

    public sealed class SceneCatalogException : ArgumentException
    {
        internal SceneCatalogException(List<SceneCatalogIssue> issues)
            : base("Invalid scene catalog: " + string.Join(", ", issues)) => Issues = issues.AsReadOnly();

        public IReadOnlyList<SceneCatalogIssue> Issues { get; }
    }

    public sealed partial class SceneCatalog
    {
        private readonly Dictionary<SceneKey, SceneDefinition> _items = new();
        public IReadOnlyList<SceneKey> LoadOrder { get; }
        public SceneDefinition this[SceneKey key] => _items[key];
        public bool Contains(SceneKey key) => _items.ContainsKey(key);

        public ScenePreloadLimits PreloadLimits { get; }
        internal bool HasPreloadTargets { get; }

        public SceneCatalog(IEnumerable<SceneDefinition> definitions) : this(definitions, ScenePreloadLimits.Disabled) { }

        public SceneCatalog(IEnumerable<SceneDefinition> definitions, ScenePreloadLimits preloadLimits)
        {
            PreloadLimits = preloadLimits ?? throw new ArgumentNullException(nameof(preloadLimits));
            if (definitions == null) throw new ArgumentNullException(nameof(definitions));
            var issues = new List<SceneCatalogIssue>();
            var assets = new Dictionary<string, SceneKey>(StringComparer.Ordinal);
            foreach (var item in definitions)
            {
                if (item == null) throw new ArgumentException("Null scene definition.", nameof(definitions));
                if (!_items.TryAdd(item.Key, item)) issues.Add(new SceneCatalogIssue("USG009", item.Key));
                else if (!assets.TryAdd(item.AssetId, item.Key))
                    issues.Add(new SceneCatalogIssue("USG009", assets[item.AssetId], item.Key));
            }
            if (_items.Count == 0) issues.Add(new SceneCatalogIssue("USG009"));

            var keys = _items.Keys.OrderBy(key => key).ToArray();
            var parents = keys.ToDictionary(key => key, _ => new List<SceneKey>());
            var children = keys.ToDictionary(key => key, _ => new List<SceneKey>());
            foreach (var key in keys)
            {
                SceneKey previous = default;
                foreach (var target in _items[key].PreloadTargets)
                {
                    HasPreloadTargets = true;
                    if (target == previous) issues.Add(new SceneCatalogIssue("USG009", key, target));
                    else if (target == key) issues.Add(new SceneCatalogIssue("USG002", key, target));
                    else if (!Contains(target)) issues.Add(new SceneCatalogIssue("USG003", key, target));
                    previous = target;
                }
                previous = default;
                foreach (var child in _items[key].Requires)
                {
                    if (child == previous) issues.Add(new SceneCatalogIssue("USG009", key, child));
                    else if (child == key) issues.Add(new SceneCatalogIssue("USG002", key, child));
                    else if (!Contains(child)) issues.Add(new SceneCatalogIssue("USG003", key, child));
                    else
                    {
                        children[key].Add(child);
                        parents[child].Add(key);
                    }
                    previous = child;
                }
            }

            var order = Postorder(keys, children);
            // Second pass of Kosaraju. For a DAG, the first pass already gives the load order.
            var seen = new HashSet<SceneKey>();
            var component = new HashSet<SceneKey>();
            var stack = new Stack<SceneKey>();
            var cycles = new List<SceneCatalogIssue>();
            for (int i = order.Count - 1; i >= 0; i--)
            {
                if (!seen.Add(order[i])) continue;
                component.Clear();
                stack.Push(order[i]);
                while (stack.Count > 0)
                {
                    var key = stack.Pop();
                    component.Add(key);
                    foreach (var parent in parents[key])
                        if (seen.Add(parent)) stack.Push(parent);
                }
                if (component.Count < 2) continue;
                var first = component.Min();
                var next = children[first].First(component.Contains);
                var path = GraphPath.Find(next, first, key => children[key].Where(component.Contains))!;
                path.Insert(0, first);
                cycles.Add(new SceneCatalogIssue("USG001", path.ToArray()));
            }
            issues.AddRange(cycles.OrderBy(issue => issue.Path[0]));
            if (issues.Count != 0) throw new SceneCatalogException(issues);
            LoadOrder = order.AsReadOnly();
        }

        private static List<SceneKey> Postorder(SceneKey[] keys, Dictionary<SceneKey, List<SceneKey>> children)
        {
            var order = new List<SceneKey>(keys.Length);
            var seen = new HashSet<SceneKey>();
            var stack = new Stack<(SceneKey Key, bool Exit)>();
            foreach (var key in keys)
            {
                stack.Push((key, false));
                while (stack.Count > 0)
                {
                    var visit = stack.Pop();
                    if (visit.Exit)
                    {
                        order.Add(visit.Key);
                        continue;
                    }
                    if (!seen.Add(visit.Key)) continue;
                    stack.Push((visit.Key, true));
                    var edges = children[visit.Key];
                    for (int i = edges.Count - 1; i >= 0; i--) stack.Push((edges[i], false));
                }
            }
            return order;
        }
    }
}
