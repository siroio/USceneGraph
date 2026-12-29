using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph.Streaming
{
    /// <summary>Owns only the leases requested by observers. Time is monotonic, in seconds.</summary>
    public sealed partial class WorldStream : IAsyncDisposable
    {
        private struct Need
        {
            internal readonly WorldArea Area;
            internal SceneKey Key => Area.Key;
            internal double Distance;
            internal double? Until;
            internal SceneMode Mode;
            internal int Observers;
            internal bool Underfoot;
            internal Need(WorldArea area) : this()
            {
                Area = area;
                Distance = double.PositiveInfinity;
            }
        }

        private sealed class Claim
        {
            internal readonly SceneScope Scope;
            internal readonly SceneLease Lease;
            internal volatile bool LastReady;
            internal Claim(SceneScope scope, SceneLease lease) { Scope = scope; Lease = lease; }
        }

        [ThreadStatic] private static WorldStream? _checkingReadiness;
        private readonly AsyncLocal<Task?> _validating = new();
        private readonly object _gate = new();
        private readonly SceneRuntime _runtime;
        private readonly SceneScope _scope;
        private readonly CancellationTokenRegistration _shutdown;
        private readonly WorldOptions _options;
        private readonly Dictionary<SceneKey, Claim> _claims = new();
        private readonly Dictionary<SceneKey, (SceneMode Mode, CancellationTokenSource Abort)> _loading = new();
        private readonly Dictionary<SceneKey, (AreaState State, string Reason, double Retry)> _errors = new();
        private Dictionary<SceneKey, Need> _wanted = new();
        // Used only under _gate. A running reconciliation has its own array of Need values.
        private Dictionary<SceneKey, Need> _draft = new();
        private readonly List<SceneKey> _keys = new();
        private readonly List<WorldArea> _near = new();
        private readonly HashSet<SceneKey> _seen = new();
        private WorldPoint[] _buffer = Array.Empty<WorldPoint>();
        private WorldPoint[] _observers = Array.Empty<WorldPoint>();
        private TaskCompletionSource<bool>? _idle;
        private readonly TaskCompletionSource<bool> _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _disposed, _dirty;
        private long _revision;
        private int _inspected;
        private double _time, _nextReview;
        private string? _lastError;
        public WorldIndex Index { get; }

        public static WorldStream? Find(SceneRuntime runtime) => runtime.Feature<WorldStream>();

        public WorldStream(SceneRuntime runtime, WorldIndex index, WorldOptions? options = null)
        {
            _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
            Index = index ?? throw new ArgumentNullException(nameof(index));
            _options = (options ?? new WorldOptions()).Validate();
            foreach (var area in index.Areas)
                if (!runtime.Catalog.Contains(area.Key))
                    throw new ArgumentException("Unknown area " + area.Key, nameof(index));
            _scope = runtime.Root.CreateChild("WorldStream");
            try { runtime.Attach(this); }
            catch { _ = _scope.DisposeAsync(); throw; }
            _shutdown = _scope.Lifetime.Register(Stop);
        }

        /// <summary>A quest or cutscene owns its pin even after leaving the observation radius.</summary>
        public Task<SceneLease> PinAsync(SceneScope owner, SceneKey key, SceneMode mode, string reason,
            CancellationToken token = default)
        {
            if (!Index.Contains(key) || owner.RuntimeId != _runtime.RuntimeId)
                throw new ArgumentException("A pin requires an area and an owner in this world.");
            lock (_gate) CheckOpen();
            return owner.AcquireAsync(key, mode, reason, token);
        }

        private void CheckOpen()
        {
            if (_disposed || !_scope.IsOpen) throw new ObjectDisposedException(nameof(WorldStream));
            if (_committingClaims != null) throw new InvalidOperationException("Do not change the world in the transfer commit callback.");
        }

        private void CheckWait()
        {
            _runtime.EnsureOutsideHook();
            if (_committingClaims != null || _checkingReadiness == this || _validating.Value is { IsCompleted: false })
                throw new InvalidOperationException("A world callback cannot wait on its own operation.");
        }

        /// <summary>Includes pending observer loads and transfer validation, commit and cleanup.</summary>
        public Task WhenIdleAsync()
        {
            lock (_gate)
            {
                CheckWait();
                if (_transfersIdle == null) return _idle?.Task ?? Task.CompletedTask;
                return _idle == null ? _transfersIdle.Task : Task.WhenAll(_idle.Task, _transfersIdle.Task);
            }
        }

        /// <summary>Replace the desired positions without queuing obsolete movement frames.</summary>
        public Task UpdateAsync(IEnumerable<WorldPoint> observers, double timeSeconds)
        {
            _runtime.EnsureOutsideHook();
            if (observers == null) throw new ArgumentNullException(nameof(observers));
            // Unity sends the same coordinates every frame while standing still. Copy only on a change.
            var source = observers as IReadOnlyList<WorldPoint> ?? observers.ToArray();
            List<CancellationTokenSource> cancel;
            bool start;
            Task settled;
            lock (_gate)
            {
                CheckOpen();
                if (!WorldPoint.Finite(timeSeconds) || timeSeconds < _time)
                    throw new ArgumentOutOfRangeException(nameof(timeSeconds));
                if (timeSeconds < _nextReview && Unchanged(source))
                {
                    _time = timeSeconds;
                    return _idle?.Task ?? Task.CompletedTask;
                }
                var points = _buffer.Length == source.Count ? _buffer : new WorldPoint[source.Count];
                for (int i = 0; i < points.Length; i++)
                    points[i] = _transfer?.Observer == i ? _observers[i] : source[i];
                _time = timeSeconds;
                // No more observations also means no future clock ticks are guaranteed (Unity OnDisable).
                Plan(points, points.Length == 0);
                if (Settled()) return Task.CompletedTask;
                cancel = Superseded();
                if (_transfer != null && _transfer.Observer >= points.Length)
                {
                    cancel.Add(_transfer.Abort);
                    _transfer = null;
                }
                settled = Signal(out start);
            }
            foreach (var pending in cancel) Cancel(pending);
            if (start) _ = PumpAsync();
            return settled;
        }

        private bool Unchanged(IReadOnlyList<WorldPoint> source)
        {
            if (source.Count != _observers.Length) return false;
            for (int i = 0; i < source.Count; i++)
            {
                if (_transfer?.Observer == i) continue;
                var point = source[i];
                if (point.X != _observers[i].X || point.Z != _observers[i].Z) return false;
            }
            bool optional = false;
            foreach (var pair in _claims)
            {
                if (!pair.Value.Lease.IsValid) return false;
                if (pair.Value.Lease.Mode == SceneMode.Hold ||
                    _wanted.TryGetValue(pair.Key, out var need) && need.Until.HasValue) optional = true;
            }
            // A different subsystem can acquire a large scene while all observers are stationary.
            return _idle != null || !optional || _runtime.WithinResidentBudget(_options.MaxResidentMiB);
        }

        private bool Settled()
        {
            if (_idle != null || _transfer != null || _claims.Count != _wanted.Count || _errors.Count != 0)
                return false;
            foreach (var pair in _claims)
                if (!pair.Value.Lease.IsValid || !_wanted.TryGetValue(pair.Key, out var need) ||
                    pair.Value.Lease.Mode != need.Mode) return false;
            return _runtime.WithinResidentBudget(_options.MaxResidentMiB);
        }

        private void Plan(WorldPoint[] points, bool relocated = false)
        {
            var requested = _draft;
            requested.Clear();
            _keys.Clear();
            var enter = _options.EnterRadius * _options.EnterRadius;
            var exit = _options.ExitRadius * _options.ExitRadius;
            var warm = _options.PreloadRadius * _options.PreloadRadius;
            var radius = Math.Max(_options.PreloadRadius, _options.ExitRadius);
            int total = 0;
            foreach (var point in points)
            {
                total += Index.Query(point, radius, _near, _seen);
                foreach (var area in _near)
                {
                    if (!requested.TryGetValue(area.Key, out var need))
                    {
                        _keys.Add(area.Key);
                        need = new Need(area);
                    }
                    double distance = area.DistanceSquared(point);
                    need.Distance = Math.Min(distance, need.Distance);
                    if (distance <= enter) need.Observers++;
                    if (area.Contains(point)) need.Underfoot = true;
                    requested[area.Key] = need;
                }
            }
            // The only non-local visit is to previously active areas that might need exit grace.
            foreach (var old in _wanted.Values)
                if (old.Mode == SceneMode.Run && requested.TryAdd(old.Key, new Need(old.Area)))
                    _keys.Add(old.Key);

            _nextReview = double.PositiveInfinity;
            foreach (var key in _keys)
            {
                var need = requested[key];
                bool active = _wanted.TryGetValue(need.Key, out var before) && before.Mode == SceneMode.Run;
                if (need.Distance <= enter || active && need.Distance <= exit) need.Mode = SceneMode.Run;
                else if (!relocated && active && _claims.TryGetValue(need.Key, out var claim) && claim.Lease.IsValid &&
                    claim.Lease.Mode == SceneMode.Run && (before.Until ?? _time + _options.ExitGraceSeconds) > _time)
                {
                    need.Mode = SceneMode.Run;
                    need.Until = before.Until ?? _time + _options.ExitGraceSeconds;
                    _nextReview = Math.Min(_nextReview, need.Until.Value);
                }
                else if (warm > 0 && need.Distance <= warm) need.Mode = SceneMode.Hold;
                else
                {
                    requested.Remove(key);
                    continue;
                }
                requested[key] = need;
            }
            _keys.Clear();
            if (_errors.Count != 0) _keys.AddRange(_errors.Keys);
            foreach (var key in _keys)
            {
                if (!requested.TryGetValue(key, out var request) || _errors[key].Retry <= _time ||
                    !_wanted.TryGetValue(key, out var old) || request.Mode != old.Mode || request.Underfoot != old.Underfoot)
                    _errors.Remove(key);
                else _nextReview = Math.Min(_nextReview, _errors[key].Retry);
            }
            _draft = _wanted;
            _wanted = requested;
            _buffer = _observers;
            _observers = points;
            _inspected = total;
            _revision++;
        }

        private List<CancellationTokenSource> Superseded() => _loading
            .Where(pair => !_wanted.TryGetValue(pair.Key, out var need) || need.Mode != pair.Value.Mode)
            .Select(pair => pair.Value.Abort).ToList();

        private Task Signal(out bool start)
        {
            _dirty = true;
            start = _idle == null;
            _idle ??= new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            return _idle.Task;
        }

        private static void Cancel(CancellationTokenSource source)
        {
            try { source.Cancel(); }
            catch (ObjectDisposedException) { }
            catch (AggregateException) { }
        }

        private bool Ready(WorldArea area, Claim claim)
        {
            if (_checkingReadiness == this)
                throw new InvalidOperationException("Recursive world readiness check.");
            var lease = claim.Lease;
            var previous = _checkingReadiness;
            _checkingReadiness = this;
            try
            {
                return claim.LastReady = lease.Mode == SceneMode.Run && lease.IsValid &&
                    (_options.Ready?.Invoke(area, lease) ?? true) && lease.IsValid;
            }
            catch (Exception error)
            {
                lock (_gate) _lastError = error.Message;
                return claim.LastReady = false;
            }
            finally { _checkingReadiness = previous; }
        }

        /// <summary>Every overlapping area at the destination must be activated and ready.</summary>
        public bool IsAreaReady(WorldPoint point)
        {
            bool found = false;
            var bucket = Index.At(point);
            for (int i = 0; i < bucket.Count; i++)
            {
                var area = bucket[i];
                if (!area.Contains(point)) continue;
                found = true;
                Claim claim;
                lock (_gate)
                {
                    if (_disposed) return false;
                    if (_committingClaims != null && _committingClaims.TryGetValue(area.Key, out var destination))
                    {
                        if (!destination.LastReady || !destination.Lease.IsValid) return false;
                        continue;
                    }
                    if (!_claims.TryGetValue(area.Key, out claim!)) return false;
                }
                if (!Ready(area, claim)) return false;
            }
            return found;
        }

        public bool IsVisible(SceneKey key)
        {
            Claim claim;
            lock (_gate)
                if (_disposed || !_wanted.TryGetValue(key, out var need) || need.Observers == 0 ||
                    !_claims.TryGetValue(key, out claim!)) return false;
            return Ready(Index[key], claim);
        }

        /// <summary>Reads the last gameplay readiness check. A debugger never runs a game callback.</summary>
        public WorldSnapshot Inspect()
        {
            lock (_gate)
            {
                var areas = _wanted.Values.OrderBy(n => n.Key).Select(need =>
                {
                    _claims.TryGetValue(need.Key, out var claim);
                    var state = AreaState.Waiting;
                    string? reason = null;
                    if (_errors.TryGetValue(need.Key, out var failure)) (state, reason) = (failure.State, failure.Reason);
                    else if (claim != null && claim.Lease.IsValid && claim.Lease.Mode == need.Mode)
                        state = need.Mode == SceneMode.Hold ? AreaState.Held : need.Until != null ? AreaState.Grace :
                            claim.LastReady ? AreaState.Active : AreaState.NotReady;
                    return new AreaSnapshot(need.Key, state, need.Observers,
                        Math.Max(0, (need.Until ?? _time) - _time), need.Observers > 0 && state == AreaState.Active,
                        claim?.Scope.ScopeId, reason);
                }).ToArray();
                return new WorldSnapshot(_revision, _observers.Length, _inspected, _idle != null,
                    _transfer?.Id, areas, _lastError);
            }
        }
    }
}
