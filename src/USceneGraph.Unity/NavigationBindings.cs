using System;
using System.Collections.Generic;
using System.Linq;
using USceneGraph.Navigation;
using Spec = USceneGraph.Unity.NavigationCatalogAsset.ScreenSpec;
using Section = USceneGraph.Unity.NavigationCatalogAsset.SessionSpec;

namespace USceneGraph.Unity
{
    /// <summary>生成した画面引数の型と画面定義の対応を、バインド時に検査するための属性。</summary>
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class NavigationParameterAttribute : Attribute
    {
        /// <summary>この引数を受け取る画面 ID。</summary>
        public string Screen { get; }

        /// <summary>生成元の画面を指定する。</summary>
        /// <param name="screen">対応する画面 ID。</param>
        public NavigationParameterAttribute(string screen) => Screen = screen;
    }

    /// <summary>グラフに保存した ID と、ゲーム側の型付きビュー、セッション、演出の生成処理を対応付ける。</summary>
    public sealed class NavigationBindings
    {
        /// <summary>画面 ID に対応する型付き画面定義の生成関数。</summary>
        private readonly Dictionary<string, Func<Spec, Session?, SceneKey[], ScreenDefinition>> _make = new(StringComparer.Ordinal);

        /// <summary>画面引数からセッション共有キーを得る関数。</summary>
        private readonly Dictionary<string, Func<object?, object>> _keys = new(StringComparer.Ordinal);

        /// <summary>セッション ID と生成関数の対応。</summary>
        private readonly Dictionary<string, Func<Section, SceneKey[], Session?, Session>> _sessions = new(StringComparer.Ordinal);

        /// <summary>遷移ごとに新しい演出を作るための名前付き登録。</summary>
        private readonly Dictionary<string, Func<ITransitionEffect>> _effects = new(StringComparer.Ordinal);

        /// <summary>通常画面またはモーダルの生成処理が登録済みか調べる。</summary>
        /// <param name="id">画面 ID。</param>
        /// <returns>指定した ID のビュー生成処理が登録されている場合に true。</returns>
        public bool HasScreen(string id) => _make.ContainsKey(id);

        /// <summary>セッションの生成処理が登録済みか調べる。</summary>
        /// <param name="id">セッション ID。</param>
        /// <returns>指定した ID のセッションが登録されている場合に true。</returns>
        public bool HasSession(string id) => _sessions.ContainsKey(id);

        /// <summary>型指定のないセッションの共有キーを登録する。</summary>
        /// <param name="id">セッション ID。</param>
        /// <param name="identity">画面引数から値型または文字列の共有キーを返す関数。</param>
        /// <returns>続けて登録できるように、この登録先自身を返す。</returns>
        public NavigationBindings ShareBy(string id, Func<object?, object> identity)
        {
            _keys.Add(id, identity ?? throw new ArgumentNullException(nameof(identity)));
            return this;
        }

        /// <summary>専用の引数型を持たないセッションのライフサイクルを登録する。</summary>
        /// <param name="id">セッション ID。</param>
        /// <param name="lifecycle">セッションの開始ごとに実装を生成する関数。</param>
        /// <returns>続けて登録できるように、この登録先自身を返す。</returns>
        public NavigationBindings Session(string id, Func<NavigationNode>? lifecycle)
        {
            _sessions.Add(id, (spec, keys, parent) =>
            {
                if (!string.IsNullOrEmpty(spec.arguments)) throw new ArgumentException("Expected typed session " + id);
                return new Session(id, keys, parent, Identity(id), spec.order, lifecycle);
            });
            return this;
        }

