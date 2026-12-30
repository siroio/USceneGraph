using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph
{
    /// <summary>一つの実行環境に属するシーンの要求、物理インスタンス、公開物を管理する。</summary>
    /// <remarks>状態変更は直列に処理する。ロードや通知などホストへの呼び出しは台帳のロックを解放してから行う。</remarks>
    public sealed partial class SceneRuntime : IAsyncDisposable
    {
        /// <summary>一つのシーン定義について、全所有者の要求と現在の物理ロード世代を集約する。</summary>
        private sealed class Node
        {
            /// <summary>不変のロード設定と必須依存先。</summary>
            internal readonly SceneDefinition Definition;

            /// <summary>このシーンが直接必要とするノード。</summary>
            internal readonly Node[] Dependencies;

            /// <summary>このノードへ要求を転送している直接の依存元。</summary>
            internal HashSet<Node>? Parents;

            /// <summary>まだ取得を許可していない要求。</summary>
            internal HashSet<Request>? Pending;

            /// <summary>この世代で有効な取得。依存元からの要求は別に集計する。</summary>
            internal HashSet<SceneLease>? Leases;

            /// <summary>公開物の生存を通知する登録。保持件数には含めない。</summary>
            internal HashSet<SceneObserver>? Observers;

            /// <summary>監視の登録がないシーンでは監視用の集合を作らずに件数を返す。</summary>
            internal int ObserverCount => Observers?.Count ?? 0;

            /// <summary>Run の開始から終了までの公開物と依存先。</summary>
            internal SceneActivation? Activation;

            /// <summary>物理ロードを開始するたびに世代が進む識別子。</summary>
            internal SceneInstanceId Id;

            /// <summary>同じ世代内での再起動を区別する番号。</summary>
            internal long ActivationId;

            /// <summary>全ての直接依存先が、要求されたモードの準備を終えているか。</summary>
            internal bool DependenciesReady(SceneMode mode)
            {
                foreach (var dependency in Dependencies)
                    if (!dependency.Ready(mode)) return false;
                return true;
            }

            /// <summary>現在の物理状態、または実行中の処理段階。</summary>
            internal ScenePhase Phase;

            /// <summary>直接の依存先にすでに転送した要求の強さ。</summary>
            internal SceneMode Forwarded;

            /// <summary>直接の依存先がロードを終えた順序。返却時に逆順で使う。</summary>
            internal DependencyOrder? HoldOrder;

            /// <summary>直接の依存先が起動を終えた順序。停止時に逆順で使う。</summary>
            internal DependencyOrder? RunOrder;

            /// <summary>予約、取得、依存元から受けた Run 要求の合計。</summary>
            internal int Runs;

            /// <summary>予約、取得、依存元から受けた Hold 要求の合計。</summary>
            internal int Holds;

            /// <summary>状態の再評価待ちに登録されているか。</summary>
            internal bool Dirty;

            /// <summary>ロード待ちの登録。List が null の間は待ち行列から外れており、次のロードで再利用できる。</summary>
            internal LinkedListNode<Node>? LoadSlot;

            /// <summary>待ち行列に入った時点のロード開始回数。</summary>
            internal long EnqueuedAt;

            /// <summary>検証、起動、停止、アンロードを依頼する物理的な実体。</summary>
            internal ISceneInstance? Instance;

            /// <summary>完了通知を受け付ける現在の操作。遅れて戻る他の操作と区別する。</summary>
            internal Operation? Work;

            /// <summary>現在の起動を利用する処理へ終了を知らせるキャンセル元。</summary>
            internal CancellationTokenSource? Lifetime;

            /// <summary>停止を発生させた返却元までの経路。</summary>
            internal CleanupPath? StopOwner;

            /// <summary>アンロードを発生させた返却元までの経路。</summary>
            internal CleanupPath? UnloadOwner;

            /// <summary>障害によって新規の利用から隔離されたか。</summary>
            internal bool Isolated;

            /// <summary>外部の操作で物理シーンが消失したか。</summary>
            internal bool Missing;

            /// <summary>隔離解除の際に再開する未完了の後処理。</summary>
            internal ScenePhase RetryPhase;

            /// <summary>最後に観測した操作失敗。診断と再試行の判断に使う。</summary>
            internal SceneOperationException? LastFailure;

            /// <summary>シーンを未ロードの世代 0 として登録し、直接の依存先を接続する。</summary>
            internal Node(SceneDefinition definition, Guid runtime, Node[] dependencies)
            {
                Definition = definition;
                Id = new SceneInstanceId(runtime, definition.Key, 0);
                Dependencies = dependencies;
            }

            /// <summary>要求を合算した目標状態。Run を優先し、Hold だけなら停止したままロード状態を保つ。</summary>
            internal SceneMode Target => Runs > 0 ? SceneMode.Run : Holds > 0 ? SceneMode.Hold : SceneMode.None;

            /// <summary>進行中の操作と要求が残っておらず、隔離中の実体を安全に再処理できるか。</summary>
            internal bool CanRetryCleanup => Phase == ScenePhase.Quarantined && Work == null &&
                Target == SceneMode.None && Instance != null;

            /// <summary>現在の物理状態が要求を満たしているか。稼働中の実体は Hold も満たす。</summary>
            internal bool Ready(SceneMode mode) =>
                Phase == ScenePhase.Active || (mode == SceneMode.Hold && Phase == ScenePhase.Held);
        }

        /// <summary>待機中の Hold が、前景の Run を優先して待つロード開始回数の上限。</summary>
        private const int MaxHoldBypasses = 8;

        /// <summary>要求、世代、待ち行列を保護する。ホストの処理や利用者の継続はこのロックの外で呼ぶ。</summary>
        private readonly object _gate = new();

        /// <summary>静的な処理と今回の対象を別々に保存し、キューへの登録ごとにクロージャを作らない。</summary>
        private readonly struct WorkItem
        {
            /// <summary>処理の対象。実行までの間だけキューが保持する。</summary>
            private readonly object _state;

            /// <summary>対象の型に合わせて登録した処理。</summary>
            private readonly Delegate _action;

            /// <summary>登録時の型に戻して呼び出す処理。同じ型の項目で共有する。</summary>
            private readonly Action<SceneRuntime, Delegate, object> _invoke;

            /// <summary>対象と処理の型の一致を保証する Create からだけ構築する。</summary>
            private WorkItem(object state, Delegate action, Action<SceneRuntime, Delegate, object> invoke)
            {
                _state = state;
                _action = action;
                _invoke = invoke;
            }

            /// <summary>対象の型をコンパイル時に検査し、異なる種類の処理を一つのキューで扱えるようにする。</summary>
            internal static WorkItem Create<T>(T state, Action<SceneRuntime, T> action) where T : class =>
                new(state, action, static (runtime, callback, value) => ((Action<SceneRuntime, T>)callback)(runtime, (T)value));

            /// <summary>キューから取り出した処理を実行する。</summary>
            internal void Invoke(SceneRuntime runtime) => _invoke(runtime, _action, _state);
        }

        /// <summary>同期的に完了するローダーでも再帰せずに、状態変更を順番に処理するキュー。</summary>
        private readonly Queue<WorkItem> _events = new();

        /// <summary>ロックを離れてから呼ぶローダー、通知、完了処理。</summary>
        private readonly Queue<WorkItem> _effects = new();

        /// <summary>要求や状態が変化し、次の操作を決め直すノード。</summary>
        private readonly Queue<Node> _dirty = new();

        /// <summary>予約の集合を変更する前に、今回の処理で許可できるものだけを退避する。</summary>
        private readonly List<Request> _grants = new();

        /// <summary>必須依存の準備を終えて物理ロードの空き枠を待つノード。</summary>
        private readonly LinkedList<Node> _ready = new();

        /// <summary>取得や子の終了が進み、閉じる手順を続行できる所有範囲。</summary>
        private readonly Queue<SceneScope> _closing = new();

        /// <summary>すべての操作が落ち着くのを待っている呼び出し元。</summary>
        private readonly List<TaskCompletionSource<bool>> _idle = new();

        /// <summary>カタログと同じキーで参照できるシーンごとの実行状態。</summary>
        private readonly Dictionary<SceneKey, Node> _nodes;

        /// <summary>ホストが指定した状態変更とコールバックの実行先。</summary>
        private readonly SynchronizationContext? _context;

        /// <summary>物理シーンのロードを担当するホストの実装。</summary>
        private readonly ISceneLoader _loader;

        /// <summary>同時に実行できる物理ロードの上限。</summary>
        private readonly int _maxLoads;

        /// <summary>開始から完了通知までの物理ロード数。依存待ち、起動、停止、アンロードは枠を使わない。</summary>
        private int _loads;

        /// <summary>待機完了の判定で追跡している操作の数。</summary>
        private int _operations;

        /// <summary>最後に割り当てた所有スコープ番号。</summary>
        private long _lastScope;

        /// <summary>最後に許可した取得の番号。</summary>
        private long _lastLease;

        /// <summary>取得前の待機から履歴を結び付ける要求番号の採番元。</summary>
        private long _lastRequest;

        /// <summary>ホストに渡す処理ごとの操作番号の採番元。</summary>
        private long _lastOperation;

        /// <summary>待機時間をロード開始回数で測るための累計。</summary>
        private long _dispatchCount;

        /// <summary>キューの処理を予約済み、または処理を実行中か。</summary>
        private bool _pumping;

        /// <summary>同じカタログから作った別の実行環境と区別する識別子。</summary>
        public Guid RuntimeId { get; } = Guid.NewGuid();

        /// <summary>すべての所有者の親となるスコープ。ここに属する取得は個別に返すか、終了時に回収する。</summary>
        public SceneScope Root { get; }

        /// <summary>非同期の操作間で新しい待機を始める前に循環を検査するグラフ。</summary>
        public OperationWaitGraph Waits { get; } = new();

        /// <summary>検証済みのカタログを使って独立した実行環境を作成する。</summary>
        /// <param name="catalog">シーンと依存関係の定義。</param>
        /// <param name="loader">対象のエンジンで物理シーンを読み込む実装。</param>
        /// <param name="options">同時ロード数、期限、診断履歴、ホストの同期先。省略時は既定値を使用する。</param>
        public SceneRuntime(SceneCatalog catalog, ISceneLoader loader, SceneRuntimeOptions? options = null)
        {
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            _loader = loader ?? throw new ArgumentNullException(nameof(loader));
            options ??= new SceneRuntimeOptions();
            if (options.MaxConcurrentLoads < 1) throw new ArgumentOutOfRangeException(nameof(options.MaxConcurrentLoads));
            if (options.HistoryCapacity < 0) throw new ArgumentOutOfRangeException(nameof(options.HistoryCapacity));
            _capacity = options.HistoryCapacity;
            _maxLoads = options.MaxConcurrentLoads;
            _timeout = CheckDuration(options.OperationTimeout, nameof(options.OperationTimeout), false);
            _grace = CheckDuration(options.CancellationGracePeriod, nameof(options.CancellationGracePeriod), true);
            _catalog = catalog;
            _trackDependencyReads = options.TrackDependencyReads;
            _context = options.SynchronizationContext;
            _nodes = new Dictionary<SceneKey, Node>(catalog.LoadOrder.Count);
            foreach (var key in catalog.LoadOrder)
            {
                var definition = catalog[key];
                var required = definition.Requires;
                var children = required.Count == 0 ? Array.Empty<Node>() : new Node[required.Count];
                for (int i = 0; i < children.Length; i++) children[i] = _nodes[required[i]];
                _nodes.Add(key, new Node(definition, RuntimeId, children));
            }
            Root = new SceneScope(this, null, "App", ++_lastScope);
            _preloadLimits = catalog.PreloadLimits;
            if (catalog.HasPreloadTargets) _preloads = new PreloadSession(Root.CreateChild("AutoPreload"));
        }

        /// <summary>ルートスコープを閉じ、所有する要求と取得の回収を待つ。</summary>
        /// <returns>ランタイムが所有するスコープの終了処理を待つタスク。</returns>
        public ValueTask DisposeAsync() => Root.DisposeAsync();

        /// <summary>現在のキューと実行中の物理操作が収束するまで待つ。</summary>
        /// <returns>現在の処理が落ち着いた時点で完了するタスク。利用中のシーンがあっても完了する。</returns>
        /// <remarks>保持中のシーンや公開値には影響しない。</remarks>
        public Task WhenIdleAsync()
        {
            EnsureOutsideHook();
            lock (_gate)
            {
                if (!_pumping && _operations == 0) return Task.CompletedTask;
                var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _idle.Add(completion);
                return completion.Task;
            }
        }

        /// <summary>ロックを離れてから順番に実行する通知を予約する。</summary>
        private void Defer(Action effect) => Defer(effect, static (_, action) => action());

        /// <summary>利用者の処理をロックの外で呼ぶため、対象と処理を組にして予約する。</summary>
        private void Defer<T>(T state, Action<SceneRuntime, T> effect) where T : class =>
            _effects.Enqueue(WorkItem.Create(state, effect));

        /// <summary>対象を既に保持する処理を状態変更キューへ登録する。</summary>
        private void Post(Action change) => Post(change, static (_, action) => action());

        /// <summary>要求をキューへ入れ、実行担当がいないときだけ処理を起動する。</summary>
        private void Post<T>(T state, Action<SceneRuntime, T> change) where T : class
        {
            lock (_gate)
            {
                _events.Enqueue(WorkItem.Create(state, change));
                if (_pumping) return;
                _pumping = true;
            }
            if (_context != null && SynchronizationContext.Current != _context)
                _context.Post(static state => ((SceneRuntime)state!).Pump(), this);
            else Pump();
        }

        /// <summary>状態変更をロック内で順に反映し、外部に渡す通知と処理をロック外で実行する。</summary>
        private void Pump()
        {
            while (true)
            {
                lock (_gate)
                {
                    if (_events.Count == 0)
                    {
                        _pumping = false;
                        if (_operations == 0)
                        {
                            foreach (var idle in _idle) idle.TrySetResult(true);
                            _idle.Clear();
                        }
                        return;
                    }
                    _events.Dequeue().Invoke(this);
                    Settle();
                    DiagnosticsChanged();
                }
                while (_effects.Count > 0) _effects.Dequeue().Invoke(this);
            }
        }

        /// <summary>同じノードを重複させずに再評価の対象に加える。</summary>
        private void Mark(Node node)
        {
            if (node.Dirty) return;
            node.Dirty = true;
            _dirty.Enqueue(node);
        }

        /// <summary>所有範囲、先読みと依存の変更を反映し終えてから、空き枠に応じて物理ロードを始める。</summary>
        private void Settle()
        {
            do
            {
                while (_dirty.Count > 0 || _closing.Count > 0 || _preloads?.Dirty == true)
                {
                    while (_closing.Count > 0) ContinueClose(_closing.Dequeue());
                    if (_preloads?.Dirty == true) Replan(_preloads);
                    if (_dirty.Count == 0) break;
                    var node = _dirty.Dequeue();
                    node.Dirty = false;
                    Advance(node);
                }
                if (_stalledLoads == _maxLoads) RejectStalledLoads();
            }
            while (_dirty.Count > 0 || _closing.Count > 0);

            while (_loads < _maxLoads && _ready.First != null)
            {
                var next = TakeNextLoad();
                _dispatchCount++;
                next.Id = NextId(next);
                _loads++;
                Begin(next, ScenePhase.Loading);
            }
        }

        /// <summary>前景の要求を優先し、一定数のロード開始を待った Hold は先頭から取り出す。</summary>
        private Node TakeNextLoad()
        {
            var first = _ready.First!;
            var slot = first;
            if (first.Value.Target == SceneMode.Hold && _dispatchCount - first.Value.EnqueuedAt < MaxHoldBypasses)
            {
                var run = first;
                while (run != null && run.Value.Target != SceneMode.Run) run = run.Next;
                slot = run ?? first;
            }

            _ready.Remove(slot);
            return slot.Value;
        }

        /// <summary>一つのノードの現在状態と目標を比較し、必要な操作や取得の許可に進める。</summary>
        private void Advance(Node node)
        {
            if (node.Phase == ScenePhase.Absent && node.Target == SceneMode.None && node.Work == null)
                _resident.Remove(node.Definition.Key);
            else _resident.Add(node.Definition.Key);
            if (node.Work != null || node.Phase == ScenePhase.Quarantined) return;
            var target = node.Target;
            if (node.Phase == ScenePhase.Absent && target == SceneMode.None && _blocked.Remove(node))
            {
                node.Missing = false;
                node.Isolated = false;
            }
            switch (node.Phase)
            {
                case ScenePhase.Absent:
                    bool ready = target != SceneMode.None && !_blocked.Contains(node)
                        && node.DependenciesReady(target);
                    if (ready && node.LoadSlot?.List == null)
                    {
                        node.EnqueuedAt = _dispatchCount;
                        _ready.AddLast(node.LoadSlot ??= new LinkedListNode<Node>(node));
                    }
                    else if (!ready && node.LoadSlot?.List != null)
                        _ready.Remove(node.LoadSlot);
                    return;
                case ScenePhase.Held when target == SceneMode.None:
                    Begin(node, ScenePhase.Unloading);
                    return;
                case ScenePhase.Held when target == SceneMode.Run && !_blocked.Contains(node)
                    && node.DependenciesReady(target):
                    Begin(node, ScenePhase.Starting);
                    return;
                case ScenePhase.Active when target != SceneMode.Run:
                    Begin(node, ScenePhase.Stopping);
                    return;
            }
            if (node.Pending == null || node.Pending.Count == 0) return;
            foreach (var request in node.Pending)
                if (node.Ready(request.Mode)) _grants.Add(request);
            foreach (var request in _grants) Grant(node, request);
            _grants.Clear();
        }

        /// <summary>キーを維持して次回の物理ロードの世代番号を作る。</summary>
        private SceneInstanceId NextId(Node node) => new(RuntimeId, node.Id.Key, node.Id.Generation + 1);

        /// <summary>指定したシーンの保持元、待ち要求、処理状況を一括取得する。</summary>
        /// <param name="key">診断するカタログ上のキー。</param>
        /// <returns>この呼び出し時点の状態。取得や監視を追加しない。</returns>
        public SceneSnapshot Explain(SceneKey key)
        {
            lock (_gate)
            {
                var node = _nodes[key];
                if (node.Work != null) return Describe(node);
                if (_explanations.TryGetValue(key, out var snapshot)) return snapshot;
                snapshot = Describe(node);
                _explanations.Add(key, snapshot);
                return snapshot;
            }
        }

        /// <summary>所有者も操作もないシーンの診断値が変わったかを、一覧を作る前に判定する。</summary>
        private bool CanReuseAbsentSnapshot(Node node, SceneSnapshot previous, ScenePreload? preload) =>
            previous.InstanceId == node.Id && node.Work == null && previous.OperationId == null &&
            node.Phase == ScenePhase.Absent && previous.Phase == ScenePhase.Absent &&
            node.Target == SceneMode.None && previous.Target == SceneMode.None &&
            previous.ObserverCount == node.ObserverCount && previous.Preload == preload &&
            previous.IsIsolated == node.Isolated && previous.IsRecovering == _blocked.Contains(node) &&
            previous.LastFailure == node.LastFailure && previous.ActivationId == node.ActivationId;

        /// <summary>所有者と待機要求を複製する。未ロードで変化のない区画は前回の診断を共有する。</summary>
        private SceneSnapshot Describe(Node node, SceneSnapshot? previous = null)
        {
            var key = node.Id.Key;
            var preload = _preloads?.Describe(key);
            if (previous != null && CanReuseAbsentSnapshot(node, previous, preload)) return previous;

            List<SceneDemand>? owners = null;
            List<SceneDemand>? pending = null;
            ScenePreload? Automatic(SceneScope owner) => owner == _preloads?.Owner ? _preloads.Describe(key) : null;
            if (node.Pending != null)
                foreach (var request in node.Pending)
                    (pending ??= new()).Add(new SceneDemand(request.Mode, request.Reason, request.Scope, request.Id,
                        preload: Automatic(request.Scope)));
            if (node.Leases != null)
                foreach (var lease in node.Leases)
                    (owners ??= new()).Add(new SceneDemand(lease.Mode, lease.Reason, lease.Owner, lease.RequestId, lease.LeaseId,
                        preload: Automatic(lease.Owner)));
            if (node.Parents != null)
                foreach (var parent in node.Parents)
                {
                    bool loaded = parent.Phase != ScenePhase.Absent;
                    var edge = new SceneDemand(parent.Forwarded, "requires", parent: loaded ? parent.Id : NextId(parent));
                    if (loaded || node.Ready(parent.Forwarded)) (owners ??= new()).Add(edge);
                    else (pending ??= new()).Add(edge);
                }
            return new SceneSnapshot(node.Id, node.ActivationId, node.Work?.Id, node.Phase, node.Target,
                owners, pending)
            {
                Preload = preload,
                OperationElapsed = node.Work?.Elapsed,
                ObserverCount = node.ObserverCount,
                IsIsolated = node.Isolated,
                IsRecovering = _blocked.Contains(node),
                RetryPhase = node.Phase == ScenePhase.Quarantined ? node.RetryPhase : null,
                CanRetryCleanup = node.CanRetryCleanup,
                LastFailure = node.LastFailure
            };
        }
    }
}
