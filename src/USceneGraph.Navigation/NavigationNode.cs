using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph.Navigation
{
    /// <summary>画面やセッションの構築から解放までの各段階。</summary>
    public enum NodePhase
    {
        /// <summary>スコープと引数を受け取る。</summary>
        Standby,

        /// <summary>利用する資源をロードする。</summary>
        Load,

        /// <summary>ロード済みの資源を初期化する。</summary>
        Initialize,

        /// <summary>アクティブな期間に入る。</summary>
        Activate,

        /// <summary>アクティブな期間を終える。</summary>
        Deactivate,

        /// <summary>初期化した状態を片付ける。</summary>
        Terminate,

        /// <summary>ロードした資源を非同期に解放する。</summary>
        Unload,

        /// <summary>このインスタンスの利用を終える。</summary>
        Release
    }

    /// <summary>画面またはセッションのライフサイクル処理を計測した記録。</summary>
    public readonly struct NodeEvent
    {
        /// <summary>この処理の契機になった遷移の ID。</summary>
        public long TransitionId { get; }

        /// <summary>処理対象の画面またはセッションの ID。</summary>
        public string Id { get; }

        /// <summary>セッションの処理であれば true。画面の処理であれば false。</summary>
        public bool IsSession { get; }

        /// <summary>呼び出したライフサイクル処理。</summary>
        public NodePhase Phase { get; }

        /// <summary>処理開始時の通知なら true、終了時の通知なら false。</summary>
        public bool Begin { get; }

        /// <summary>終了時に判明した処理結果。</summary>
        public NavigationStatus? Outcome { get; }

        /// <summary>対象の処理に要した時間。</summary>
        public TimeSpan Duration { get; }

        /// <summary>ノードの処理段階を遷移番号と対応付け、開始または結果を記録する。</summary>
        internal NodeEvent(long transition, NodeContext node, NodePhase phase, bool begin,
            NavigationStatus? outcome, TimeSpan duration)
        {
            TransitionId = transition;
            Id = node.Id;
            IsSession = node.IsSession;
            Phase = phase;
            Begin = begin;
            Outcome = outcome;
            Duration = duration;
        }
    }

    /// <summary>一つの画面またはセッションの生存期間を担当する。各開始処理に渡すトークンは、対になる終了処理の前に取り消される。</summary>
    public abstract class NavigationNode
    {
        /// <summary>初回のロード前にコンテキストを受け取る。</summary>
        /// <param name="context">所有スコープ、引数、シーンなどの参照先。</param>
        /// <param name="token">Release の前に取り消されるトークン。</param>
        public virtual void Standby(NodeContext context, CancellationToken token) { }

        /// <summary>初期化に必要な資源を非同期にロードする。</summary>
        /// <param name="token">ロード中止時または UnloadAsync の前に取り消されるトークン。</param>
        /// <returns>ホストが初期化へ進める時点で完了するタスク。</returns>
        public virtual Task LoadAsync(CancellationToken token) => Task.CompletedTask;

        /// <summary>ロード済みの資源を使って状態を初期化する。</summary>
        /// <param name="token">初期化中止時または Terminate の前に取り消されるトークン。</param>
        /// <returns>ノードを有効にする準備が整った時点で完了するタスク。</returns>
        public virtual Task InitializeAsync(CancellationToken token) => Task.CompletedTask;

        /// <summary>画面やセッションがアクティブになるたびに呼ばれる。</summary>
        /// <param name="token">次の Deactivate の前に取り消されるトークン。</param>
        public virtual void Activate(CancellationToken token) { }

        /// <summary>アクティブな間だけ毎フレーム呼ばれる。</summary>
        /// <param name="deltaTime">前フレームからの経過秒数。</param>
        public virtual void Update(float deltaTime) { }

        /// <summary>初期化を終えてから更新が停止されるまで、非アクティブ時にも呼ばれる。</summary>
        /// <param name="deltaTime">前フレームからの経過秒数。</param>
        public virtual void UpdateAlways(float deltaTime) { }

        /// <summary>アクティブな期間に登録した入力や購読を解除する。</summary>
        public virtual void Deactivate() { }

        /// <summary>InitializeAsync で構築した状態を片付ける。</summary>
        public virtual void Terminate() { }

        /// <summary>LoadAsync で取得した資源を非同期に解放する。</summary>
        /// <returns>待機時に確保したものを除く、読み込み資源の解放を待つタスク。</returns>
        public virtual Task UnloadAsync() => Task.CompletedTask;

        /// <summary>Standby から保持していた参照を手放す。</summary>
        public virtual void Release() { }
    }

    /// <summary>一つのライフサイクルに渡される画面またはセッション固有の情報。</summary>
    public sealed class NodeContext
    {
        /// <summary>画面またはセッションの定義 ID。</summary>
        public string Id { get; }

        /// <summary>セッションのコンテキストなら true。</summary>
        public bool IsSession { get; }

        /// <summary>このノードの遷移要求を受け付ける窓口。</summary>
        public INavigation Navigation { get; }

        /// <summary>このノードが使用するシーンの所有範囲。</summary>
        public SceneScope Scope { get; }

        /// <summary>ホストが取得したシーンの一覧。解放はホストが担当する。</summary>
        public IReadOnlyList<SceneLease> Leases { get; }

        /// <summary>親セッションのコンテキスト。親がいなければ未設定。</summary>
        public NodeContext? Parent { get; }

        /// <summary>このコンテキストを受け取ったライフサイクル実装。</summary>
        public NavigationNode Node { get; }

        /// <summary>画面のために準備したデータ。準備を使わない場合は未設定。</summary>
        public ScreenResource? Resource { get; internal set; }

        /// <summary>この画面またはセッションに渡された引数。</summary>
        public object? Arguments { get; }

        /// <summary>戻る操作で渡された値。値を伴わないときは未設定。</summary>
        public object? ReturnValue { get; }

        /// <summary>ノードから利用できる親子関係、シーン、引数、戻り値をまとめる。</summary>
        internal NodeContext(string id, bool session, INavigation navigation, SceneScope scope,
            IReadOnlyList<SceneLease> leases, NodeContext? parent, NavigationNode node, object? args, object? result)
        {
            Id = id;
            IsSession = session;
            Navigation = navigation;
            Scope = scope;
            Leases = leases;
            Parent = parent;
            Node = node;
            Arguments = args;
            ReturnValue = result;
        }
    }

    /// <summary>画面引数とは独立して、型付きの引数で開始するセッション。</summary>
    /// <typeparam name="T">セッションの引数型。</typeparam>
    public sealed class Session<T> : Session
    {
        /// <summary>SessionValues で受け取る引数を使って共有キーを決める。</summary>
        /// <param name="id">セッションを識別する名前。</param>
        /// <param name="scenes">このセッションが直接使用するシーン。</param>
        /// <param name="parent">外側のセッション。</param>
        /// <param name="identity">共有キーを生成する関数。値型または文字列を返す。省略時は ID を使う。</param>
        /// <param name="order">新たにセッションへ入るときの遷移順序。</param>
        /// <param name="lifecycle">セッションの開始時に呼ぶライフサイクル生成関数。</param>
        public Session(string id, SceneKey[]? scenes = null, Session? parent = null, Func<T, object>? identity = null,
            TransitionOrder order = TransitionOrder.Default, Func<NavigationNode>? lifecycle = null)
            : base(id, scenes, parent, identity == null ? null : args => identity((T)args!), order, lifecycle) { }

        /// <summary>このセッションに指定された値を取り出し、指定がなければ引数型の既定値を返す。</summary>
        internal override object? Argument(SessionValues? values, object? screen) =>
            values != null && values.TryGet(this, out var value) ? value : default(T);
    }

    /// <summary>セッション定義ごとの引数の組。同じ型の引数を使う複数のセッションを区別する。</summary>
    public sealed class SessionValues
    {
        /// <summary>セッション定義ごとに保持する引数。値の追加時は辞書の写しを使う。</summary>
        private readonly Dictionary<Session, object?> _items;

        /// <summary>組み立て済みのセッション引数を新しい値として保持する。</summary>
        private SessionValues(Dictionary<Session, object?> items) => _items = items;

        /// <summary>一つのセッションに渡す値を指定する。</summary>
        /// <typeparam name="T">セッション引数の型。</typeparam>
        /// <param name="session">値を渡す定義。</param>
        /// <param name="value">セッションの引数。</param>
        /// <returns>指定した一件を含む引数の組。</returns>
        public static SessionValues For<T>(Session<T> session, T value) =>
            new(new Dictionary<Session, object?> { [session] = value });

        /// <summary>指定したセッションの引数を追加または更新した新しい組を返す。</summary>
        /// <typeparam name="T">セッション引数の型。</typeparam>
        /// <param name="session">値を渡す定義。</param>
        /// <param name="value">新しい引数。</param>
        /// <returns>元の組を変更せずに作った引数の組。</returns>
        public SessionValues With<T>(Session<T> session, T value) =>
            new(new Dictionary<Session, object?>(_items) { [session] = value });

        /// <summary>未指定と明示的な null を区別して引数を取り出す。</summary>
        internal bool TryGet(Session session, out object? value) => _items.TryGetValue(session, out value);

        /// <summary>遷移先の親セッションに必要な値だけを選び、引き継ぐ値より明示指定を優先する。</summary>
        internal static SessionValues? Select(ScreenDefinition screen, SessionValues? supplied, SessionValues? inherited)
        {
            if (supplied == null && inherited == null) return null;
            var result = new Dictionary<Session, object?>();
            foreach (var session in screen.Ancestors())
                if (supplied != null && supplied.TryGet(session, out var value) ||
                    inherited != null && inherited.TryGet(session, out value))
                    result.Add(session, value);
            return result.Count == 0 ? null : new SessionValues(result);
        }
    }

    /// <summary>戻るときに値を返せる通常画面の定義。</summary>
    /// <typeparam name="T">画面を開くときの引数型。</typeparam>
    /// <typeparam name="TResult">戻り先に渡す値の型。</typeparam>
    public sealed class Screen<T, TResult> : Screen<T>
    {
        /// <summary>戻り値を伴う通常画面の生成方法と依存先を指定する。</summary>
        /// <param name="id">マップ内で一意の画面 ID。</param>
        /// <param name="create">コンテキストと引数からビューを作る関数。</param>
        /// <param name="scenes">画面が直接使用するシーン。</param>
        /// <param name="root">タブの起点として開けるか。</param>
        /// <param name="session">表示中に共有するセッション。</param>
        /// <param name="singleInstance">同じ画面の実体を同時に複数作らないか。</param>
        /// <param name="defaultArguments">ツリー上で省略した祖先の履歴を補うための引数生成関数。</param>
        /// <param name="lifecycle">画面ごとに新しいライフサイクル実装を作る関数。</param>
        /// <param name="preparation">表示前に共有データを準備する設定。</param>
        public Screen(string id, Func<ScreenContext, T, NavigationView> create, SceneKey[]? scenes = null,
            bool root = false, Session? session = null, bool singleInstance = false, Func<T>? defaultArguments = null,
            Func<NavigationNode>? lifecycle = null, ScreenPreparation? preparation = null)
            : base(id, create, scenes, root, session, singleInstance, defaultArguments, lifecycle, preparation) { }

        /// <summary>画面から戻す値が宣言された結果型に適合するか判定する。</summary>
        internal override bool Accepts(object? result) => result == null || result is TResult;

        /// <summary>現在表示中の画面から型付きの値を返し、一段戻る。</summary>
        /// <param name="source">値を返す画面の有効なコンテキスト。</param>
        /// <param name="value">戻り先で読み取る値。</param>
        /// <param name="token">遷移のキャンセル要求。</param>
        /// <param name="transition">今回だけ使う演出の指定。</param>
        /// <returns>戻る操作の結果。古いコンテキストからの要求は Stale になる。</returns>
        public Task<NavigationResult> ReturnAsync(ScreenContext source, TResult value, CancellationToken token = default,
            TransitionRequest? transition = null) =>
            ((NavigationHost)source.Navigation).ReturnAsync(this, source, value, token, transition);
    }
}