        /// <summary>型付きセッションの生成方法と共有条件を登録する。</summary>
        /// <typeparam name="T">カタログに宣言したセッション引数の型。</typeparam>
        /// <param name="id">セッション ID。</param>
        /// <param name="lifecycle">ライフサイクルの生成関数。</param>
        /// <param name="identity">引数から共有キーを返す関数。</param>
        /// <returns>続けて登録できるように、この登録先自身を返す。</returns>
        public NavigationBindings Session<T>(string id, Func<NavigationNode>? lifecycle = null, Func<T, object>? identity = null)
        {
            _sessions.Add(id, (spec, keys, parent) =>
            {
                if (spec.arguments != typeof(T).FullName) throw new ArgumentException("Unexpected session parameter " + id);
                if (_keys.ContainsKey(id)) throw new ArgumentException("Set identity on the typed session " + id);
                return new Session<T>(id, keys, parent, identity, spec.order, lifecycle);
            });
            return this;
        }

        /// <summary>型指定のないセッションの共有キー生成関数を取得する。</summary>
        private Func<object?, object>? Identity(string id) => _keys.TryGetValue(id, out var get) ? get : null;

        /// <summary>親の定義と必要なシーンを使ってセッションを構築する。</summary>
        internal Session CreateSession(Section spec, SceneKey[] keys, Session? parent, bool validating)
        {
            if (_sessions.TryGetValue(spec.id, out var make)) return make(spec, keys, parent);
            if (!validating && !string.IsNullOrWhiteSpace(spec.arguments))
                throw new ArgumentException("Bind typed session " + spec.id);
            return new Session(spec.id, keys, parent, Identity(spec.id), spec.order);
        }

        /// <summary>グラフ上で名前を指定できる画面遷移演出を登録する。</summary>
        /// <param name="id">演出 ID。</param>
        /// <param name="factory">遷移ごとに演出を生成する関数。</param>
        /// <returns>続けて登録できるように、この登録先自身を返す。</returns>
        public NavigationBindings Effect(string id, Func<ITransitionEffect> factory)
        {
            _effects.Add(id, factory ?? throw new ArgumentNullException(nameof(factory)));
            return this;
        }

        /// <summary>経路、入るセッション、遷移先の順で演出を選ぶ関数を構築する。</summary>
        internal Func<NavigationIntent, ITransitionEffect?> Effects(NavigationCatalogAsset asset)
        {
            Func<ITransitionEffect>? Find(string id)
            {
                if (string.IsNullOrWhiteSpace(id)) return null;
                return _effects.TryGetValue(id, out var make) ? make : throw new ArgumentException("Bind effect " + id);
            }
            var edges = asset.routes.ToDictionary(r => (r.from, r.to), r => Find(r.effect));
            var pages = asset.screens.ToDictionary(s => s.id, s => Find(s.effect), StringComparer.Ordinal);
            var sessions = asset.sessions.ToDictionary(s => s.id, s => Find(s.effect), StringComparer.Ordinal);
            return intent =>
            {
                Func<ITransitionEffect>? effect = null;
                if (intent.Route.HasValue && intent.From != null) edges.TryGetValue((intent.From.Id, intent.To.Id), out effect);
                if (effect == null && intent.EnteringSession != null) sessions.TryGetValue(intent.EnteringSession.Id, out effect);
                return (effect ?? pages[intent.To.Id])?.Invoke();
            };
        }

        /// <summary>通常画面のビューと準備処理を登録する。</summary>
        /// <typeparam name="T">画面の引数型。</typeparam>
        /// <param name="id">カタログ上の画面 ID。</param>
        /// <param name="factory">表示ごとに新しいビューを作る関数。</param>
        /// <param name="lifecycle">画面ごとにライフサイクル実装を作る関数。</param>
        /// <param name="prepare">画面定義で共有する準備データの生成関数。容量と対で指定する。</param>
        /// <param name="defaultArguments">ツリーの祖先の履歴を補うときに使う引数の生成関数。</param>
        /// <returns>続けて登録できるように、この登録先自身を返す。</returns>
        public NavigationBindings Screen<T>(string id, Func<ScreenContext, T, NavigationView> factory,
            Func<NavigationNode>? lifecycle = null, Func<ScreenResource>? prepare = null, Func<T>? defaultArguments = null)
        {
            _make.Add(id, (spec, session, keys) =>
            {
                Check(spec, typeof(T), null, false);
                return new Screen<T>(id, factory, keys, spec.root, session, spec.singleInstance,
                    defaultArguments, lifecycle, Preparation(spec, prepare));
            });
            return this;
        }

