using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph.Streaming
{
    /// <summary>複数の観測者の位置を合算し、区画を稼働、先読み、解放する。クエストなど別の所有者の取得は独立して存続する。</summary>
    public sealed partial class WorldStream : IAsyncDisposable
    {
        /// <summary>一つの区画に対する全観測者の要求を合算した値。</summary>
        private struct Need : IComparable<Need>
        {
            /// <summary>集計対象の区画。</summary>
            internal readonly WorldArea Area;

            /// <summary>対象シーンを検索するキー。</summary>
            internal SceneKey Key => Area.Key;

            /// <summary>観測者との最短距離の二乗。</summary>
            internal double Distance;

            /// <summary>退出猶予の期限。通常の要求では未設定。</summary>
            internal double? Until;

            /// <summary>この計画で必要な稼働モード。</summary>
            internal SceneMode Mode;

            /// <summary>進入半径を満たした観測者の数。</summary>
            internal int Observers;

            /// <summary>区画内に少なくとも一人の観測者がいるか。</summary>
            internal bool Underfoot;

            /// <summary>足元や進入範囲のため、予算が厳しいときも維持する要求か。</summary>
            internal bool Required => Mode == SceneMode.Run && !Until.HasValue;

            /// <summary>足元、稼働の必要性、区画の優先度、近さ、キーの順で取得順序を決める。</summary>
            public int CompareTo(Need other)
            {
                int order = other.Underfoot.CompareTo(Underfoot);
                if (order == 0) order = other.Required.CompareTo(Required);
                if (order == 0) order = other.Area.Priority.CompareTo(Area.Priority);
                if (order == 0) order = Distance.CompareTo(other.Distance);
                return order != 0 ? order : Key.CompareTo(other.Key);
            }

            /// <summary>まだ観測者を集計していない区画の要求を作る。</summary>
            internal Need(WorldArea area) : this()
            {
                Area = area;
                Distance = double.PositiveInfinity;
            }
        }

        /// <summary>一つの区画に対して確保済みの所有権と準備確認の結果。</summary>
        private sealed class Claim
        {
            /// <summary>この区画だけを返却するために独立させた所有範囲。</summary>
            internal readonly SceneScope Scope;

            /// <summary>区画の取得を表すハンドル。</summary>
            internal readonly SceneLease Lease;

            /// <summary>診断で再評価せずに参照する直近の準備結果。</summary>
            internal volatile bool LastReady;

            /// <summary>独立したスコープと取得を紐付ける。</summary>
            internal Claim(SceneScope scope, SceneLease lease)
            {
                Scope = scope;
                Lease = lease;
            }
        }

        /// <summary>準備確認の再入を同じスレッド内で検出する。</summary>
        [ThreadStatic] private static WorldStream? _checkingReadiness;

        /// <summary>非同期の検証処理から自身の完了を待つことを防ぐ。</summary>
        private readonly AsyncLocal<Task?> _validating = new();

        /// <summary>計画の公開、取得の差し替え、移動の確定を同期する。</summary>
        private readonly object _gate = new();

        /// <summary>他の利用者とシーンを共有するランタイム。</summary>
        private readonly SceneRuntime _runtime;

        /// <summary>ワールドの取得と移動用の一時取得を束ねる親スコープ。</summary>
        private readonly SceneScope _scope;

        /// <summary>親スコープ終了時の停止処理の登録。</summary>
        private readonly CancellationTokenRegistration _shutdown;

        /// <summary>生成時に検証して複製した設定。</summary>
        private readonly WorldOptions _options;

        /// <summary>観測者が現在保持している区画。</summary>
        private readonly Dictionary<SceneKey, Claim> _claims = new();

        /// <summary>実行中の区画別の取得モードと中止手段。</summary>
        private readonly Dictionary<SceneKey, (SceneMode Mode, CancellationTokenSource Abort)> _loading = new();

        /// <summary>再試行まで保持する失敗理由と時刻。</summary>
        private readonly Dictionary<SceneKey, (AreaState State, string Reason, double Retry)> _errors = new();

        /// <summary>最新の観測位置から決定した要求。</summary>
        private Dictionary<SceneKey, Need> _wanted = new();

        /// <summary>ロック内で次の計画を組み立てるための作業領域。公開時に現在の計画と交換する。</summary>
        private Dictionary<SceneKey, Need> _draft = new();

        /// <summary>集合を書き換えながら走査する際に再利用するキーの一覧。</summary>
        private readonly List<SceneKey> _keys = new();

        /// <summary>一人分の近傍検索の出力先。</summary>
        private readonly List<WorldArea> _near = new();

        /// <summary>複数のセルに現れる区画の重複を除く作業領域。</summary>
        private readonly HashSet<SceneKey> _seen = new();

        /// <summary>次の位置一覧に再利用できる配列。</summary>
        private WorldPoint[] _buffer = Array.Empty<WorldPoint>();

        /// <summary>現在の計画に反映した観測位置。</summary>
        private WorldPoint[] _observers = Array.Empty<WorldPoint>();

        /// <summary>最新の計画の反映を待つ呼び出し元が共有する完了通知。</summary>
        private TaskCompletionSource<bool>? _idle;

        /// <summary>ワールドの後処理まで完了したことを知らせる通知。</summary>
        private readonly TaskCompletionSource<bool> _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>ストリームの終了後に新しい要求を受け付けないための状態。</summary>
        private bool _disposed;

        /// <summary>現在の反映処理中に新しい計画を受け取ったか。</summary>
        private bool _dirty;

        /// <summary>計画を差し替えるたびに進める世代。</summary>
        private long _revision;

        /// <summary>直近の計画で近傍検索が調べた区画の延べ数。</summary>
        private int _inspected;

        /// <summary>直近の更新時刻。解放猶予と再試行の判定に使う秒単位の値。</summary>
        private double _time;

        /// <summary>位置の変化がなくても退出猶予や再試行を見直す次の時刻。</summary>
        private double _nextReview;

        /// <summary>例外が発生したときに診断用に残すメッセージ。</summary>
        private string? _lastError;

        /// <summary>このワールドで使う区画の空間索引。</summary>
        public WorldIndex Index { get; }

        /// <summary>ランタイムに登録されたワールドを取得する。</summary>
        /// <param name="runtime">検索するランタイム。</param>
        /// <returns>登録済みのワールド。存在しない場合は null。</returns>
        public static WorldStream? Find(SceneRuntime runtime) => runtime.Feature<WorldStream>();

        /// <summary>区画がカタログに登録済みか検査し、観測用の所有スコープを作る。</summary>
        /// <param name="runtime">区画を取得するランタイム。</param>
        /// <param name="index">区画の空間索引。</param>
        /// <param name="options">稼働半径や予算の設定。検証済みの複製を使う。</param>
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
            catch
            {
                _ = _scope.DisposeAsync();
                throw;
            }
            _shutdown = _scope.Lifetime.Register(Stop);
        }

        /// <summary>観測範囲の外でも区画を使えるように、指定した所有者の取得を追加する。</summary>
        /// <param name="owner">クエストやイベントなどの所有範囲。</param>
        /// <param name="key">保持対象の区画。</param>
        /// <param name="mode">要求する稼働モード。</param>
        /// <param name="reason">診断に表示する保持理由。</param>
        /// <param name="token">取得のキャンセル要求。</param>
        /// <returns>所有者が利用後に返す取得ハンドル。</returns>
        public Task<SceneLease> PinAsync(SceneScope owner, SceneKey key, SceneMode mode, string reason,
            CancellationToken token = default)
        {
            if (!Index.Contains(key) || owner.RuntimeId != _runtime.RuntimeId)
                throw new ArgumentException("A pin requires an area and an owner in this world.");
            lock (_gate) CheckOpen();
            return owner.AcquireAsync(key, mode, reason, token);
        }

        /// <summary>終了中の要求と、移動確定中の変更を拒否する。</summary>
        private void CheckOpen()
        {
            if (_disposed || !_scope.IsOpen) throw new ObjectDisposedException(nameof(WorldStream));
            if (_committingClaims != null) throw new InvalidOperationException("Do not change the world in the transfer commit callback.");
        }

        /// <summary>ワールドの内部コールバックから自分自身の完了を待つ操作を拒否する。</summary>
        private void CheckWait()
        {
            _runtime.EnsureOutsideHook();
            if (_committingClaims != null || _checkingReadiness == this || _validating.Value is { IsCompleted: false })
                throw new InvalidOperationException("A world callback cannot wait on its own operation.");
        }

        /// <summary>観測による取得と解放に加え、進行中の移動の検証と後処理が終わるまで待つ。</summary>
        /// <returns>進行中の区画の更新と移動が収束した時点で完了するタスク。</returns>
        public Task WhenIdleAsync()
        {
            lock (_gate)
            {
                CheckWait();
                if (_transfersIdle == null) return _idle?.Task ?? Task.CompletedTask;
                return _idle == null ? _transfersIdle.Task : Task.WhenAll(_idle.Task, _transfersIdle.Task);
            }
        }

        /// <summary>一人分の観測位置を配列に包まずに更新する。複数人から切り替えると先頭以外の観測は終了する。</summary>
        /// <param name="observer">観測者の現在位置。</param>
        /// <param name="timeSeconds">前回から逆行しない時刻を秒で指定する。</param>
        /// <returns>観測による取得や返却の反映を待つタスク。</returns>
        /// <exception cref="ArgumentOutOfRangeException">時刻が有限でないか前回より小さい場合。</exception>
        public Task UpdateAsync(WorldPoint observer, double timeSeconds)
        {
            _runtime.EnsureOutsideHook();
            return ApplyPositions(timeSeconds, observer, null);
        }

        /// <summary>最新の観測位置を反映する。古いフレームの位置は順番待ちに残さない。</summary>
        /// <param name="observers">添字で観測者を識別する位置一覧。空なら退出猶予を待たずに観測分を解放する。</param>
        /// <param name="timeSeconds">前回から逆行しない時刻を秒で指定する。</param>
        /// <returns>更新内容の反映待ち。個別区画の失敗は Inspect で確認する。</returns>
        /// <exception cref="ArgumentOutOfRangeException">時刻が有限でないか前回より小さい場合。</exception>
        public Task UpdateAsync(IEnumerable<WorldPoint> observers, double timeSeconds)
        {
            _runtime.EnsureOutsideHook();
            if (observers == null) throw new ArgumentNullException(nameof(observers));
            var source = observers as IReadOnlyList<WorldPoint> ?? observers.ToArray();
            return ApplyPositions(timeSeconds, default, source);
        }

        /// <summary>一覧がない場合は一人分の座標を読み、同じバッファと計画処理に渡す。</summary>
        private Task ApplyPositions(double timeSeconds, WorldPoint single, IReadOnlyList<WorldPoint>? group)
        {
            List<CancellationTokenSource>? cancel;
            bool start;
            Task settled;
            lock (_gate)
            {
                CheckOpen();
                if (!WorldPoint.Finite(timeSeconds) || timeSeconds < _time)
                    throw new ArgumentOutOfRangeException(nameof(timeSeconds));
                int count = group?.Count ?? 1;
                if (timeSeconds < _nextReview && Unchanged(single, group, count))
                {
                    _time = timeSeconds;
                    return _idle?.Task ?? Task.CompletedTask;
                }
                var points = _buffer.Length == count ? _buffer : new WorldPoint[count];
                for (int i = 0; i < points.Length; i++)
                    points[i] = _transfer?.Observer == i ? _observers[i] : group?[i] ?? single;
                _time = timeSeconds;
                Plan(points, points.Length == 0);
                if (Settled()) return Task.CompletedTask;
                cancel = Superseded();
                if (_transfer != null && _transfer.Observer >= points.Length)
                {
                    (cancel ??= new()).Add(_transfer.Abort);
                    _transfer = null;
                }
                settled = Signal(out start);
            }
            CancelAll(cancel);
            if (start) _ = PumpAsync();
            return settled;
        }

        /// <summary>同じ観測位置で再計画を省略できるか確認する。停止中でも他の利用者による予算の変化を考慮する。</summary>
        private bool Unchanged(WorldPoint single, IReadOnlyList<WorldPoint>? group, int count)
        {
            if (count != _observers.Length) return false;
            for (int i = 0; i < count; i++)
            {
                if (_transfer?.Observer == i) continue;
                var point = group?[i] ?? single;
                if (point.X != _observers[i].X || point.Z != _observers[i].Z) return false;
            }
            bool optional = false;
            foreach (var pair in _claims)
            {
                if (!pair.Value.Lease.IsValid) return false;
                if (pair.Value.Lease.Mode == SceneMode.Hold ||
                    _wanted.TryGetValue(pair.Key, out var need) && need.Until.HasValue) optional = true;
            }
            return _idle != null || !optional || _runtime.WithinResidentBudget(_options.MaxResidentMiB);
        }

        /// <summary>現在の取得がすべて有効であり、計画と一致しているか調べる。</summary>
        private bool Settled()
        {
            if (_idle != null || _transfer != null || _claims.Count != _wanted.Count || _errors.Count != 0)
                return false;
            foreach (var pair in _claims)
                if (!pair.Value.Lease.IsValid || !_wanted.TryGetValue(pair.Key, out var need) ||
                    pair.Value.Lease.Mode != need.Mode) return false;
            return _runtime.WithinResidentBudget(_options.MaxResidentMiB);
        }

        /// <summary>観測位置から次の要求を組み立て、完成後に位置と要求をまとめて差し替える。</summary>
        private void Plan(WorldPoint[] points, bool relocated = false)
        {
            var inspected = CollectNearbyAreas(points);
            _nextReview = double.PositiveInfinity;
            SelectModes(relocated);
            ReviewRetries();

            (_draft, _wanted) = (_wanted, _draft);
            _buffer = _observers;
            _observers = points;
            _inspected = inspected;
            _revision++;
        }

        /// <summary>観測者の近くの区画を集め、最短距離、進入した人数、足元の判定を集計する。</summary>
        private int CollectNearbyAreas(WorldPoint[] points)
        {
            _draft.Clear();
            _keys.Clear();
            var enter = _options.EnterRadius * _options.EnterRadius;
            var radius = Math.Max(_options.PreloadRadius, _options.ExitRadius);
            int total = 0;
            foreach (var point in points)
            {
                total += Index.Query(point, radius, _near, _seen);
                foreach (var area in _near)
                {
                    if (!_draft.TryGetValue(area.Key, out var need))
                    {
                        _keys.Add(area.Key);
                        need = new Need(area);
                    }
                    double distance = area.DistanceSquared(point);
                    need.Distance = Math.Min(distance, need.Distance);
                    if (distance <= enter) need.Observers++;
                    if (area.Contains(point)) need.Underfoot = true;
                    _draft[area.Key] = need;
                }
            }
            return total;
        }

        /// <summary>進入と退出の半径、退出猶予、先読み半径から区画ごとの要求を決める。</summary>
        /// <remarks>観測範囲の外でも、直前まで稼働していた区画は退出猶予を検査する。</remarks>
        private void SelectModes(bool relocated)
        {
            var enter = _options.EnterRadius * _options.EnterRadius;
            var exit = _options.ExitRadius * _options.ExitRadius;
            var warm = _options.PreloadRadius * _options.PreloadRadius;
            foreach (var old in _wanted.Values)
                if (old.Mode == SceneMode.Run && _draft.TryAdd(old.Key, new Need(old.Area)))
                    _keys.Add(old.Key);

            foreach (var key in _keys)
            {
                var need = _draft[key];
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
                    _draft.Remove(key);
                    continue;
                }
                _draft[key] = need;
            }
        }

        /// <summary>再試行の時刻を過ぎた失敗や、現在の要求に当てはまらない失敗を取り除く。</summary>
        private void ReviewRetries()
        {
            _keys.Clear();
            if (_errors.Count != 0) _keys.AddRange(_errors.Keys);
            foreach (var key in _keys)
            {
                if (!_draft.TryGetValue(key, out var request) || _errors[key].Retry <= _time ||
                    !_wanted.TryGetValue(key, out var old) || request.Mode != old.Mode || request.Underfoot != old.Underfoot)
                    _errors.Remove(key);
                else _nextReview = Math.Min(_nextReview, _errors[key].Retry);
            }
        }

        /// <summary>最新の計画では不要または別モードになった取得の中止元を集める。</summary>
        private List<CancellationTokenSource>? Superseded()
        {
            List<CancellationTokenSource>? cancelled = null;
            foreach (var pair in _loading)
            {
                if (_wanted.TryGetValue(pair.Key, out var need) && need.Mode == pair.Value.Mode) continue;
                (cancelled ??= new()).Add(pair.Value.Abort);
            }
            return cancelled;
        }

        /// <summary>計画から外れたロードの中止通知を、ロックを離れた後で送る。</summary>
        private static void CancelAll(List<CancellationTokenSource>? cancelled)
        {
            if (cancelled == null) return;
            foreach (var source in cancelled) Cancel(source);
        }

        /// <summary>未反映の計画を記録し、反映を担当する処理を開始する必要があるか返す。</summary>
        private Task Signal(out bool start)
        {
            _dirty = true;
            start = _idle == null;
            _idle ??= new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            return _idle.Task;
        }

        /// <summary>終了処理と競合した場合でも残りの中止処理を進める。</summary>
        private static void Cancel(CancellationTokenSource source)
        {
            try { source.Cancel(); }
            catch (ObjectDisposedException) { }
            catch (AggregateException) { }
        }

        /// <summary>ゲーム側の準備確認の前後で取得が有効か調べ、診断用に結果を保存する。</summary>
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

        /// <summary>指定した点を含む全区画が稼働し、ゲーム側の準備条件も満たすか確認する。</summary>
        /// <param name="point">スポーンなどを予定する位置。</param>
        /// <returns>区画が存在し、すべて準備済みの場合だけ true。</returns>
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

        /// <summary>進入半径内に観測者がおり、対象区画を表示できるか確認する。</summary>
        /// <param name="key">確認する区画のキー。</param>
        /// <returns>対象区画が稼働中で、表示を必要とする観測者がいれば true。</returns>
        public bool IsVisible(SceneKey key)
        {
            Claim claim;
            lock (_gate)
                if (_disposed || !_wanted.TryGetValue(key, out var need) || need.Observers == 0 ||
                    !_claims.TryGetValue(key, out claim!)) return false;
            return Ready(Index[key], claim);
        }

        /// <summary>直近の観測結果。時刻、要求の状態、準備確認も照合した上で再利用する。</summary>
        private WorldSnapshot? _inspection;

        /// <summary>直近の準備確認を使って状態を読み取る。診断のためにゲーム側の判定関数を再実行しない。</summary>
        /// <returns>呼び出し時点の区画ごとの状態と処理状況。</returns>
        public WorldSnapshot Inspect()
        {
            lock (_gate)
            {
                if (_inspection != null && Matches(_inspection)) return _inspection;

                var areas = new AreaSnapshot[_wanted.Count];
                int index = 0;
                foreach (var need in _wanted.Values)
                {
                    var details = DescribeArea(need);
                    areas[index++] = new AreaSnapshot(need.Key, details.State, need.Observers, details.Remaining,
                        need.Observers > 0 && details.State == AreaState.Active, details.Scope, details.Error);
                }
                if (areas.Length > 1) Array.Sort(areas, static (a, b) => a.Key.CompareTo(b.Key));
                return _inspection = new WorldSnapshot(_revision, _observers.Length, _inspected, _idle != null,
                    _transfer?.Id, areas, _lastError);
            }
        }

        /// <summary>同じ観測計画のまま起こるロード完了、足場の変化、退出猶予の経過も検出する。</summary>
        private bool Matches(WorldSnapshot snapshot)
        {
            if (snapshot.Revision != _revision || snapshot.Observers != _observers.Length ||
                snapshot.Inspected != _inspected || snapshot.Busy != (_idle != null) ||
                snapshot.TransferId != _transfer?.Id || snapshot.LastError != _lastError ||
                snapshot.Areas.Count != _wanted.Count) return false;

            for (int i = 0; i < snapshot.Areas.Count; i++)
            {
                var area = snapshot.Areas[i];
                if (!_wanted.TryGetValue(area.Key, out var need) || area.Observers != need.Observers) return false;
                var details = DescribeArea(need);
                if (area.State != details.State || area.RemainingSeconds != details.Remaining ||
                    area.ScopeId != details.Scope || area.Error != details.Error) return false;
            }
            return true;
        }

        /// <summary>保有中の取得と最後の判定から、区画の表示に必要な値を読み出す。</summary>
        private (AreaState State, double Remaining, long? Scope, string? Error) DescribeArea(Need need)
        {
            _claims.TryGetValue(need.Key, out var claim);
            var state = AreaState.Waiting;
            string? reason = null;
            if (_errors.TryGetValue(need.Key, out var failure)) (state, reason) = (failure.State, failure.Reason);
            else if (claim != null && claim.Lease.IsValid && claim.Lease.Mode == need.Mode)
                state = need.Mode == SceneMode.Hold ? AreaState.Held : need.Until != null ? AreaState.Grace :
                    claim.LastReady ? AreaState.Active : AreaState.NotReady;
            return (state, Math.Max(0, (need.Until ?? _time) - _time), claim?.Scope.ScopeId, reason);
        }
    }
}
