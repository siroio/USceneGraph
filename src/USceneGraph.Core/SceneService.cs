using System;
using System.Collections.Generic;
using System.Linq;

namespace USceneGraph
{
    /// <summary>A required export and the scenes that must hold its provider while they run.</summary>
    public sealed class SceneService
    {
        public string Name { get; }
        public SceneKey Provider { get; }
        public string ExportId { get; }
        public string Contract { get; }
        public IReadOnlyList<SceneKey> RequiredBy { get; }

        public SceneService(string name, SceneKey provider, string exportId, string contract, params SceneKey[] requiredBy)
        {
            if (string.IsNullOrWhiteSpace(name) || provider == default || string.IsNullOrWhiteSpace(exportId) ||
                string.IsNullOrWhiteSpace(contract) || requiredBy == null || requiredBy.Any(key => key == default))
                throw new ArgumentException("USG007 Invalid service declaration: " + name);
            Name = name;
            Provider = provider;
            ExportId = exportId;
            Contract = contract;
            RequiredBy = Array.AsReadOnly(requiredBy.Distinct().OrderBy(k => k).ToArray());
        }

        public SceneRef<T> Reference<T>() where T : class => typeof(T).FullName == Contract ?
            new SceneRef<T>(Provider, ExportId) : throw new ArgumentException("USG007 Wrong contract: " + Name);
    }

    public sealed partial class SceneCatalog
    {
        private readonly Dictionary<string, SceneService> _services = new(StringComparer.Ordinal);
        private readonly Dictionary<SceneKey, List<SceneService>> _provided = new();
        public IReadOnlyList<SceneService> Services { get; private set; } = Array.Empty<SceneService>();

        public SceneService Service(string id) => _services.TryGetValue(id, out var service) ? service :
            throw new ArgumentException("USG007 Unknown service: " + id);

        internal IReadOnlyList<SceneService> ProvidedBy(SceneKey key) => _provided.TryGetValue(key, out var list)
            ? list : Array.Empty<SceneService>();

        private void ResolveServices(IEnumerable<SceneService> services)
        {
            var providers = new Dictionary<SceneKey, HashSet<SceneKey>>();
            foreach (var service in services)
            {
                if (service == null || !Contains(service.Provider) || !_services.TryAdd(service.Name, service))
                    throw new ArgumentException("USG007 Missing or ambiguous service provider: " + service?.Name);
                if (!_provided.TryGetValue(service.Provider, out var list))
                    _provided.Add(service.Provider, list = new List<SceneService>());
                if (list.Any(s => s.ExportId == service.ExportId && s.Contract != service.Contract))
                    throw new ArgumentException("USG007 Conflicting export contract: " + service.Name);
                list.Add(service);
                foreach (var key in service.RequiredBy)
                {
                    if (!Contains(key)) throw new ArgumentException("USG003 Unknown service consumer: " + key);
                    if (!providers.TryGetValue(key, out var required)) providers.Add(key, required = new HashSet<SceneKey>());
                    required.Add(service.Provider);
                }
            }
            Services = Array.AsReadOnly(_services.Values.OrderBy(s => s.Name, StringComparer.Ordinal).ToArray());
            foreach (var pair in providers)
            {
                var item = _items[pair.Key];
                // Preserve duplicates in explicit input so the normal catalog validator can report them.
                var merged = item.Requires.Concat(pair.Value.Except(item.Requires)).ToArray();
                _items[item.Key] = SceneDefinition.ForAsset(item.Key, item.AssetId, merged)
                    .WithPreload(item.EstimatedMiB, item.PreloadPriority, item.PreloadTargets.ToArray());
            }
        }
    }
}