        /// <summary>戻るときに値を渡せる通常画面を登録する。</summary>
        /// <typeparam name="T">画面の引数型。</typeparam>
        /// <typeparam name="TResult">戻り値の型。</typeparam>
        /// <param name="id">カタログ上の画面 ID。</param>
        /// <param name="factory">表示ごとに新しいビューを作る関数。</param>
        /// <param name="lifecycle">画面ごとにライフサイクル実装を作る関数。</param>
        /// <param name="prepare">画面定義で共有する準備データの生成関数。容量と対で指定する。</param>
        /// <param name="defaultArguments">ツリーの祖先の履歴を補うときに使う引数の生成関数。</param>
        /// <returns>続けて登録できるように、この登録先自身を返す。</returns>
        public NavigationBindings Screen<T, TResult>(string id, Func<ScreenContext, T, NavigationView> factory,
            Func<NavigationNode>? lifecycle = null, Func<ScreenResource>? prepare = null, Func<T>? defaultArguments = null)
        {
            _make.Add(id, (spec, session, keys) =>
            {
                Check(spec, typeof(T), typeof(TResult), false);
                return new Screen<T, TResult>(id, factory, keys, spec.root, session, spec.singleInstance,
                    defaultArguments, lifecycle, Preparation(spec, prepare));
            });
            return this;
        }

        /// <summary>回答を受け取れるモーダルを登録する。</summary>
        /// <typeparam name="T">表示時の引数型。</typeparam>
        /// <typeparam name="TResult">回答の型。</typeparam>
        /// <param name="id">カタログ上の画面 ID。</param>
        /// <param name="factory">表示ごとに新しいビューを作る関数。</param>
        /// <param name="lifecycle">画面ごとにライフサイクル実装を作る関数。</param>
        /// <param name="prepare">画面定義で共有する準備データの生成関数。容量と対で指定する。</param>
        /// <returns>続けて登録できるように、この登録先自身を返す。</returns>
        public NavigationBindings Dialog<T, TResult>(string id, Func<ScreenContext, T, NavigationView> factory,
            Func<NavigationNode>? lifecycle = null, Func<ScreenResource>? prepare = null)
        {
            _make.Add(id, (spec, session, keys) =>
            {
                Check(spec, typeof(T), typeof(TResult), true);
                return new Dialog<T, TResult>(id, factory, keys, spec.dismissOnBack, session, spec.singleInstance,
                    lifecycle, Preparation(spec, prepare));
            });
            return this;
        }

        /// <summary>準備データの容量と生成関数が対で指定されているか検証する。</summary>
        private static ScreenPreparation? Preparation(Spec spec, Func<ScreenResource>? prepare)
        {
            if (spec.preparationMiB == 0 && prepare == null) return null;
            if (spec.preparationMiB < 1 || prepare == null)
                throw new ArgumentException("Specify both data size and preparation factory for " + spec.id);
            return new ScreenPreparation(spec.preparationMiB, prepare);
        }

        /// <summary>宣言した画面種別、引数型、回答型が登録したビューと一致するかを検査する。</summary>
        private static void Check(Spec spec, Type arguments, Type? result, bool modal)
        {
            bool matches = spec.generateArguments
                ? Attribute.GetCustomAttribute(arguments, typeof(NavigationParameterAttribute)) is NavigationParameterAttribute attribute &&
                  attribute.Screen == spec.id
                : spec.arguments == arguments.FullName;
            var reply = spec.Modal ? spec.result : spec.backResult;
            if (!matches || spec.Modal != modal || (string.IsNullOrEmpty(reply) ? null : reply) != result?.FullName)
                throw new ArgumentException("View binding does not match the declared types of " + spec.id);
        }

