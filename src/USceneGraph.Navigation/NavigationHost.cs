using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph.Navigation
{
    /// <summary>一つのランタイムでタブとモーダルの履歴を管理する。遷移中に届いた通常の遷移要求には Busy を返す。</summary>
    public sealed partial class NavigationHost : INavigation, IAsyncDisposable
    {
        /// <summary>表示を破棄してもタブの履歴に残す、画面の復元に必要な情報。</summary>
        private sealed class Entry
        {
            /// <summary>同じ画面への複数回の訪問を区別する番号。</summary>
            internal readonly long Id;

            /// <summary>戻る操作で再生成する画面の定義。</summary>
            internal readonly ScreenDefinition Screen;

            /// <summary>初回表示と復元に共通の画面引数。</summary>
            internal readonly object? Args;

            /// <summary>離脱時の状態の写し。次回表示時に新しい作業用の辞書へ複製する。</summary>
            internal Dictionary<string, object?> State = new();

            /// <summary>この画面の親セッションに渡す引数。</summary>
            internal readonly SessionValues? Values;

            /// <summary>一回の訪問に ID を割り当て、表示前に引数を保持する。</summary>
            internal Entry(long id, ScreenDefinition screen, object? args, SessionValues? values = null)
            {
                Id = id;
                Screen = screen;
                Args = args;
                Values = values;
            }
        }

        /// <summary>単調増加する時計の開始値から、遷移と各処理の経過時間を求める。</summary>
        private static TimeSpan ElapsedSince(long start) => TimeSpan.FromTicks(
            (long)((Stopwatch.GetTimestamp() - start) * ((double)TimeSpan.TicksPerSecond / Stopwatch.Frequency)));

        /// <summary>一件の遷移要求と、受付から終了までに変化する進捗や失敗理由。</summary>
        private sealed class Change
        {
            /// <summary>今回実行する履歴操作。</summary>
            internal readonly NavigationAction Action;

            /// <summary>この要求の作成時刻。</summary>
            private readonly long _started = Stopwatch.GetTimestamp();

            /// <summary>要求の作成時から診断イベントまでの経過時間。</summary>
            internal TimeSpan Elapsed => ElapsedSince(_started);

            /// <summary>遷移結果を要求元と待機中の呼び出し元へ返す完了元。</summary>
            internal readonly TaskCompletionSource<NavigationResult> Done = new(TaskCreationOptions.RunContinuationsAsynchronously);

            /// <summary>呼び出し元の取り消しとホスト側の中断をまとめるキャンセル元。</summary>
            internal readonly CancellationTokenSource Abort;

            /// <summary>遷移の後処理まで通知を遅らせるモーダルの回答。</summary>
            internal List<(IReply Ticket, ModalEnd End, object? Value)>? Replies;

            /// <summary>呼び出し元が指定した表示先または戻り先。</summary>
            internal readonly ScreenDefinition? Target;

            /// <summary>切り替え先として要求されたタブの識別子。</summary>
            internal readonly string? Tab;

            /// <summary>画面の引数、戻り値、設定値など操作ごとの入力。</summary>
            internal readonly object? Value;

            /// <summary>モーダルの表示を許可する外部スコープ。</summary>
            internal readonly SceneScope? Owner;

            /// <summary>モーダルの表示と回答を対応付けるチケット。</summary>
            internal readonly IReply? Reply;

            /// <summary>確認後に別の遷移が割り込んでいないか照合する位置情報。</summary>
            internal readonly NavigationStamp? Confirmation;

            /// <summary>遷移の際に新しく作るセッションの引数。</summary>
            internal readonly SessionValues? Sessions;

            /// <summary>戻り値を送信した画面。古い画面からの要求を識別する。</summary>
            internal readonly ScreenContext? Source;

            /// <summary>戻り先として数える履歴項目の数。戻る操作以外ではゼロ。</summary>
            internal readonly int BackSteps;

            /// <summary>この一回に適用する演出や実行順の指定。</summary>
            internal readonly TransitionRequest? Transition;

            /// <summary>ホストが受け付けた順に割り当てる遷移番号。</summary>
            internal long Id;

            /// <summary>履歴と入力先を確定済みで、取り消しを受け付けない状態か。</summary>
            internal bool Committed;

            /// <summary>診断ビューに表示する現在の処理段階。</summary>
            internal NavigationStage Stage = NavigationStage.Checking;

            /// <summary>現在完了を待っている画面や処理の名前。</summary>
            internal string Waiting;

            /// <summary>完了イベントで識別する実際の遷移先。</summary>
            internal string Destination;

            /// <summary>処理中に所有者やシーンが失われて遷移を続けられない理由。</summary>
            internal ModalEnd? Invalid;

            /// <summary>遷移結果に添える例外。</summary>
            internal Exception? Error;

            /// <summary>操作固有の入力とキャンセル元を保持し、解決前の待機先を設定する。</summary>
            internal Change(NavigationAction action, CancellationToken token, ScreenDefinition? target = null,
                object? value = null, string? tab = null, SceneScope? owner = null, IReply? reply = null,
                NavigationStamp? confirmation = null, SessionValues? sessions = null, ScreenContext? source = null,
                int steps = 1, TransitionRequest? transition = null)
            {
                Action = action;
                Abort = token.CanBeCanceled ? CancellationTokenSource.CreateLinkedTokenSource(token) : new CancellationTokenSource();
                Target = target;
                Value = value;
                Tab = tab;
                Owner = owner;
                Reply = reply;
                Confirmation = confirmation;
                Sessions = sessions;
                Source = source;
                BackSteps = action == NavigationAction.Back ? steps : 0;
                Transition = transition;
                Destination = target?.Id ?? "";
                Waiting = target?.Id ?? action.ToString();
            }
        }

        /// <summary>遷移の受付、履歴の確定、診断用の読み取りを同期するロック。</summary>
        private readonly object _gate = new();

        /// <summary>非同期コールバックから同じ遷移の完了を待つ再入を検出する番号。</summary>
        private readonly AsyncLocal<long> _running = new();

        /// <summary>シーンと実行コンテキストを提供する共有ランタイム。</summary>
        private readonly SceneRuntime _runtime;

        /// <summary>ホストが所有する画面、セッション、先読みの親スコープ。</summary>
        private readonly SceneScope _scope;

        /// <summary>親スコープの終了に合わせて停止を開始する登録。</summary>
        private readonly CancellationTokenRegistration _shutdown;

        /// <summary>ホストが新しい遷移を受け付けず、停止処理を終えたことを通知する。</summary>
        private readonly TaskCompletionSource<bool> _retired = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>タブごとの画面履歴。末尾がそのタブで最後に表示した画面。</summary>
        private readonly Dictionary<string, List<Entry>> _tabs = new(StringComparer.Ordinal);

        /// <summary>通常画面に重ねたモーダルを表示した順に保持するスタック。</summary>
        private readonly List<Slot> _modals = new();

        /// <summary>直近の遷移と診断イベントを古い順に保持するキュー。</summary>
        private readonly Queue<NavigationEvent> _history = new();

        /// <summary>画面の準備前に遷移を許可するか判定するアプリ側の関数。</summary>
        private readonly Func<NavigationIntent, NavigationStatus>? _guard;

        /// <summary>通常表示を復元できない場合に代替表示を切り替える処理。</summary>
        private readonly Action<bool>? _emergencyDisplay;

        /// <summary>演出や解放処理の完了を待てる時間。</summary>
        private readonly TimeSpan _timeout;

        /// <summary>シーンと画面データを合わせた常駐量の上限。単位は MiB。</summary>
        private readonly long _budget;

        /// <summary>診断履歴に残せる件数。ゼロでは記録しない。</summary>
        private readonly int _capacity;

        /// <summary>画面間の移動可否と戻り先を決める規則。</summary>
        private readonly IRouter _router;

        /// <summary>戻る入力の発生をフレームごとに調べる入力元。</summary>
        private readonly IBackKeyProvider? _backKey;

        /// <summary>入力元の連続した例外を一度だけ報告するための状態。</summary>
        private bool _backKeyFailed;

        /// <summary>各要求に共通の演出モード。</summary>
        private readonly TransitionMode _mode;

        /// <summary>ホストまたは今回の要求が演出を省く指定か判定する。</summary>
        private bool Immediate(Change op) => _mode == TransitionMode.Immediate || op.Transition?.IsImmediate == true;

        /// <summary>個別の指定がないときに使う旧画面と新画面の処理順。</summary>
        private readonly TransitionOrder _order;

        /// <summary>遷移元と遷移先から手順を選択する関数。</summary>
        private readonly Func<NavigationIntent, ITransition?>? _resolveTransition;

        /// <summary>今回の遷移に使う画面全体の演出を生成する関数。</summary>
        private readonly Func<NavigationIntent, ITransitionEffect?>? _createEffect;

        /// <summary>現在フレーム更新を受け取る画面全体の演出。</summary>
        private ITransitionEffect? _overlay;

        /// <summary>演出の更新で同じ障害を毎フレーム記録するのを防ぐ状態。</summary>
        private bool _overlayFailed;

        /// <summary>読み込みの開始を通知し、表示終了用のハンドルを返す関数。</summary>
        private readonly Func<NavigationLoad, IDisposable>? _beginLoading;

        /// <summary>表示中の通常画面が所属するタブ。</summary>
        private string _tab = "Main";

        /// <summary>訪問ごとに発行する履歴 ID の最終値。</summary>
        private long _nextEntry;

        /// <summary>受付済みの遷移番号の最終値。</summary>
        private long _nextChange;

        /// <summary>以前の確認結果を無効にするための画面履歴の版。</summary>
        private long _revision;

        /// <summary>復元に失敗し、リセットによる再構築を待っているか。</summary>
        private bool _emergency;

        /// <summary>新規要求を止め、進行中の処理を終了させているか。</summary>
        private bool _stopping;

        /// <summary>ホストの停止処理が完了したか。</summary>
        private bool _closed;

        /// <summary>選択中のタブに表示している通常画面。</summary>
        private Slot? _current;

        /// <summary>遷移の確定まで旧画面と並行して保持する準備中の画面。</summary>
        private Slot? _candidate;

        /// <summary>遷移中も含めて入力を受け取れる唯一の画面。</summary>
        private Slot? _input;

        /// <summary>受付済みで結果をまだ確定していない遷移。</summary>
        private Change? _active;

        /// <summary>最前面のモーダル、またはその下にある通常画面を取得する。</summary>
        private Slot? Top => _modals.Count == 0 ? _current : _modals[_modals.Count - 1];

        /// <summary>このホストが参照する画面と経路の定義。</summary>
        public NavigationMap Map { get; }

        /// <summary>ホストのスコープが閉じるとキャンセルされるトークン。</summary>
        public CancellationToken Lifetime => _scope.Lifetime;

        /// <summary>ランタイムに登録済みのナビゲーションホストを検索する。</summary>
        /// <param name="runtime">検索対象のランタイム。</param>
        /// <returns>登録されたホスト。存在しなければ null。</returns>
        public static NavigationHost? Find(SceneRuntime runtime) => runtime.Feature<NavigationHost>();

        /// <summary>ランタイムに履歴の管理者を登録し、画面が参照するシーンを検証する。</summary>
        /// <param name="runtime">各画面のシーンを共有するランタイム。</param>
        /// <param name="map">画面と経路の定義。</param>
        /// <param name="options">生成時の設定。省略すると既定の動作を使う。</param>
        /// <exception cref="ArgumentException">マップに未知のシーンが含まれている場合。</exception>
        public NavigationHost(SceneRuntime runtime, NavigationMap map, NavigationOptions? options = null)
        {
            _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
            Map = map ?? throw new ArgumentNullException(nameof(map));
            options ??= new NavigationOptions();
            if (options.EffectTimeout <= TimeSpan.Zero || options.EffectTimeout.TotalMilliseconds > int.MaxValue ||
                options.UnpreloadAdjacentDepth < 0 || options.HistoryCapacity < 0 || options.MaxResidentMiB < 0 || options.Preloads == null ||
                !Enum.IsDefined(typeof(TransitionMode), options.Mode) || !Enum.IsDefined(typeof(TransitionOrder), options.Order))
                throw new ArgumentOutOfRangeException(nameof(options));
            foreach (var screen in map.Screens)
                foreach (var key in screen.Required)
                    if (!runtime.Catalog.Contains(key)) throw new ArgumentException($"Unknown scene {key} in {screen.Id}.");
            _mode = options.Mode;
            _router = options.Router ?? map;
            _backKey = options.BackKeyProvider;
            _order = options.Order;
            _resolveTransition = options.ResolveTransition;
            _createEffect = options.CreateEffect;
            _beginLoading = options.BeginLoading;
            _timeout = options.EffectTimeout;
            _guard = options.Guard;
            _budget = options.MaxResidentMiB;
            _capacity = options.HistoryCapacity;
            _emergencyDisplay = options.EmergencyDisplay;
            _limits = options.Preloads;
            _strategy = options.PreloadStrategy;
            _adjacentDepth = options.UnpreloadAdjacentDepth;
            _scope = runtime.Root.CreateChild("Navigation");
            try { runtime.Attach(this); }
            catch
            {
                _ = _scope.DisposeAsync();
                throw;
            }
            _shutdown = _scope.Lifetime.Register(Stop);
        }

        /// <inheritdoc/>
        public Task<NavigationResult> ResetAsync<T>(Screen<T> root, T arguments, string tab = "Main",
            CancellationToken token = default, NavigationStamp? confirmation = null, SessionValues? sessions = null,
            TransitionRequest? transition = null) =>
            Start(new Change(NavigationAction.Reset, token, root, arguments, tab,
                confirmation: confirmation, sessions: sessions, transition: transition));

        /// <inheritdoc/>
        public Task<NavigationResult> PushAsync<T>(Screen<T> screen, T arguments, CancellationToken token = default,
            NavigationStamp? confirmation = null, SessionValues? sessions = null,
            TransitionRequest? transition = null) =>
            Start(new Change(NavigationAction.Push, token, screen, arguments,
                confirmation: confirmation, sessions: sessions, transition: transition));

        /// <inheritdoc/>
        public Task<NavigationResult> ReplaceAsync<T>(Screen<T> screen, T arguments, CancellationToken token = default,
            NavigationStamp? confirmation = null, SessionValues? sessions = null,
            TransitionRequest? transition = null) =>
            Start(new Change(NavigationAction.Replace, token, screen, arguments,
                confirmation: confirmation, sessions: sessions, transition: transition));

        /// <inheritdoc/>
        public Task<NavigationResult> SelectTabAsync<T>(string tab, Screen<T> root, T arguments,
            CancellationToken token = default, NavigationStamp? confirmation = null, SessionValues? sessions = null,
            TransitionRequest? transition = null) =>
            Start(new Change(NavigationAction.SelectTab, token, root, arguments, tab,
                confirmation: confirmation, sessions: sessions, transition: transition));

        /// <inheritdoc/>
        public Task<NavigationResult> BackAsync(CancellationToken token = default, object? returnValue = null,
            NavigationStamp? confirmation = null, TransitionRequest? transition = null) =>
            BackAsync(1, token, returnValue, confirmation, transition);

        /// <inheritdoc/>
        public Task<NavigationResult> BackAsync(int steps, CancellationToken token = default, object? returnValue = null,
            NavigationStamp? confirmation = null, TransitionRequest? transition = null)
        {
            if (steps <= 0) throw new ArgumentOutOfRangeException(nameof(steps));
            return Start(new Change(NavigationAction.Back, token, value: returnValue, confirmation: confirmation,
                steps: steps, transition: transition));
        }

        /// <inheritdoc/>
        public async Task<Presentation<TResult>> PresentAsync<T, TResult>(SceneScope owner, Dialog<T, TResult> dialog,
            T arguments, CancellationToken token = default, SessionValues? sessions = null,
            TransitionRequest? transition = null)
        {
            var ticket = new ModalTicket<TResult>(this);
            var result = await Start(new Change(NavigationAction.Present, token, dialog, arguments,
                owner: owner, reply: ticket, sessions: sessions, transition: transition));
            return new Presentation<TResult>(result, ticket);
        }

        /// <summary>送信元の画面を添えて指定の戻り先へ結果を渡す。</summary>
        internal Task<NavigationResult> ReturnAsync(ScreenDefinition target, ScreenContext source, object? value,
            CancellationToken token, TransitionRequest? transition) =>
            Start(new Change(NavigationAction.Back, token, target, value, source: source, transition: transition));

        /// <summary>チケットと回答を一件のモーダル終了要求として受け付ける。</summary>
        internal Task<NavigationResult> ResolveAsync<TResult>(ModalTicket<TResult> ticket, TResult answer,
            CancellationToken token, TransitionRequest? transition) =>
            Start(new Change(NavigationAction.Resolve, token, value: answer, reply: ticket, transition: transition));

        /// <summary>呼び出し時に進行していた遷移の完了を待つ。</summary>
        /// <returns>その時点の遷移を待つタスク。遷移中でなければ完了済みのタスク。</returns>
        /// <exception cref="InvalidOperationException">実行中のコールバックから自分自身の完了を待とうとした場合。</exception>
        public Task WhenIdleAsync()
        {
            CheckWait();
            lock (_gate) return _active?.Done.Task ?? Task.CompletedTask;
        }

        /// <summary>遷移、準備、破棄のコールバックが自身の完了を待つ前に例外を送出する。</summary>
        private void CheckWait()
        {
            _runtime.EnsureOutsideHook();
            lock (_gate)
                if (_active != null && (_running.Value == _active.Id || Preparing) ||
                    _disposing.Value != null && _draining.Contains(_disposing.Value))
                    throw new InvalidOperationException("A navigation callback cannot wait for its own transition.");
        }

        /// <summary>現在の通常画面と履歴の版を、後で照合できる形にする。</summary>
        private NavigationStamp Stamp => new(_runtime.RuntimeId, _scope.ScopeId, _current?.Entry.Id ?? 0, _revision);

        /// <summary>受付可否をロック内で決め、競合時には待たずに理由を返す。</summary>
        private Task<NavigationResult> Start(Change op)
        {
            try { _runtime.EnsureOutsideHook(); }
            catch
            {
                op.Abort.Dispose();
                throw;
            }
            lock (_gate)
            {
                if (_stopping || !_scope.IsOpen || _active != null || Preparing)
                {
                    var reason = _stopping || !_scope.IsOpen ? NavigationStatus.Disposed : NavigationStatus.Busy;
                    op.Abort.Dispose();
                    Log(op, reason, kind: NavigationEventKind.Rejected);
                    return Task.FromResult(new NavigationResult(reason, _active?.Id ?? 0, Stamp, null));
                }
                Enter(op);
            }
            Dispatch(op, false);
            return op.Done.Task;
        }

        /// <summary>遷移番号を割り当て、進行中の要求として開始を記録する。</summary>
        private void Enter(Change op)
        {
            _idleSnapshot = null;
            _active = op;
            op.Id = ++_nextChange;
            Log(op, kind: NavigationEventKind.Begin);
        }

        /// <summary>ランタイムの実行先で処理を開始する。解放通知からの呼び出しは必要に応じて遅延する。</summary>
        private void Dispatch(Change op, bool defer)
        {
            var context = _runtime.Context;
            if (context != null && (defer || context != SynchronizationContext.Current))
                context.Post(state => { _ = DriveAsync(op); }, null);
            else if (defer) ThreadPool.UnsafeQueueUserWorkItem(state => { _ = DriveAsync(op); }, null);
            else _ = DriveAsync(op);
        }

        /// <summary>処理中なら待機先を、終了時なら遷移先を診断履歴に記録する。</summary>
        private void Log(Change op, NavigationStatus? status = null, Exception? error = null,
            NavigationEventKind kind = NavigationEventKind.Diagnostic, string? target = null)
        {
            if (_capacity == 0) return;
            lock (_gate) Record(new NavigationEvent(kind, op.Id, op.Action, op.Stage,
                target ?? (status.HasValue ? op.Destination : op.Waiting), status, op.Elapsed,
                error?.GetType().Name));
        }

        /// <summary>上限を超えないよう最も古い一件を取り除いてからイベントを追加する。</summary>
        private void Record(NavigationEvent item)
        {
            if (_capacity == 0) return;
            _idleSnapshot = null;
            if (_history.Count == _capacity) _history.Dequeue();
            _history.Enqueue(item);
        }

        /// <summary>フレーム更新で発生した例外をその時点の遷移に結び付けて報告する。</summary>
        private void UpdateFailed(string target, Exception error)
        {
            NavigationEvent failure;
            lock (_gate)
            {
                failure = new NavigationEvent(NavigationEventKind.Diagnostic, _active?.Id ?? 0,
                    NavigationAction.Update, _active?.Stage ?? NavigationStage.Idle, target, NavigationStatus.Failed,
                    _active?.Elapsed ?? TimeSpan.Zero, error.GetType().Name);
                Record(failure);
            }
            Publish(Transition, failure);
        }

        /// <summary>診断用の処理段階と待機先をまとめて更新する。</summary>
        private void Stage(Change op, NavigationStage stage, string waiting)
        {
            lock (_gate)
            {
                op.Stage = stage;
                op.Waiting = waiting;
                Log(op, kind: NavigationEventKind.Stage);
            }
        }

        /// <summary>キャンセル通知中の例外が残りの終了処理を妨げないようにする。</summary>
        private static void Cancel(CancellationTokenSource? source)
        {
            try { source?.Cancel(); }
            catch (ObjectDisposedException) { }
            catch (AggregateException) { }
        }

        /// <summary>新規の受付を閉じ、未確定の遷移を中断して終了処理へ進む。</summary>
        private void Stop()
        {
            Change? cleanup = null;
            CancellationTokenSource? abort = null;
            lock (_gate)
            {
                if (_stopping) return;
                _stopping = true;
                if (_active == null) Enter(cleanup = new Change(NavigationAction.Shutdown, default));
                else if (!_active.Committed) abort = _active.Abort;
            }
            Cancel(abort);
            if (cleanup != null) Dispatch(cleanup, true);
        }

        /// <summary>新規要求を停止し、未確定の遷移を取り消して画面と先読みの所有権を返す。</summary>
        /// <returns>ホストの終了を待つタスク。期限超過の処理が残る場合は WhenReclaimedAsync で回収まで待てる。</returns>
        public ValueTask DisposeAsync()
        {
            CheckWait();
            Stop();
            return new ValueTask(_retired.Task);
        }

        /// <summary>遷移やリソース準備が完了した時点の診断。遷移、履歴、準備データの変更で破棄する。</summary>
        private NavigationSnapshot? _idleSnapshot;

        /// <inheritdoc/>
        public NavigationSnapshot Inspect()
        {
            var resident = ResidentSize();
            lock (_gate)
            {
                if (_idleSnapshot != null && _idleSnapshot.ResidentMiB == resident &&
                    _idleSnapshot.Preloads.Count == _preloads.Count)
                    return _idleSnapshot;

                _idleSnapshot = null;
                var snapshot = DescribeNavigation(resident);
                if (_active == null && snapshot.Quarantined == 0 &&
                    !snapshot.Resources.Any(static item => item.State == ScreenResourceState.Loading))
                    _idleSnapshot = snapshot;
                return snapshot;
            }
        }

        /// <summary>画面やリソースを保持せず、利用者が保存しておける読み取り専用の診断を作る。</summary>
        private NavigationSnapshot DescribeNavigation(long resident)
        {
            ScreenInfo Describe(Entry entry, string tab, Slot? live) =>
                new(entry.Screen.Id, tab, entry.Id, entry.Screen.IsModal, live?.Scope.ScopeId,
                    live?.Owner?.ScopeId, live?.Owner?.Path, live != null && live == _input && live.Invalid == null,
                    Array.AsReadOnly(entry.Screen.Required.ToArray()));
            var screens = _tabs.SelectMany(pair => pair.Value.Select(e =>
                Describe(e, pair.Key, _current?.Entry == e ? _current : null)))
                .Concat(_modals.Select(m => Describe(m.Entry, _tab, m))).ToArray();
            return new NavigationSnapshot(_runtime.RuntimeId, _tab, _active?.Id ?? _nextChange,
                _active?.Stage ?? NavigationStage.Idle, _active?.Waiting ?? "",
                _active?.Elapsed ?? TimeSpan.Zero, _emergency, _quarantined.Count + _draining.Count, screens,
                _history.ToArray(), _preloads.Keys.ToArray(), ResourceSnapshot(), resident, _budget,
                _resourceHits, _resourceStarts, PreloadReasons(), _strategy?.GetType().Name ?? "Graph",
                ReferenceEquals(_router, Map) ? Map.Mode.ToString() : _router.GetType().Name);
        }
    }
}
