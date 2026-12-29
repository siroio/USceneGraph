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
            : this(definitions, preloadLimits, Array.Empty<SceneService>()) { }

        public SceneCatalog(IEnumerable<SceneDefinition> definitions, ScenePreloadLimits preloadLimits,
            IEnumerable<SceneService> services)
        {
            PreloadLimits = preloadLimits ?? throw new ArgumentNullException(nameof(preloadLimits));
            if (definitions == null) throw new ArgumentNullException(nameof(definitions));
            var issues = new List<SceneCatalogIssue>();
            var assets = new Dictionary<string, SceneKey>(StringComparer.Ordinal);
            var locations = new Dictionary<string, SceneKey>(StringComparer.Ordinal);
            foreach (var item in definitions)
            {
                if (item == null) throw new ArgumentException("Null scene definition.", nameof(definitions));
                if (!_items.TryAdd(item.Key, item)) issues.Add(new SceneCatalogIssue("USG009", item.Key));
                else if (!assets.TryAdd(item.AssetId, item.Key))
                    issues.Add(new SceneCatalogIssue("USG009", assets[item.AssetId], item.Key));
                else if (item.LocationKey != null && !locations.TryAdd(item.LocationKey, item.Key))
                    issues.Add(new SceneCatalogIssue("USG009", locations[item.LocationKey], item.Key));
            }
            if (_items.Count == 0) issues.Add(new SceneCatalogIssue("USG009"));

            ResolveServices(services ?? throw new ArgumentNullException(nameof(services)));
            var keys = _items.Keys.OrderBy(key => key).ToArray();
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
                    else children[key].Add(child);
                    previous = child;
                }
            }

            var order = DependencyOrder.Compute(keys, children, Comparer<SceneKey>.Default,
                cycle => issues.Add(new SceneCatalogIssue("USG001", cycle)));
            if (issues.Count != 0) throw new SceneCatalogException(issues);
            LoadOrder = order.AsReadOnly();
        }
    }
}
