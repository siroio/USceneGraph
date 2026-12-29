using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph.Navigation
{
    public readonly struct NavigationPreloadStats
    {
        public int Started { get; }
        public int Used { get; }
        public int Unused { get; }
        public int Failed { get; }
        public TimeSpan TotalLifetime { get; }
        internal NavigationPreloadStats(int started, int used, int unused, int failed, TimeSpan age)
        {
            Started = started;
            Used = used;
            Unused = unused;
            Failed = failed;
            TotalLifetime = age;
        }
    }

    public sealed partial class NavigationHost
    {
        private sealed class Speculation
        {
            internal readonly SceneScope Scope;
            internal CancellationTokenRegistration Lifetime;
            internal readonly Stopwatch Age = Stopwatch.StartNew();
            internal Speculation(SceneScope scope) => Scope = scope;
        }

        private readonly Dictionary<SceneKey, Speculation> _preloads = new();
        private ScenePreloadLimits _limits;
        private int _started, _used, _unused, _failed;
        private TimeSpan _lifetime;

        public NavigationPreloadStats PreloadStats
        {
            get { lock (_gate) return new NavigationPreloadStats(_started, _used, _unused, _failed, _lifetime); }
        }

        public Task<NavigationResult> SetPreloadLimitsAsync(ScenePreloadLimits limits, CancellationToken token = default) =>
            Start(new Change(NavigationAction.Replan, token, value: limits ?? throw new ArgumentNullException(nameof(limits))));

        private List<SceneKey> Plan(ScreenDefinition start)
        {
            var planned = new List<SceneKey>();
            if (_limits.Depth == 0 || _limits.MaxScenes == 0 || _limits.BudgetMiB == 0) return planned;
            var catalog = _runtime.Catalog;
            var accounted = new HashSet<SceneKey>();
            catalog.AddRequired(accounted, start.Required);
            var residents = _runtime.ResidentKeys();
            var visited = new HashSet<ScreenDefinition> { start };
            var frontier = new List<ScreenDefinition> { start };
            long available = _limits.BudgetMiB;
            for (int depth = 1; frontier.Count != 0 && depth <= _limits.Depth; depth++)
            {
                var next = new List<ScreenDefinition>();
                var routes = frontier.SelectMany(Map.Exits).Where(r => r.Preload)
                    .OrderByDescending(r => r.Priority).ThenBy(r => r.To.Id, StringComparer.Ordinal);
                foreach (var route in routes)
                {
                    if (!visited.Add(route.To)) continue;
                    next.Add(route.To);
                    foreach (var key in route.To.Required)
                    {
                        if (planned.Count == _limits.MaxScenes) return planned;
                        if (accounted.Contains(key)) continue;
                        var extra = new HashSet<SceneKey>();
                        catalog.AddRequired(extra, new[] { key });
                        extra.ExceptWith(accounted);
                        var size = catalog.EstimatedSize(extra);
                        if (size > available || (_budget != long.MaxValue && catalog.EstimatedSize(residents.Union(extra)) > _budget))
                            continue;
                        available -= size;
                        accounted.UnionWith(extra);
                        residents.UnionWith(extra);
                        planned.Add(key);
                    }
                }
                frontier = next;
            }
            return planned;
        }

        private async Task<bool> FitsAsync(Change op, ScreenDefinition screen)
        {
            if (_budget == long.MaxValue) return true;
            var required = new HashSet<SceneKey>();
            _runtime.Catalog.AddRequired(required, screen.Required);
            bool Fits() => _runtime.Catalog.EstimatedSize(_runtime.ResidentKeys().Union(required)) <= _budget;
            if (Fits()) return true;
            // Drop only this subsystem's speculative Holds. Protect the target until its Run is valid.
            foreach (var key in PreloadKeys().Reverse())
            {
                if (required.Contains(key)) continue;
                await DropAsync(op, key, false);
                if (Fits()) return true;
            }
            return false;
        }

        private SceneKey[] PreloadKeys()
        {
            lock (_gate) return _preloads.Keys.ToArray();
        }

        private async Task ReplanAsync(Change op)
        {
            var screen = _current?.Entry.Screen;
            if (screen == null) return;
            var wanted = Plan(screen);
            var used = new HashSet<SceneKey>();
            _runtime.Catalog.AddRequired(used, screen.Required);
            foreach (var key in PreloadKeys())
                if (!wanted.Contains(key)) await DropAsync(op, key, used.Contains(key));
            foreach (var key in wanted)
            {
                if (!_scope.IsOpen) return;
                lock (_gate)
                    if (_preloads.ContainsKey(key)) continue;
                var item = new Speculation(_scope.CreateChild("Preload"));
                lock (_gate)
                {
                    _preloads.Add(key, item);
                    _started++;
                }
                _ = PreloadAsync(op, key, item);
            }
        }

        private async Task PreloadAsync(Change op, SceneKey key, Speculation item)
        {
            try
            {
                var lease = await item.Scope.AcquireAsync(key, SceneMode.Hold, "UI preload");
                var registration = lease.Lifetime.Register(() => PreloadLost(key, item));
                lock (_gate)
                {
                    if (_preloads.TryGetValue(key, out var current) && current == item && lease.IsValid)
                    {
                        item.Lifetime = registration;
                        return;
                    }
                }
                registration.Dispose();
                PreloadLost(key, item);
                return;
            }
            catch (Exception error)
            {
                lock (_gate)
                {
                    if (!_preloads.TryGetValue(key, out var current) || current != item) return;
                    _preloads.Remove(key);
                    _failed++;
                    _lifetime += item.Age.Elapsed;
                }
                Log(op, NavigationStatus.Failed, error);
            }
            await ReleaseScopeAsync(op, item.Scope);
        }

        private void PreloadLost(SceneKey key, Speculation item)
        {
            lock (_gate)
            {
                if (!_preloads.TryGetValue(key, out var current) || current != item) return;
                _preloads.Remove(key);
                _failed++;
                _lifetime += item.Age.Elapsed;
            }
            _ = CloseLostAsync(key, item);
        }

        private async Task CloseLostAsync(SceneKey key, Speculation item)
        {
            var failure = new Change(NavigationAction.Replan, default) { Destination = key.Value };
            try
            {
                Log(failure, NavigationStatus.DependencyLost);
                await ReleaseScopeAsync(failure, item.Scope);
            }
            finally { failure.Abort.Dispose(); }
        }

        private async Task DropPreloadsAsync(Change op)
        {
            foreach (var key in PreloadKeys()) await DropAsync(op, key, false);
        }

        private async Task DropAsync(Change op, SceneKey key, bool used)
        {
            Speculation item;
            lock (_gate)
            {
                if (!_preloads.TryGetValue(key, out item!)) return;
                _preloads.Remove(key);
                if (used) _used++; else _unused++;
                _lifetime += item.Age.Elapsed;
            }
            item.Lifetime.Dispose();
            await ReleaseScopeAsync(op, item.Scope);
        }
    }
}
