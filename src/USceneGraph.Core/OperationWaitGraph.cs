using System;
using System.Collections.Generic;
using System.Threading;

namespace USceneGraph
{
    public sealed class SceneWaitCycleException : InvalidOperationException
    {
        internal SceneWaitCycleException(List<string> path)
            : base("USG008 " + string.Join(" -> ", path)) => Path = path.AsReadOnly();

        public string Code => "USG008";
        public IReadOnlyList<string> Path { get; }
    }

    public sealed class OperationWaitGraph
    {
        private readonly Dictionary<string, SortedDictionary<string, int>> _edges = new(StringComparer.Ordinal);

        // Each successful call must be paired with Dispose in a finally or using block.
        public IDisposable Enter(string from, string to)
        {
            if (string.IsNullOrWhiteSpace(from)) throw new ArgumentException("Missing source operation.", nameof(from));
            if (string.IsNullOrWhiteSpace(to)) throw new ArgumentException("Missing target operation.", nameof(to));
            lock (_edges)
            {
                var path = GraphPath.Find(to, from, Targets);
                if (path != null)
                {
                    path.Insert(0, from);
                    throw new SceneWaitCycleException(path);
                }
                if (!_edges.TryGetValue(from, out var targets))
                    _edges.Add(from, targets = new SortedDictionary<string, int>(StringComparer.Ordinal));
                targets.TryGetValue(to, out int count);
                targets[to] = count + 1;
                return new Registration(() => Remove(from, to));
            }
        }

        private IEnumerable<string> Targets(string from) =>
            _edges.TryGetValue(from, out var targets) ? targets.Keys : Array.Empty<string>();

        private void Remove(string from, string to)
        {
            lock (_edges)
            {
                var targets = _edges[from];
                if (--targets[to] == 0) targets.Remove(to);
                if (targets.Count == 0) _edges.Remove(from);
            }
        }

        public IReadOnlyList<(string From, string To)> Snapshot()
        {
            lock (_edges)
            {
                var snapshot = new List<(string, string)>();
                foreach (var source in _edges)
                    foreach (var target in source.Value)
                        for (int i = 0; i < target.Value; ++i) snapshot.Add((source.Key, target.Key));
                return snapshot.AsReadOnly();
            }
        }
    }

    internal sealed class Registration : IDisposable
    {
        private Action? _release;
        internal Registration(Action release) => _release = release;
        public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
    }
}
