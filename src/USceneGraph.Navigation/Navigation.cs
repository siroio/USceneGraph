using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph.Navigation
{
    /// <summary>ロードの用途。表示待ちの操作とバックグラウンドでの先読みを区別する。</summary>
    public enum NavigationLoad
    {
        /// <summary>遷移先を表示するために待機するロード。</summary>
        Foreground,

        /// <summary>遷移先が確定する前に行う先読み。</summary>
        Speculative
    }

    /// <summary>画面を閉じてから開くまでの演出方法。</summary>
    public enum TransitionMode
    {
        /// <summary>旧画面を閉じてから新画面を開く。</summary>
        Sequential,

        /// <summary>旧画面を閉じる演出と新画面を開く演出を並行して実行する。</summary>
        Parallel,

        /// <summary>開閉のアニメーションを省略し、表示と入力先を切り替える。</summary>
        Immediate
    }

    /// <summary>履歴、モーダル、資源に対してホストが実行する操作。</summary>
    public enum NavigationAction
    {
        /// <summary>遷移先を履歴に積む。</summary>
        Push,

        /// <summary>現在の履歴項目を置き換える。</summary>
        Replace,

        /// <summary>タブとモーダルを閉じて新しいルートから開始する。</summary>
        Reset,

        /// <summary>モーダルを閉じるか、指定した段数だけ履歴を戻る。</summary>
        Back,

        /// <summary>タブの履歴を復元する。初回はルートを開く。</summary>
        SelectTab,

        /// <summary>所有者のスコープに紐付けてモーダルを重ねる。</summary>
        Present,

        /// <summary>モーダルの回答を確定して閉じる。</summary>
        Resolve,

        /// <summary>依存先や所有者を失った画面から復旧する。</summary>
        Recover,

        /// <summary>遷移を終了し、ホストが保持する資源を返す。</summary>
        Shutdown,

        /// <summary>現在の画面を基準に先読みを計算し直す。</summary>
        Replan,

        /// <summary>フレーム更新や戻る入力で発生したエラーを診断履歴に記録する。</summary>
        Update
    }

    /// <summary>遷移の成否と、処理を受け付けなかった理由。</summary>
    public enum NavigationStatus
    {
        /// <summary>操作を完了した。</summary>
        Success,

        /// <summary>他の操作が進行中のため、要求を待ち行列に入れずに返した。</summary>
        Busy,

        /// <summary>モーダルや同時表示の制約で実行できない。</summary>
        Blocked,

        /// <summary>戻り先がなく、ホストでは処理できない。</summary>
        Unhandled,

        /// <summary>確認時または要求元の画面がすでに切り替わっている。</summary>
        Stale,

        /// <summary>遷移先、経路、引数または所有者が定義と一致しない。</summary>
        InvalidRoute,

        /// <summary>ガードが利用者の確認を要求した。再試行時には結果のスタンプを渡す。</summary>
        NeedsConfirmation,

        /// <summary>常駐容量の上限内に遷移先を収められない。</summary>
        BudgetExceeded,

        /// <summary>確定前に操作が取り消された。</summary>
        Cancelled,

        /// <summary>モーダルの所有者が終了した。</summary>
        OwnerEnded,

        /// <summary>表示に必要なシーンやスコープを失った。</summary>
        DependencyLost,

        /// <summary>遷移中に例外が発生した。</summary>
        Failed,

        /// <summary>制限時間内に処理が終わらなかった。</summary>
        Timeout,

        /// <summary>通常の画面に復旧できず、リセットが必要になった。</summary>
        Emergency,

        /// <summary>ホストが終了処理中または破棄済みである。</summary>
        Disposed
    }

    /// <summary>モーダルが閉じた理由。回答値は Answered のときだけ有効。</summary>
    public enum ModalEnd
    {
        /// <summary>回答を受け取って閉じた。</summary>
        Answered,

        /// <summary>戻る操作やリセットなどで回答せずに閉じた。</summary>
        Dismissed,

        /// <summary>呼び出し元のスコープが閉じた。</summary>
        OwnerEnded,

        /// <summary>モーダルが依存していたシーンなどを失った。</summary>
        DependencyLost
    }

    /// <summary>確認ダイアログの表示中に元の画面が変わっていないか検証するための識別情報。</summary>
    public readonly struct NavigationStamp
    {
        /// <summary>この履歴を管理しているランタイムの識別子。</summary>
        public Guid RuntimeId { get; }

        /// <summary>現在の通常画面の履歴 ID。未表示時は 0。</summary>
        public long EntryId { get; }

        /// <summary>通常画面の切り替えを識別する履歴の世代。</summary>
        public long Revision { get; }

        /// <summary>同じランタイムでホストを作り直した場合も区別できるスコープ ID。</summary>
        public long HostScopeId { get; }

        /// <summary>ランタイム、ホスト、履歴項目、改訂番号を組み合わせて確認時点を識別する。</summary>
        internal NavigationStamp(Guid runtime, long scope, long entry, long revision)
        {
            RuntimeId = runtime;
            HostScopeId = scope;
            EntryId = entry;
            Revision = revision;
        }
    }

    /// <summary>一件の操作の結果。再試行の判定には Status と Stamp を使う。</summary>
    public readonly struct NavigationResult
    {
        /// <summary>成否、または要求が実行されなかった理由。</summary>
        public NavigationStatus Status { get; }

        /// <summary>操作が Success として確定したか。</summary>
        public bool Succeeded => Status == NavigationStatus.Success;

        /// <summary>診断履歴で同じ操作の記録を探すための ID。</summary>
        public long TransitionId { get; }

        /// <summary>結果が確定した時点の通常画面を識別する値。</summary>
        public NavigationStamp Stamp { get; }

        /// <summary>記録された例外。確定後の後処理でも例外が記録される場合がある。</summary>
        public Exception? Error { get; }

        /// <summary>遷移の成否と完了時の画面位置を記録し、失敗時は原因を残す。</summary>
        internal NavigationResult(NavigationStatus status, long transitionId, NavigationStamp stamp, Exception? error)
        {
            Status = status;
            TransitionId = transitionId;
            Stamp = stamp;
            Error = error;
        }

        /// <summary>結果と、存在する場合は例外メッセージを返す。</summary>
        /// <returns>結果を診断ログで確認するための文字列。</returns>
        public override string ToString() => Error == null ? Status.ToString() : $"{Status} ({Error.Message})";
    }

    /// <summary>モーダルが閉じた理由と回答を組にして返す。</summary>
    /// <typeparam name="TResult">回答の型。</typeparam>
    public readonly struct ModalResult<TResult>
    {
        /// <summary>モーダルが閉じた理由。</summary>
        public ModalEnd End { get; }

        /// <summary>回答された値。回答以外で閉じた場合は型の既定値。</summary>
        public TResult Value { get; }

        /// <summary>ダイアログを閉じた理由と回答を組にする。</summary>
        internal ModalResult(ModalEnd end, TResult value)
        {
            End = end;
            Value = value;
        }
    }

    /// <summary>ホストがモーダルの型を意識せずに回答を確定するための内部契約。</summary>
    internal interface IReply
    {
        /// <summary>回答先のモーダルを特定する履歴 ID。</summary>
        long EntryId { get; set; }

        /// <summary>閉じた理由と任意の回答を待機元に通知する。</summary>
        void Complete(ModalEnd end, object? value);
    }

    /// <summary>開いたモーダルに回答し、閉じるまで待機するためのハンドル。</summary>
    /// <typeparam name="TResult">モーダルが返す値の型。</typeparam>
    public sealed class ModalTicket<TResult> : IReply
    {
        /// <summary>回答または終了理由が確定するまで呼び出し元が待つタスクの完了元。</summary>
        private readonly TaskCompletionSource<ModalResult<TResult>> _task =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>回答を受け付け、対象のモーダルが最前面かを確認するホスト。</summary>
        private readonly NavigationHost _host;

        /// <summary>表示要求を受けたホストに回答先を結び付ける。</summary>
        internal ModalTicket(NavigationHost host) => _host = host;

        /// <summary>このチケットに対応するモーダルの履歴 ID。</summary>
        public long EntryId { get; internal set; }

        /// <summary>ホストが表示中のモーダルと回答先を照合するための履歴 ID。</summary>
        long IReply.EntryId
        {
            get => EntryId;
            set => EntryId = value;
        }

        /// <summary>モーダルが終了したときに完了するタスク。終了理由を確認してから回答を読む。</summary>
        public Task<ModalResult<TResult>> Result => _task.Task;

        /// <summary>このモーダルが最前面にあるときに、回答を渡して閉じる。</summary>
        /// <param name="answer">待機元に渡す回答。</param>
        /// <param name="token">閉じる操作のキャンセル要求。</param>
        /// <param name="transition">今回だけ使う演出の指定。</param>
        /// <returns>閉じる操作の結果。回答の受信には Result を使う。</returns>
        public Task<NavigationResult> ResolveAsync(TResult answer, CancellationToken token = default,
            TransitionRequest? transition = null) => _host.ResolveAsync(this, answer, token, transition);

        /// <summary>終了理由と型付きの回答を待機元に通知する。</summary>
        void IReply.Complete(ModalEnd end, object? value) =>
            _task.TrySetResult(new ModalResult<TResult>(end, end == ModalEnd.Answered ? (TResult)value! : default!));
    }

    /// <summary>モーダルの表示結果と、表示に成功した場合の回答チケット。</summary>
    /// <typeparam name="TResult">回答の型。</typeparam>
    public readonly struct Presentation<TResult>
    {
        /// <summary>表示要求の結果。回答があるまで待つ必要はない。</summary>
        public NavigationResult Change { get; }

        /// <summary>表示に成功したときだけ取得できる回答チケット。</summary>
        public ModalTicket<TResult>? Ticket { get; }

        /// <summary>表示要求の処理結果と、その後の回答を待つチケットをまとめる。</summary>
        internal Presentation(NavigationResult change, ModalTicket<TResult> ticket)
        {
            Change = change;
            Ticket = change.Succeeded ? ticket : null;
        }
    }

    /// <summary>遷移前にガードや演出の選択処理へ渡す情報。</summary>
    public sealed class NavigationIntent
    {
        /// <summary>ガードと演出の選択に必要な遷移元、遷移先、引数、経路をまとめる。</summary>
        internal NavigationIntent(NavigationAction action, ScreenDefinition? from, ScreenDefinition to,
            object? arguments, bool confirmed, Session? enteringSession = null, Route? route = null, int backSteps = 0)
        {
            Action = action;
            From = from;
            To = to;
            Arguments = arguments;
            Confirmed = confirmed;
            EnteringSession = enteringSession;
            Route = route;
            BackSteps = backSteps;
        }

        /// <summary>要求された遷移の種類。</summary>
        public NavigationAction Action { get; }

        /// <summary>遷移元。初回の表示では未設定。</summary>
        public ScreenDefinition? From { get; }

        /// <summary>遷移先として選択した画面。</summary>
        public ScreenDefinition To { get; }

        /// <summary>遷移先に渡す引数。</summary>
        public object? Arguments { get; }

        /// <summary>現在の履歴に対する確認済みの再要求か。</summary>
        public bool Confirmed { get; }

        /// <summary>今回の遷移で新たに入るセッション。</summary>
        public Session? EnteringSession { get; }

        /// <summary>遷移元と遷移先を直接結ぶ経路。該当する経路がなければ未設定。</summary>
        public Route? Route { get; }

        /// <summary>戻る操作で要求した段数。</summary>
        public int BackSteps { get; }
    }

    /// <summary>ホストに戻る入力を供給する。遷移中を含め、Tick ごとに一度だけ読み取られる。</summary>
    public interface IBackKeyProvider
    {
        /// <summary>新しく発生した戻る入力を消費する。</summary>
        /// <returns>この呼び出しで新しい押下を検出した場合に true。</returns>
        bool WasPressed();
    }

    /// <summary>ホストの生成時に読み取る経路、演出、先読み、復旧の設定。</summary>
    public sealed class NavigationOptions
    {
        /// <summary>許可する遷移と戻り先の判定方法。省略するとホストのマップに従う。</summary>
        public IRouter? Router { get; set; }

        /// <summary>Tick で監視する戻る入力。省略すると入力を自動処理しない。</summary>
        public IBackKeyProvider? BackKeyProvider { get; set; }

        /// <summary>開閉演出の既定の実行方法。</summary>
        public TransitionMode Mode { get; set; } = TransitionMode.Sequential;

        /// <summary>画面、セッション、演出を切り替える既定の順序。</summary>
        public TransitionOrder Order { get; set; }

        /// <summary>遷移内容から実行手順を選ぶ関数。</summary>
        public Func<NavigationIntent, ITransition?>? ResolveTransition { get; set; }

        /// <summary>遷移中に使う個別の演出を生成する関数。</summary>
        public Func<NavigationIntent, ITransitionEffect?>? CreateEffect { get; set; }

        /// <summary>ロードの用途に応じて優先度などを一時変更する関数。返したハンドルは処理終了時に破棄される。</summary>
        public Func<NavigationLoad, IDisposable>? BeginLoading { get; set; }

        /// <summary>演出や画面の準備などを待機できる時間。既定は 10 秒。</summary>
        public TimeSpan EffectTimeout { get; set; } = TimeSpan.FromSeconds(10);

        /// <summary>常駐するシーンと画面データの推定容量の上限。単位は MiB。既定は無制限。</summary>
        public long MaxResidentMiB { get; set; } = long.MaxValue;

        /// <summary>経路の先読み優先度を計算する戦略。省略すると経路の設定に従う。</summary>
        public IPreloadStrategy? PreloadStrategy { get; set; }

        /// <summary>自動先読みの探索深度、件数、容量の上限。既定では無効。</summary>
        public ScenePreloadLimits Preloads { get; set; } = ScenePreloadLimits.Disabled;

        /// <summary>使用済みの資源を再利用できる戻り距離。0 では離脱時に使用済みの先読みを解放する。</summary>
        public int UnpreloadAdjacentDepth { get; set; }

        /// <summary>遷移を許可するときは Success、確認が必要なときは NeedsConfirmation などを返す関数。</summary>
        public Func<NavigationIntent, NavigationStatus>? Guard { get; set; }

        /// <summary>復旧不能時に代替画面の表示を依頼する関数。復帰時には false を渡す。</summary>
        public Action<bool>? EmergencyDisplay { get; set; }

        /// <summary>診断用に保持するイベント件数。0 で履歴の記録を無効にする。</summary>
        public int HistoryCapacity { get; set; } = 96;
    }

    /// <summary>画面やモーダルの遷移を要求し、現在の状態を調べるための窓口。</summary>
    public interface INavigation
    {
        /// <summary>指定した画面を現在のタブの履歴に積む。</summary>
        /// <typeparam name="T">遷移先の引数型。</typeparam>
        /// <param name="screen">遷移先の通常画面。</param>
        /// <param name="arguments">新しい履歴項目に保存する引数。</param>
        /// <param name="token">確定前のキャンセル要求。</param>
        /// <param name="confirmation">確認を経て再実行する場合のスタンプ。</param>
        /// <param name="sessions">新たに開始するセッションへ渡す引数。</param>
        /// <param name="transition">今回だけ使う演出の指定。</param>
        /// <returns>要求の成否と確定時のスタンプ。</returns>
        Task<NavigationResult> PushAsync<T>(Screen<T> screen, T arguments, CancellationToken token = default,
            NavigationStamp? confirmation = null, SessionValues? sessions = null,
            TransitionRequest? transition = null);

        /// <summary>現在の履歴項目を指定した画面で置き換える。</summary>
        /// <typeparam name="T">遷移先の引数型。</typeparam>
        /// <param name="screen">置き換え後の通常画面。</param>
        /// <param name="arguments">新しい履歴項目に保存する引数。</param>
        /// <param name="token">確定前のキャンセル要求。</param>
        /// <param name="confirmation">確認を経て再実行する場合のスタンプ。</param>
        /// <param name="sessions">新たに開始するセッションへ渡す引数。</param>
        /// <param name="transition">今回だけ使う演出の指定。</param>
        /// <returns>要求の成否と確定時のスタンプ。</returns>
        Task<NavigationResult> ReplaceAsync<T>(Screen<T> screen, T arguments, CancellationToken token = default,
            NavigationStamp? confirmation = null, SessionValues? sessions = null,
            TransitionRequest? transition = null);

        /// <summary>すべてのタブとモーダルを閉じ、指定したルート画面からやり直す。</summary>
        /// <typeparam name="T">遷移先の引数型。</typeparam>
        /// <param name="root">最初に表示するルート画面。</param>
        /// <param name="arguments">ルートの初期引数。</param>
        /// <param name="tab">作成するタブ名。</param>
        /// <param name="token">確定前のキャンセル要求。</param>
        /// <param name="confirmation">確認を経て再実行する場合のスタンプ。</param>
        /// <param name="sessions">新たに開始するセッションへ渡す引数。</param>
        /// <param name="transition">今回だけ使う演出の指定。</param>
        /// <returns>要求の成否と確定時のスタンプ。</returns>
        Task<NavigationResult> ResetAsync<T>(Screen<T> root, T arguments, string tab = "Main",
            CancellationToken token = default, NavigationStamp? confirmation = null, SessionValues? sessions = null,
            TransitionRequest? transition = null);

        /// <summary>タブの直前の画面を復元する。初めて選ぶタブではルートを開く。</summary>
        /// <typeparam name="T">遷移先の引数型。</typeparam>
        /// <param name="tab">切り替え先のタブ名。</param>
        /// <param name="root">初回に表示するルート画面。</param>
        /// <param name="arguments">新規タブのルートに渡す引数。</param>
        /// <param name="token">確定前のキャンセル要求。</param>
        /// <param name="confirmation">確認を経て再実行する場合のスタンプ。</param>
        /// <param name="sessions">新たに開始するセッションへ渡す引数。</param>
        /// <param name="transition">今回だけ使う演出の指定。</param>
        /// <returns>要求の成否と確定時のスタンプ。</returns>
        Task<NavigationResult> SelectTabAsync<T>(string tab, Screen<T> root, T arguments,
            CancellationToken token = default, NavigationStamp? confirmation = null, SessionValues? sessions = null,
            TransitionRequest? transition = null);

        /// <summary>最前面のモーダルを閉じる。モーダルがない場合は一段戻る。</summary>
        /// <param name="token">確定前のキャンセル要求。</param>
        /// <param name="returnValue">戻り先に届ける値。</param>
        /// <param name="confirmation">確認を経て再実行する場合のスタンプ。</param>
        /// <param name="transition">今回だけ使う演出の指定。</param>
        /// <returns>戻る操作の結果。戻り先がない場合は Unhandled。</returns>
        Task<NavigationResult> BackAsync(CancellationToken token = default, object? returnValue = null,
            NavigationStamp? confirmation = null, TransitionRequest? transition = null);

        /// <summary>指定した段数だけ履歴を戻る。モーダル表示中に複数段は戻れない。</summary>
        /// <param name="steps">戻る段数。1 以上を指定する。</param>
        /// <param name="token">確定前のキャンセル要求。</param>
        /// <param name="returnValue">戻り先に届ける値。</param>
        /// <param name="confirmation">確認を経て再実行する場合のスタンプ。</param>
        /// <param name="transition">今回だけ使う演出の指定。</param>
        /// <returns>戻る操作の結果。戻り先がない場合は Unhandled。</returns>
        /// <exception cref="ArgumentOutOfRangeException">段数が 1 未満の場合。</exception>
        Task<NavigationResult> BackAsync(int steps, CancellationToken token = default, object? returnValue = null,
            NavigationStamp? confirmation = null, TransitionRequest? transition = null);

        /// <summary>所有者が存続する間だけ表示できるモーダルを開く。</summary>
        /// <typeparam name="T">モーダルの引数型。</typeparam>
        /// <typeparam name="TResult">回答の型。</typeparam>
        /// <param name="owner">モーダルの寿命を制限するスコープ。</param>
        /// <param name="dialog">マップに登録したモーダル。</param>
        /// <param name="arguments">表示時に渡す引数。</param>
        /// <param name="token">表示を確定するまでのキャンセル要求。</param>
        /// <param name="sessions">新たに開始するセッションへ渡す引数。</param>
        /// <param name="transition">今回だけ使う演出の指定。</param>
        /// <returns>表示結果と、成功時の回答チケット。回答を待つにはチケットの Result を使う。</returns>
        Task<Presentation<TResult>> PresentAsync<T, TResult>(SceneScope owner, Dialog<T, TResult> dialog,
            T arguments, CancellationToken token = default, SessionValues? sessions = null,
            TransitionRequest? transition = null);

        /// <summary>自動先読みとは独立して、画面の必須シーンと準備データを保持する。</summary>
        /// <param name="screen">マップに登録した先読み対象。</param>
        /// <param name="token">取得を取り消すためのトークン。</param>
        /// <returns>呼び出し元が利用後に破棄する保持ハンドル。共有データはホストが解放する。</returns>
        /// <exception cref="InvalidOperationException">常駐予算に収まらない場合。</exception>
        Task<NavigationPin> PreloadAsync(ScreenDefinition screen, CancellationToken token = default);

        /// <summary>現在のタブ、履歴、モーダル、先読みと処理中の操作を読み取る。</summary>
        /// <returns>呼び出し時点の診断情報。</returns>
        NavigationSnapshot Inspect();
    }
}
