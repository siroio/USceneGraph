using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;

[assembly: InternalsVisibleTo("USceneGraph.Navigation")]
[assembly: InternalsVisibleTo("USceneGraph.Streaming")]

namespace USceneGraph
{
    public sealed partial class SceneRuntime
    {
        // One writer per subsystem per runtime. No process-wide static host or view state.
        private readonly Dictionary<Type, object> _features = new();
        private readonly HashSet<SceneKey> _resident = new();

        public SceneCatalog Catalog => _catalog;
        internal SynchronizationContext? Context => _context;

        internal T? Feature<T>() where T : class
        {
            lock (_gate) return _features.TryGetValue(typeof(T), out var value) ? (T)value : null;
        }

        internal void Attach<T>(T instance) where T : class
        {
            lock (_gate)
            {
                if (!Root.IsOpen) throw new ObjectDisposedException(nameof(SceneRuntime));
                if (!_features.TryAdd(typeof(T), instance))
                    throw new InvalidOperationException($"This runtime already owns a {typeof(T).Name}.");
            }
        }

        internal void Detach<T>(T instance) where T : class
        {
            lock (_gate)
                if (ReferenceEquals(instance, Feature<T>())) _features.Remove(typeof(T));
        }

        // Called on observation frames. Count the actual union without copying or boxing the set.
        internal bool WithinResidentBudget(long budget)
        {
            if (budget == long.MaxValue) return true;
            lock (_gate)
            {
                foreach (var key in _resident)
                {
                    int size = _catalog[key].EstimatedMiB;
                    if (size < 1 || size > budget) return false;
                    budget -= size;
                }
                return true;
            }
        }

        // Include pending and retiring generations until physical removal is observed.
        // Lower bound for a release-before-load transition. Only direct owners count here:
        // dependencies are expanded once from the remaining roots by the caller.
        internal HashSet<SceneKey> RequiredAfterRelease(HashSet<SceneScope> retiring)
        {
            bool Survives(SceneScope scope)
            {
                for (SceneScope? current = scope; current != null; current = current.Parent)
                    if (retiring.Contains(current)) return false;
                return true;
            }
            var roots = new HashSet<SceneKey>();
            lock (_gate)
            {
                foreach (var key in _resident)
                {
                    var node = _nodes[key];
                    foreach (var lease in node.Leases)
                        if (Survives(lease.Owner)) { roots.Add(key); break; }
                    foreach (var request in node.Pending)
                        if (Survives(request.Scope)) { roots.Add(key); break; }
                }
            }
            return roots;
        }

        internal HashSet<SceneKey> ResidentKeys()
        {
            lock (_gate) return new HashSet<SceneKey>(_resident);
        }
    }

    public sealed partial class SceneCatalog
    {
        /// <summary>The union of the requested scenes and all mandatory dependencies, in load order.</summary>
        public IReadOnlyList<SceneKey> RequiredScenes(IEnumerable<SceneKey> roots)
        {
            var keys = new HashSet<SceneKey>();
            AddRequired(keys, roots);
            var result = new List<SceneKey>(keys.Count);
            foreach (var key in LoadOrder)
                if (keys.Contains(key)) result.Add(key);
            return result.AsReadOnly();
        }

        internal void AddRequired(HashSet<SceneKey> keys, IEnumerable<SceneKey> roots)
        {
            var pending = new Stack<SceneKey>(roots);
            while (pending.Count > 0)
            {
                var key = pending.Pop();
                if (!keys.Add(key)) continue;
                foreach (var child in this[key].Requires) pending.Push(child);
            }
        }

        // Unknown sizes deliberately fail a finite budget check.
        internal long EstimatedSize(IEnumerable<SceneKey> keys)
        {
            long total = 0;
            foreach (var key in keys)
            {
                int size = this[key].EstimatedMiB;
                if (size < 1) return long.MaxValue;
                total += size;
            }
            return total;
        }
    }
}
