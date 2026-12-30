using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph.Navigation
{
    /// <summary>マップ内の一つの画面を表す定義。同じ定義を再訪したときの履歴はルーターの規則で決まる。</summary>
    public abstract class ScreenDefinition
    {
        /// <summary>画面の ID と必要なシーンを検証し、親セッションや表示条件を保持する。</summary>
        internal ScreenDefinition(string id, SceneKey[]? scenes, Session? session, bool root, bool single,
            bool modal, bool dismissible, Func<NavigationNode>? lifecycle)
        {
            Id = CheckId(id);
            Scenes = Keys(scenes);
            Session = session;
            IsRoot = root;
            SingleInstance = single;
            IsModal = modal;
            DismissOnBack = dismissible;
            Lifecycle = lifecycle;
        }

        /// <summary>空文字やスラッシュを含まない、マップ内で一意の名前。</summary>
        public string Id { get; }

        /// <summary>親セッションの分を除いた、この画面が直接使うシーン。</summary>
        public IReadOnlyList<SceneKey> Scenes { get; }

        /// <summary>この画面を含む最も内側のセッション。</summary>
        public Session? Session { get; }

        /// <summary>タブを開始できるルート画面か。</summary>
        public bool IsRoot { get; }

        /// <summary>所有者を指定して重ねるモーダルか。</summary>
        public bool IsModal { get; }

        /// <summary>同じ定義から同時に作る画面を一つに制限するか。</summary>
        public bool SingleInstance { get; }

        /// <summary>最前面のモーダルで戻る操作による終了を許可するか。</summary>
        public bool DismissOnBack { get; }

        /// <summary>表示前のデータ準備と必要容量の設定。</summary>
        public ScreenPreparation? Preparation { get; internal set; }

        /// <summary>表示ごとにライフサイクル実装を生成する関数。</summary>
        public Func<NavigationNode>? Lifecycle { get; }

        /// <summary>戻る操作で渡された結果をこの画面が扱えるか判定する。</summary>
        internal virtual bool Accepts(object? result) => true;

        /// <summary>ツリーの途中に画面を補うときに使う引数を返す。</summary>
        internal virtual object? DefaultArguments() => null;

        /// <summary>この訪問のコンテキストと引数からビューを作る。</summary>
        internal abstract NavigationView Create(ScreenContext context, object? args);

        /// <summary>ID が空でなく、パスの一要素として使えることを確認する。</summary>
        internal static string CheckId(string id) => string.IsNullOrWhiteSpace(id) || id.Contains("/")
            ? throw new ArgumentException("An ID must be one non-empty path component.", nameof(id)) : id;

        /// <summary>シーンキーを検証して呼び出し元の配列から独立した一覧にする。</summary>
        internal static IReadOnlyList<SceneKey> Keys(SceneKey[]? scenes)
        {
            var keys = (scenes ?? Array.Empty<SceneKey>()).Distinct().ToArray();
            if (keys.Any(k => k == default)) throw new ArgumentException("Invalid scene key.", nameof(scenes));
            return Array.AsReadOnly(keys);
        }

        /// <summary>所属するセッションを親子関係に沿って列挙する。</summary>
        internal IEnumerable<Session> Ancestors()
        {
            var stack = new Stack<Session>();
            for (var current = Session; current != null; current = current.Parent) stack.Push(current);
            return stack;
        }

        /// <summary>セッションと画面の両方が必要とするシーンキーを重複なく返す。</summary>
        internal IEnumerable<SceneKey> Required => Ancestors().SelectMany(s => s.Scenes).Concat(Scenes).Distinct();
    }

    /// <summary>複数の画面でシーンや状態を共有する範囲。定義と共有キーが一致する共通の階層を再利用する。</summary>
    public class Session
    {
        /// <summary>引数からセッションを共有できる範囲を決める値を取り出す関数。</summary>
        private readonly Func<object?, object>? _identity;

        /// <summary>セッションの定義を識別する名前。</summary>
        public string Id { get; }

        /// <summary>外側のセッション。最上位では未設定。</summary>
        public Session? Parent { get; }

        /// <summary>このセッションへ入るときに適用する遷移の順序。</summary>
        public TransitionOrder Order { get; }

        /// <summary>セッションの存続中に直接保持するシーン。</summary>
        public IReadOnlyList<SceneKey> Scenes { get; }

        /// <summary>画面引数から共有条件を指定できるセッションを作る。</summary>
        /// <param name="id">セッションを識別する名前。</param>
        /// <param name="scenes">このセッションが直接使用するシーン。</param>
        /// <param name="parent">外側のセッション。</param>
        /// <param name="identity">共有キーを生成する関数。値型または文字列を返す。省略時は ID を使う。</param>
        /// <param name="order">新たにセッションへ入るときの遷移順序。</param>
        /// <param name="lifecycle">セッションの開始時に呼ぶライフサイクル生成関数。</param>
        public Session(string id, SceneKey[]? scenes = null, Session? parent = null,
            Func<object?, object>? identity = null, TransitionOrder order = TransitionOrder.Default,
            Func<NavigationNode>? lifecycle = null)
        {
            Id = ScreenDefinition.CheckId(id);
            Scenes = ScreenDefinition.Keys(scenes);
            Parent = parent;
            _identity = identity;
            Order = order;
            Lifecycle = lifecycle;
        }

        /// <summary>新しいセッションの実体に対応するライフサイクルの生成関数。</summary>
        public Func<NavigationNode>? Lifecycle { get; }

        /// <summary>セッションの共有判定と初期化に渡す引数を解決する。</summary>
        internal virtual object? Argument(SessionValues? values, object? screen) => screen;

        /// <summary>共有キーを値型か文字列に制限し、選択関数がなければ定義 ID を使う。</summary>
        internal object Key(object? args)
        {
            if (_identity == null) return Id;
            var value = _identity(args);
            if (value == null || (!value.GetType().IsValueType && !(value is string)))
                throw new ArgumentException($"Session '{Id}' requires a value key.");
            return value;
        }
    }

    /// <summary>型付きの引数からビューを生成する通常画面の定義。</summary>
    /// <typeparam name="T">画面を開くときの引数型。</typeparam>
    public class Screen<T> : ScreenDefinition
    {
        /// <summary>型付きの引数と訪問ごとの状態から画面を作るファクトリー。</summary>
        private readonly Func<ScreenContext, T, NavigationView> _create;

        /// <summary>経路を補う際に明示的な引数のない画面へ渡す値を作る関数。</summary>
        private readonly Func<T>? _defaultArguments;

        /// <summary>通常画面の生成方法と、表示中に必要なシーンを指定する。</summary>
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
            : base(id, scenes, session, root, singleInstance, false, false, lifecycle)
        {
            _create = create ?? throw new ArgumentNullException(nameof(create));
            _defaultArguments = defaultArguments;
            Preparation = preparation;
        }

        /// <summary>補完用の引数を生成し、指定がなければ引数型の既定値を返す。</summary>
        internal override object? DefaultArguments() => _defaultArguments == null ? default(T) : _defaultArguments();

        /// <summary>保存した引数を宣言された型に戻してビューを生成する。</summary>
        internal override NavigationView Create(ScreenContext context, object? args) => _create(context, (T)args!);
    }

    /// <summary>所有者を指定して表示し、回答を受け取るモーダルの定義。</summary>
    /// <typeparam name="T">表示時の引数型。</typeparam>
    /// <typeparam name="TResult">回答の型。</typeparam>
    public sealed class Dialog<T, TResult> : ScreenDefinition
    {
        /// <summary>ダイアログごとのコンテキストと入力値からビューを生成する関数。</summary>
        private readonly Func<ScreenContext, T, NavigationView> _create;

        /// <summary>モーダルの生成方法と、戻る操作で閉じられるかを指定する。</summary>
        /// <param name="id">画面 ID。</param>
        /// <param name="create">表示時にビューを作る関数。</param>
        /// <param name="scenes">表示中に直接使用するシーン。</param>
        /// <param name="dismissOnBack">回答せずに戻ることを許可するか。</param>
        /// <param name="session">所属するセッション。</param>
        /// <param name="singleInstance">同時表示を一つに制限するか。</param>
        /// <param name="lifecycle">モーダルのライフサイクル生成関数。</param>
        /// <param name="preparation">共有データの準備設定。</param>
        public Dialog(string id, Func<ScreenContext, T, NavigationView> create, SceneKey[]? scenes = null,
            bool dismissOnBack = true, Session? session = null, bool singleInstance = false,
            Func<NavigationNode>? lifecycle = null, ScreenPreparation? preparation = null)
            : base(id, scenes, session, false, singleInstance, true, dismissOnBack, lifecycle)
        {
            _create = create ?? throw new ArgumentNullException(nameof(create));
            Preparation = preparation;
        }

        /// <summary>型付きの入力値を渡して今回のモーダル表示を生成する。</summary>
        internal override NavigationView Create(ScreenContext context, object? args) => _create(context, (T)args!);
    }

    /// <summary>通常画面の間の有向経路と、先読みや演出の指定。</summary>
    public readonly struct Route
    {
        /// <summary>この経路の出発画面。</summary>
        public ScreenDefinition From { get; }

        /// <summary>この経路で到達する画面。</summary>
        public ScreenDefinition To { get; }

        /// <summary>既定の先読み戦略でこの経路を探索するか。</summary>
        public bool Preload { get; }

        /// <summary>同じ深さの先読み候補で優先する度合い。大きい順に検査する。</summary>
        public int Priority { get; }

        /// <summary>この経路を通るときに使う遷移順序。</summary>
        public TransitionOrder Order { get; }

        /// <summary>一方向の経路を指定する。</summary>
        /// <param name="from">遷移元。</param>
        /// <param name="to">遷移先。</param>
        /// <param name="preload">自動先読みの候補に含めるか。</param>
        /// <param name="priority">先読みの優先度。</param>
        /// <param name="order">この経路で適用する遷移順序。</param>
        public Route(ScreenDefinition from, ScreenDefinition to, bool preload = false, int priority = 0,
            TransitionOrder order = TransitionOrder.Default)
        {
            From = from;
            To = to;
            Preload = preload;
            Priority = priority;
            Order = order;
        }
    }

    /// <summary>遷移可能な画面と経路を検証して保持する。自動先読みの探索では明示的な経路だけをたどる。</summary>
    public sealed partial class NavigationMap
    {
        /// <summary>登録済みの画面を ID で引く索引。</summary>
        private readonly Dictionary<string, ScreenDefinition> _screens = new(StringComparer.Ordinal);

        /// <summary>各画面から直接移動できる経路の一覧。</summary>
        private readonly Dictionary<ScreenDefinition, List<Route>> _edges = new();

        /// <summary>モーダルを含む登録済みの画面定義。</summary>
        public IReadOnlyList<ScreenDefinition> Screens { get; }

        /// <summary>明示的に登録した有向経路。</summary>
        public IReadOnlyList<Route> Routes { get; }

        /// <summary>明示的な経路に沿って移動するマップを作る。</summary>
        /// <param name="screens">一つ以上のルートを含む画面定義。</param>
        /// <param name="routes">登録した通常画面の間の有向経路。</param>
        public NavigationMap(IEnumerable<ScreenDefinition> screens, params Route[] routes)
            : this(RouterMode.Routes, screens, routes) { }

        /// <summary>履歴の方式を選び、経路の重複、親の循環、近道の範囲などを検証する。</summary>
        /// <param name="mode">履歴の方式。</param>
        /// <param name="screens">一つ以上のルートを含む画面定義。</param>
        /// <param name="routes">通常画面の間の有向経路。</param>
        /// <param name="rules">画面別の戻り先やツリーの規則。</param>
        /// <exception cref="ArgumentException">画面または経路に重複や不整合がある場合。</exception>
        public NavigationMap(RouterMode mode, IEnumerable<ScreenDefinition> screens,
            IEnumerable<Route> routes, IEnumerable<ScreenRule>? rules = null)
        {
            Mode = mode;
            var sessions = new Dictionary<string, Session>(StringComparer.Ordinal);
            foreach (var screen in screens)
            {
                if (screen == null || !_screens.TryAdd(screen.Id, screen))
                    throw new ArgumentException("Duplicate or null screen: " + screen?.Id, nameof(screens));
                _edges.Add(screen, new List<Route>());
                foreach (var path in screen.Ancestors())
                    if (!sessions.TryAdd(path.Id, path) && sessions[path.Id] != path)
                        throw new ArgumentException("Conflicting session definitions: " + path.Id);
            }
            if (!_screens.Values.Any(s => s.IsRoot)) throw new ArgumentException("Declare a start screen.");
            var links = routes.ToArray();
            foreach (var route in links)
            {
                if (!Contains(route.From) || !Contains(route.To) || route.From.IsModal || route.To.IsModal ||
                    _edges[route.From].Any(r => r.To == route.To))
                    throw new ArgumentException("Invalid or duplicate navigation route.", nameof(routes));
                _edges[route.From].Add(route);
            }
            Screens = Array.AsReadOnly(_screens.Values.ToArray());
            Routes = Array.AsReadOnly(links);
            ConfigureRouter(rules);
        }

        /// <summary>指定した画面定義のインスタンスがマップに登録されているか判定する。</summary>
        /// <param name="screen">検索する画面。</param>
        /// <returns>同じ ID の登録先が指定された画面定義そのものであれば true。</returns>
        public bool Contains(ScreenDefinition screen) => screen != null && _edges.ContainsKey(screen);

        /// <summary>この画面を起点とする経路を登録済みの索引から取得する。</summary>
        internal IEnumerable<Route> Exits(ScreenDefinition screen) => _edges[screen];
    }

    /// <summary>表示と入力をホストが切り替えるためのビュー。開閉処理では表示演出を実装する。</summary>
    public abstract class NavigationView : IAsyncDisposable
    {
        /// <summary>ビューの表示状態を変更する。</summary>
        /// <param name="visible">表示するときは true。</param>
        public abstract void SetVisible(bool visible);

        /// <summary>ビューが操作を受け付けるか切り替える。</summary>
        /// <param name="enabled">現在の入力先にするときは true。</param>
        public abstract void SetInput(bool enabled);

        /// <summary>開く処理で表示を有効にする直前に呼ばれる。</summary>
        public virtual void BeforeOpen() { }

        /// <summary>開く処理が完了すると呼ばれる。</summary>
        public virtual void AfterOpen() { }

        /// <summary>閉じる処理の開始時に呼ばれる。</summary>
        public virtual void BeforeClose() { }

        /// <summary>ビューを非表示にした後に呼ばれる。</summary>
        public virtual void AfterClose() { }

        /// <summary>ビューを表示した状態で開始演出を再生する。</summary>
        /// <param name="token">演出を中止するためのトークン。</param>
        /// <returns>開始演出の完了をホストへ伝えるタスク。</returns>
        public virtual Task OpenAsync(CancellationToken token) => Task.CompletedTask;

        /// <summary>ビューを非表示にする前に終了演出を再生する。</summary>
        /// <param name="token">演出を中止するためのトークン。</param>
        /// <returns>ビューを閉じる処理が完了したことを伝えるタスク。</returns>
        public virtual Task CloseAsync(CancellationToken token) => Task.CompletedTask;

        /// <summary>失敗した遷移から表示を戻す。既定では OpenAsync を呼ぶ。</summary>
        /// <param name="token">復元のキャンセル要求。</param>
        /// <returns>旧画面を再び表示できるようになるまで待つタスク。</returns>
        public virtual Task RestoreAsync(CancellationToken token) => OpenAsync(token);

        /// <summary>未完了の演出が後から画面を書き換えないよう、表示先を同期的に切り離す。</summary>
        public abstract void Detach();

        /// <summary>ビュー固有の資源を解放する。</summary>
        /// <returns>この表示に固有のリソースの破棄を待つタスク。</returns>
        public virtual ValueTask DisposeAsync() => default;
    }

    /// <summary>一つの表示に紐付く遷移窓口、利用可能なシーン、復元用の状態と戻り値。</summary>
    public sealed class ScreenContext
    {
        /// <summary>今回の表示中に更新し、離脱時に履歴へ保存する状態。</summary>
        private readonly Dictionary<string, object?> _state;

        /// <summary>画面側で検出した依存の喪失をホストへ伝える処理。</summary>
        private readonly Action _lost;

        /// <summary>履歴 ID、表示の寿命、取得済みの参照と戻り値をビューへ渡せる形にまとめる。</summary>
        internal ScreenContext(INavigation navigation, long entry, SceneScope scope,
            IReadOnlyList<SceneLease> leases, Dictionary<string, object?> state, Action lost, object? result)
        {
            Navigation = navigation;
            EntryId = entry;
            Scope = scope;
            Leases = leases;
            _state = state;
            _lost = lost;
            ReturnValue = result;
        }

        /// <summary>この画面から遷移を要求するための窓口。</summary>
        public INavigation Navigation { get; }

        /// <summary>この表示に対応する履歴 ID。</summary>
        public long EntryId { get; }

        /// <summary>画面の終了とともに閉じる所有範囲。</summary>
        public SceneScope Scope { get; }

        /// <summary>ホストが画面用に取得したシーン。画面から直接返却する必要はない。</summary>
        public IReadOnlyList<SceneLease> Leases { get; }

        /// <summary>この画面に戻るときに渡された値。</summary>
        public object? ReturnValue { get; }

        /// <summary>入力可能な期間を表すトークン。非アクティブになるとキャンセルされる。</summary>
        public CancellationToken ActiveToken { get; internal set; } = new(true);

        /// <summary>ライフサイクル実装があれば、そのコンテキスト。</summary>
        public NodeContext? Node { get; internal set; }

        /// <summary>画面定義に対応する準備済みデータ。寿命はホストが管理する。</summary>
        public ScreenResource? Resource { get; internal set; }

        /// <summary>戻り値が指定した型なら取り出す。</summary>
        /// <typeparam name="T">期待する戻り値の型。</typeparam>
        /// <param name="value">取得した値。失敗時には既定値。</param>
        /// <returns>型が一致する値があるときに true。</returns>
        public bool TryGetResult<T>(out T value)
        {
            if (ReturnValue is T match)
            {
                value = match;
                return true;
            }
            value = default!;
            return false;
        }

        /// <summary>現在の履歴項目に復元用の値を保存する。</summary>
        /// <typeparam name="T">保存する値型。</typeparam>
        /// <param name="name">この履歴内で使うキー。</param>
        /// <param name="value">スクロール位置や選択番号など、戻ったときに復元する値。</param>
        public void Save<T>(string name, T value) where T : struct => _state[name] = value;

        /// <summary>現在の履歴項目に文字列を保存する。</summary>
        /// <param name="name">この履歴内で使うキー。</param>
        /// <param name="value">戻ったときに復元する文字列。</param>
        public void Save(string name, string value) => _state[name] = value;

        /// <summary>同じ履歴項目に保存した値を読み取る。</summary>
        /// <typeparam name="T">保存時の型。</typeparam>
        /// <param name="name">保存時のキー。</param>
        /// <param name="value">取得した値。見つからない場合は既定値。</param>
        /// <returns>キーと型が一致した場合に true。</returns>
        public bool TryRestore<T>(string name, out T value)
        {
            if (_state.TryGetValue(name, out var raw) && raw is T match)
            {
                value = match;
                return true;
            }
            value = default!;
            return false;
        }

        /// <summary>現在のダイアログの回答を受け取るチケット。</summary>
        internal IReply? Reply { get; set; }

        /// <summary>このモーダルの呼び出し元に回答を返して閉じる。</summary>
        /// <typeparam name="TResult">モーダル定義で指定した回答型。</typeparam>
        /// <param name="answer">返したい値。</param>
        /// <param name="token">閉じる操作のキャンセル要求。</param>
        /// <param name="transition">今回だけ使う演出の指定。</param>
        /// <returns>モーダルを閉じる操作の結果。</returns>
        /// <exception cref="InvalidOperationException">対応する回答チケットがないか回答の型が異なる場合。</exception>
        public Task<NavigationResult> AnswerAsync<TResult>(TResult answer, CancellationToken token = default,
            TransitionRequest? transition = null)
        {
            if (!(Reply is ModalTicket<TResult> ticket)) throw new InvalidOperationException("Unexpected dialog result type.");
            return ticket.ResolveAsync(answer, token, transition);
        }

        /// <summary>利用中の依存先が失われたことをホストに知らせ、復旧処理の対象にする。</summary>
        public void ReportDependencyLost() => _lost();
    }
}