        /// <summary>指定した画面の生成関数で実行時の画面定義を作る。</summary>
        internal ScreenDefinition Create(Spec spec, Session? session, SceneKey[] keys) =>
            _make.TryGetValue(spec.id, out var factory) ? factory(spec, session, keys) :
                throw new ArgumentException("Missing view factory for " + spec.id);
    }

    /// <summary>カタログと生成処理を結び付けた実行用の定義。各 ID から遷移先を型付きで取得できる。</summary>
    public sealed class NavigationProgram
    {
        /// <summary>ID から型付きの画面定義を検索する索引。</summary>
        private readonly Dictionary<string, ScreenDefinition> _pages;

        /// <summary>ID から所属セッションを検索する索引。</summary>
        private readonly Dictionary<string, Session> _sessions;

        /// <summary>検証済みの索引、経路、実行設定をまとめる。</summary>
        internal NavigationProgram(Dictionary<string, ScreenDefinition> pages, Dictionary<string, Session> sessions,
            NavigationMap map, NavigationOptions options)
        {
            _pages = pages;
            _sessions = sessions;
            Map = map;
            Options = options;
        }

        /// <summary>ホストに登録する経路と画面の定義。</summary>
        public NavigationMap Map { get; }

        /// <summary>カタログの設定と登録済み演出を組み合わせたホストの初期設定。</summary>
        public NavigationOptions Options { get; }

        /// <summary>登録済みのセッション定義を取得する。</summary>
        /// <param name="id">セッション ID。</param>
        /// <returns>指定した ID に対応するセッション。</returns>
        /// <exception cref="KeyNotFoundException">指定した ID の登録がない場合。</exception>
        public Session Session(string id) => _sessions[id];

        /// <summary>引数型を指定してセッション定義を取得する。</summary>
        /// <typeparam name="T">登録時の引数型。</typeparam>
        /// <param name="id">セッション ID。</param>
        /// <returns>指定した引数型を受け取るセッション。</returns>
        /// <exception cref="KeyNotFoundException">指定した ID の登録がない場合。</exception>
        /// <exception cref="InvalidCastException">定義の種類または指定した型引数が登録内容と異なる場合。</exception>
        public Session<T> Session<T>(string id) => (Session<T>)_sessions[id];

        /// <summary>通常画面の定義を取得する。</summary>
        /// <typeparam name="T">画面の引数型。</typeparam>
        /// <param name="id">画面 ID。</param>
        /// <returns>指定した引数型を受け取る通常画面。</returns>
        /// <exception cref="KeyNotFoundException">指定した ID の登録がない場合。</exception>
        /// <exception cref="InvalidCastException">定義の種類または指定した型引数が登録内容と異なる場合。</exception>
        public Screen<T> Screen<T>(string id) => (Screen<T>)_pages[id];

        /// <summary>戻り値を持つ通常画面の定義を取得する。</summary>
        /// <typeparam name="T">画面の引数型。</typeparam>
        /// <typeparam name="TResult">戻り値の型。</typeparam>
        /// <param name="id">画面 ID。</param>
        /// <returns>指定した引数型と戻り値の型を持つ通常画面。</returns>
        /// <exception cref="KeyNotFoundException">指定した ID の登録がない場合。</exception>
        /// <exception cref="InvalidCastException">定義の種類または指定した型引数が登録内容と異なる場合。</exception>
        public Screen<T, TResult> Screen<T, TResult>(string id) => (Screen<T, TResult>)_pages[id];

        /// <summary>モーダルの定義を取得する。</summary>
        /// <typeparam name="T">表示時の引数型。</typeparam>
        /// <typeparam name="TResult">回答の型。</typeparam>
        /// <param name="id">モーダルの ID。</param>
        /// <returns>指定した引数型と回答型を持つモーダル。</returns>
        /// <exception cref="KeyNotFoundException">指定した ID の登録がない場合。</exception>
        /// <exception cref="InvalidCastException">定義の種類または指定した型引数が登録内容と異なる場合。</exception>
        public Dialog<T, TResult> Dialog<T, TResult>(string id) => (Dialog<T, TResult>)_pages[id];
    }
}
