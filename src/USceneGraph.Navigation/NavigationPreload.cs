using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph.Navigation
{
    /// <summary>Score each outgoing edge. Null excludes, larger priorities win. Called on the navigation
    /// thread, possibly twice per change. Keep this function pure. The host always enforces limits.</summary>
    public interface IPreloadStrategy
    {
        int? Priority(ScreenDefinition current, Route candidate, int depth);
    }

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
        private readonly struct RetainedScene
        {
            internal readonly ScreenDefinition Screen;
            internal readonly SceneKey Key;
            internal readonly bool Used;
            internal readonly int Distance;
            internal readonly int? Priority;
            internal readonly string? RequestedBy;
            internal RetainedScene(ScreenDefinition screen, SceneKey key, bool used, int distance, int? priority = null,
                string? requestedBy = null)
            {
                Screen = screen;
                Key = key;
                Used = used;
                Distance = distance;
                Priority = priority;
                RequestedBy = requestedBy;
            }
        }
        private List<RetainedScene> _retained = new();
        private ScenePreloadLimits _limits;
        private IPreloadStrategy? _strategy;
        // Read under _gate. A single physical Hold can serve several planned destinations.
        private NavigationPreloadInfo[] PreloadReasons()
        {
            var reasons = new List<NavigationPreloadInfo>();
            foreach (var item in _retained)
                if (_preloads.TryGetValue(item.Key, out var hold))
                    reasons.Add(new NavigationPreloadInfo(item.Screen.Id, item.Key, hold.Scope.ScopeId,
                        item.Distance, item.Priority, item.Used, item.RequestedBy));
            return reasons.ToArray();
        }

        private int _started, _used, _unused, _failed;
        private TimeSpan _lifetime;

        public NavigationPreloadStats PreloadStats
        {
            get { lock (_gate) return new NavigationPreloadStats(_started, _used, _unused, _failed, _lifetime); }
        }

        public Task<NavigationResult> SetPreloadLimitsAsync(ScenePreloadLimits limits, CancellationToken token = default) =>
            Start(new Change(NavigationAction.Replan, token, value: limits ?? throw new ArgumentNullException(nameof(limits))));

        /// <summary>Re-evaluates even the same strategy. Null restores graph settings.</summary>
        public Task<NavigationResult> SetPreloadStrategyAsync(IPreloadStrategy? strategy, CancellationToken token = default) =>
            Start(new Change(NavigationAction.Replan, token, value: strategy));

        private Dictionary<ScreenDefinition, int> Distances(ScreenDefinition start)
        {
            var result = new Dictionary<ScreenDefinition, int> { [start] = 0 };
            var queue = new Queue<ScreenDefinition>();
            queue.Enqueue(start);
            while (queue.Count > 0)
            {
                var node = queue.Dequeue();
                foreach (var edge in Map.Exits(node))
                    if (result.TryAdd(edge.To, result[node] + 1)) queue.Enqueue(edge.To);
            }
            return result;
        }

        private (List<SceneKey> Scenes, HashSet<ScreenDefinition> Data, Dictionary<ScreenDefinition, int> Distance)
            Plan(ScreenDefinition start, ScenePreloadLimits limits, IPreloadStrategy? strategy, out List<RetainedScene> kept)
        {
            var planned = new List<SceneKey>();
            var retained = kept = new List<RetainedScene>();
            var data = new HashSet<ScreenDefinition>();
            var existing = PreparedItems();
            var enabled = limits.Depth > 0 && limits.MaxScenes > 0 && limits.BudgetMiB > 0;
            var distances = enabled || existing.Length > 0 ? Distances(start) : new Dictionary<ScreenDefinition, int>();
            int Hops(Prepared item) => distances.TryGetValue(item.Screen, out var hops) ? hops : -1;
            if (!enabled) return (planned, data, distances);
            var catalog = _runtime.Catalog;
            var accounted = new HashSet<SceneKey>();
            catalog.AddRequired(accounted, start.Required);
            var residents = _runtime.ResidentKeys();
            long residentData = DataSize();
            long available = limits.BudgetMiB;
            var cached = existing.ToDictionary(item => item.Screen);
            // A marked return edge can select an existing Hold before the retention pass below.
            // Preserve consumption per (screen, scene), including when other pages share a scene.
            var usedKeys = new HashSet<(ScreenDefinition, SceneKey)>(
                _retained.Where(r => r.Used).Select(r => (r.Screen, r.Key)));

            var attributed = new HashSet<(ScreenDefinition, SceneKey)>();
            bool Full() => planned.Count + data.Count >= limits.MaxScenes;
            void ConsiderScene(ScreenDefinition page, SceneKey key, bool used, int? priority = null, string? from = null)
            {
                if (!attributed.Add((page, key))) return;
                var reason = new RetainedScene(page, key, used, distances[page], priority, from);
                if (planned.Contains(key))
                {
                    retained.Add(reason);
                    return;
                }
                if (Full() || accounted.Contains(key)) return;
                var extra = new HashSet<SceneKey>();
                catalog.AddRequired(extra, new[] { key });
                extra.ExceptWith(accounted);
                var size = catalog.EstimatedSize(extra);
                if (size > available || _budget != long.MaxValue &&
                    catalog.EstimatedSize(residents.Union(extra)) > _budget - residentData) return;
                available -= size;
                accounted.UnionWith(extra);
                residents.UnionWith(extra);
                planned.Add(key);
                retained.Add(reason);
            }

            void Consider(ScreenDefinition screen, int? priority, string? from = null)
            {
                if (screen == start)
                {
                    if (_adjacentDepth > 0) data.Add(screen);
                    return;
                }
                if (priority.HasValue)
                    foreach (var key in screen.Required)
                    {
                        bool used = usedKeys.Contains((screen, key));
                        if (!used || distances[screen] <= _adjacentDepth) ConsiderScene(screen, key, used, priority, from);
                    }
                if (screen.Preparation == null || Full() || data.Contains(screen)) return;
                cached.TryGetValue(screen, out var item);
                if (item != null && item.Consumed && Hops(item) > _adjacentDepth) return;
                var cost = screen.Preparation.EstimatedMiB;
                var extraData = item == null ? cost : 0;
                if (cost > available || _budget != long.MaxValue &&
                    catalog.EstimatedSize(residents) > _budget - residentData - extraData) return;
                available -= cost;
                residentData += extraData;
                data.Add(screen);
            }

            var visited = new HashSet<ScreenDefinition> { start };
            var frontier = new List<ScreenDefinition> { start };
            for (int depth = 1; frontier.Count != 0 && depth <= limits.Depth; depth++)
            {
                var next = new List<ScreenDefinition>();
                var routes = frontier.SelectMany(Map.Exits)
                    .Select(r => (Route: r, Priority: strategy != null ? strategy.Priority(start, r, depth)
                        : r.Preload ? (int?)r.Priority : null))
                    .Where(r => r.Priority.HasValue)
                    .OrderByDescending(r => r.Priority).ThenBy(r => r.Route.To.Id, StringComparer.Ordinal);
                foreach (var candidate in routes)
                {
                    var route = candidate.Route;
                    if (!visited.Add(route.To)) continue;
                    next.Add(route.To);
                    Consider(route.To, candidate.Priority, route.From.Id);
                }
                frontier = next;
            }
            // An active Run temporarily replaces its Hold. Remember the origin, not a second lease.
            var filterRetained = strategy != null || _strategy != null;
            var pending = PreloadKeys();
            foreach (var previous in _retained)
            {
                if (filterRetained && !visited.Contains(previous.Screen)) continue;
                if (!distances.TryGetValue(previous.Screen, out int hops)) continue;
                if (hops == 0)
                {
                    if (_adjacentDepth > 0) retained.Add(new RetainedScene(start, previous.Key, true, 0));
                    continue;
                }
                if (previous.Used && hops > _adjacentDepth) continue;
                if (residents.Contains(previous.Key) || pending.Contains(previous.Key))
                    ConsiderScene(previous.Screen, previous.Key, previous.Used);
            }
            // Unused data may stay reachable beyond automatic expansion. Consumed data must also
            // be within the return radius. Shortcuts never reduce the measured distance.
            foreach (var item in existing.Where(i => i.Auto && Hops(i) >= 0 &&
                         (!filterRetained || visited.Contains(i.Screen)) &&
                         (!i.Consumed || Hops(i) <= _adjacentDepth)).OrderBy(Hops))
                Consider(item.Screen, null);
            return (planned, data, distances);
        }

        private bool CanFitAfterRelease(Slot? old, ScreenDefinition target)
        {
            if (_budget == long.MaxValue || Fits(target)) return true;
            var retiring = new HashSet<SceneScope>();
            if (old != null)
            {
                retiring.Add(old.Scope);
                foreach (var section in old.Sessions)
                    if (Volatile.Read(ref section.References) == 1) retiring.Add(section.Scope);
            }
            long data = target.Preparation?.EstimatedMiB ?? 0;
            lock (_gate)
            {
                foreach (var item in _preloads.Values) retiring.Add(item.Scope);
                foreach (var item in _resources.Values)
                    if (item.Screen != target && (item.Pins > 0 || item.Users > (old?.Resource == item ? 1 : 0)))
                        data += item.Screen.Preparation?.EstimatedMiB ?? 0;
            }
            var roots = _runtime.RequiredAfterRelease(retiring);
            var required = new HashSet<SceneKey>();
            _runtime.Catalog.AddRequired(required, roots.Concat(target.Required));
            return _runtime.Catalog.EstimatedSize(required) <= _budget - data;
        }

        private bool Fits(ScreenDefinition screen)
        {
            var resident = new HashSet<SceneKey>();
            _runtime.Catalog.AddRequired(resident, screen.Required);
            resident.UnionWith(_runtime.ResidentKeys());
            return _runtime.Catalog.EstimatedSize(resident) <= _budget - DataSize(screen);
        }

        private async Task<bool> FitsAsync(Change op, ScreenDefinition screen)
        {
            if (_budget == long.MaxValue || Fits(screen)) return true;
            var required = new HashSet<SceneKey>();
            _runtime.Catalog.AddRequired(required, screen.Required);
            foreach (var item in PreparedItems().Where(i => i.Auto && i.Screen != screen && i.Pins == 0 && i.Users == 0)
                         .OrderByDescending(i => i.Distance))
            {
                await RelinquishAsync(item, Interest.Auto);
                if (Fits(screen)) return true;
            }
            foreach (var key in PreloadKeys().Reverse())
            {
                if (required.Contains(key)) continue;
                await DropAsync(op, key, false);
                if (Fits(screen)) return true;
            }
            return false;
        }

        private SceneKey[] PreloadKeys()
        {
            lock (_gate) return _preloads.Keys.ToArray();
        }

        private async Task RetainAdjacentAsync(Change op, ScreenDefinition start)
        {
            if (_adjacentDepth == 0 || !_retained.Any(r => r.Used) || _stopping) return;
            // After close and commit, but before the old view returns Run, take only the Holds
            // that still fit. A return trip must not unload/reload the same physical scene.
            var (wanted, _, _) = Plan(start, _limits, _strategy, out _);
            foreach (var key in wanted)
                if (_retained.Any(r => r.Used && r.Key == key)) await StartHoldAsync(op, key);
        }

        private async Task ReplanAsync(Change op, ScenePreloadLimits limits, IPreloadStrategy? strategy)
        {
            var screen = _current?.Entry.Screen;
            if (screen == null)
            {
                lock (_gate) { _limits = limits; _strategy = strategy; }
                return;
            }
            var (wanted, data, distance) = Plan(screen, limits, strategy, out var kept);
            if (!op.Committed) op.Abort.Token.ThrowIfCancellationRequested();
            var prepared = PreparedItems();
            lock (_gate)
            {
                _limits = limits;
                _strategy = strategy;
                foreach (var item in prepared)
                    item.Distance = distance.TryGetValue(item.Screen, out var hops) ? hops : -1;
                _retained = kept;
            }
            foreach (var held in PreparedItems())
                if (held.Auto && !data.Contains(held.Screen)) await RelinquishAsync(held, Interest.Auto);
            foreach (var target in data)
            {
                if (_stopping) return;
                var retained = Retain(target, Interest.Auto);
                if (retained != null) lock (_gate) retained.Distance = distance[target];
            }
            var used = new HashSet<SceneKey>();
            _runtime.Catalog.AddRequired(used, screen.Required);
            foreach (var key in PreloadKeys())
                if (!wanted.Contains(key)) await DropAsync(op, key, used.Contains(key));
            foreach (var key in wanted) _ = StartHoldAsync(op, key);
        }

        private Task StartHoldAsync(Change op, SceneKey key)
        {
            if (!_scope.IsOpen || _stopping) return Task.CompletedTask;
            lock (_gate)
                if (_preloads.ContainsKey(key)) return Task.CompletedTask;
            var item = new Speculation(_scope.CreateChild("Preload"));
            lock (_gate)
            {
                _preloads.Add(key, item);
                _started++;
            }
            return PreloadAsync(op, key, item);
        }

        private async Task PreloadAsync(Change op, SceneKey key, Speculation item)
        {
            try
            {
                using var priority = _beginLoading?.Invoke(NavigationLoad.Speculative);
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
            lock (_gate) _retained.Clear();
            foreach (var key in PreloadKeys()) await DropAsync(op, key, false);
            foreach (var item in PreparedItems())
                if (item.Auto) await RelinquishAsync(item, Interest.Auto);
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
