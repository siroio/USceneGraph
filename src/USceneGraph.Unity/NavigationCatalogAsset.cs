using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using USceneGraph.Navigation;

namespace USceneGraph.Unity
{
    /// <summary>画面、セッション、経路、シーンの保持条件を編集するアセット。型付きの生成処理は Bind でゲーム側から渡す。</summary>
    [CreateAssetMenu(menuName = "USceneGraph/Navigation Catalog", fileName = "Navigation")]
    public sealed class NavigationCatalogAsset : ScriptableObject
    {
        /// <summary>画面間でシーンや状態を共有する一つのセッションの設定。</summary>
        [Serializable]
        public sealed class SessionSpec
        {
            /// <summary>セッション定義を識別する名前。</summary>
            public string id = "";

            /// <summary>親セッションの ID。最上位では空欄。</summary>
            public string parent = "";

            /// <summary>セッション専用の引数型の完全名。指定時には型付きの登録が必要。</summary>
            public string arguments = "";

            /// <summary>このセッションを開始するときの遷移順序。</summary>
            public TransitionOrder order;

            /// <summary>セッションに入るときの演出 ID。経路の指定を優先する。</summary>
            public string effect = "";

            /// <summary>セッションの間、直接保持するシーンキー。</summary>
            public string[] scenes = Array.Empty<string>();

            /// <summary>セッションが必要とするサービス名。提供元のシーンも保持する。</summary>
            public string[] requiredServices = Array.Empty<string>();
        }

        /// <summary>一つの通常画面またはモーダルの設定。回答の型名を指定するとモーダルになる。</summary>
        [Serializable]
        public sealed class ScreenSpec
        {
            /// <summary>マップ内で一意の画面 ID。</summary>
            public string id = "";

            /// <summary>所属する最も内側のセッション ID。独立した画面では空欄。</summary>
            public string session = "";

            /// <summary>表示時の引数型の完全名。</summary>
            public string arguments = "System.Int32";

            /// <summary>モーダルの回答型の完全名。通常画面では空欄。</summary>
            [Tooltip("空欄は通常画面。モーダルは回答の型名を指定します。")]
            public string result = "";

            /// <summary>タブの開始画面として利用できるか。</summary>
            public bool root;

            /// <summary>画面専用の引数型を生成し、属性で対応付けるか。</summary>
            public bool generateArguments;

            /// <summary>通常画面から戻り先に渡す型の完全名。</summary>
            public string backResult = "";

            /// <summary>戻り先の候補からこの画面を除外するか。</summary>
            public bool skipBack;

            /// <summary>入力経路が複数ある場合に親とする画面 ID。</summary>
            public string treeParent = "";

            /// <summary>ツリーで直接の経路を省略できる範囲。</summary>
            public Shortcut shortcut;

            /// <summary>近道を利用できる出発画面の部分木を指定する ID。</summary>
            public string shortcutScope = "";

            /// <summary>この画面から出るすべての経路を先読み候補にするか。</summary>
            public bool preloadAll;

            /// <summary>画面データの推定容量。正の値を設定する場合は準備用の生成処理も登録する。</summary>
            [Min(0)] public int preparationMiB;

            /// <summary>経路とセッションに指定がない場合に使う演出 ID。</summary>
            public string effect = "";

            /// <summary>同一画面の実体を一つに制限するか。</summary>
            public bool singleInstance;

            /// <summary>モーダルで回答せずに戻る操作を許可するか。</summary>
            public bool dismissOnBack = true;

            /// <summary>この画面が直接利用するシーンのキー。</summary>
            public string[] scenes = Array.Empty<string>();

            /// <summary>この画面で必要なサービス名。提供元のシーンも保持する。</summary>
            public string[] requiredServices = Array.Empty<string>();
#if UNITY_EDITOR
            /// <summary>ビュー実装として割り当てたスクリプト。複数画面で共用できる。</summary>
            [Tooltip("同じビューを複数の画面で使用する場合に割り当てます。")]
            public UnityEditor.MonoScript? viewScript;

            /// <summary>グラフ上で保存した位置。</summary>
            [HideInInspector] public Vector2 position;

            /// <summary>手動で保存した位置があるか。</summary>
            [HideInInspector] public bool positioned;
#endif
            /// <summary>回答型の指定があり、モーダルとして扱う画面か。</summary>
            public bool Modal => !string.IsNullOrWhiteSpace(result);
        }

        /// <summary>グラフ上の一方向の経路と、その経路での先読み、演出の設定。</summary>
        [Serializable]
        public sealed class Link
        {
            /// <summary>出発画面の ID。</summary>
            public string from = "";

            /// <summary>遷移先画面の ID。</summary>
            public string to = "";

            /// <summary>この経路を自動先読みの候補に含めるか。</summary>
            public bool preload;

            /// <summary>同じ深さの候補を比較するときの先読み優先度。</summary>
            public int priority;

            /// <summary>この経路を通るときの遷移順序。</summary>
            public TransitionOrder order;

            /// <summary>この経路を通るときに優先する演出 ID。</summary>
            public string effect = "";
        }

        /// <summary>画面間で共有するセッションの階層。</summary>
        public SessionSpec[] sessions = Array.Empty<SessionSpec>();

        /// <summary>通常画面とモーダルの一覧。</summary>
        public ScreenSpec[] screens = Array.Empty<ScreenSpec>();

        /// <summary>通常画面間の有向経路。</summary>
        public Link[] routes = Array.Empty<Link>();

        /// <summary>遷移可能な経路と戻り先の決め方。</summary>
        public RouterMode router;

        /// <summary>既定の開閉演出モード。</summary>
        public TransitionMode transition;

        /// <summary>経路やセッションで指定しなかった場合の遷移順序。</summary>
        public TransitionOrder order;

        /// <summary>使用済みデータを戻り先として残す距離。0 で離脱時に解放する。</summary>
        [Min(0)] public int unpreloadAdjacentDepth = 1;

        /// <summary>画面データとシーンの推定常駐予算。単位は MiB。0 は無制限。</summary>
        [Min(0)] public int maxResidentMiB;

        /// <summary>前景と先読みに合わせ、Unity 全体のバックグラウンドロード優先度を一時的に調整するか。</summary>
        public bool manageLoadingPriority;

        /// <summary>自動先読みで探索する最大遷移数。0 で無効。</summary>
        [Min(0)] public int preloadDepth;

        /// <summary>先読みするシーンと画面データを合わせた上限件数。</summary>
        [Min(0)] public int maxPreloads = 4;

        /// <summary>自動先読みだけに適用する容量上限。単位は MiB。</summary>
        [Min(0)] public int preloadBudgetMiB = 128;

        /// <summary>演出、先読み、予算の設定を実行時のオプションに変換する。</summary>
        /// <returns>このカタログの設定を反映した新しいナビゲーション設定。</returns>
        public NavigationOptions Options() => new()
        {
            Mode = transition,
            Order = order,
            UnpreloadAdjacentDepth = unpreloadAdjacentDepth,
            MaxResidentMiB = maxResidentMiB > 0 ? maxResidentMiB : long.MaxValue,
            BeginLoading = manageLoadingPriority ? UnityLoadingPriority.Enter : null,
            Preloads = new ScenePreloadLimits(preloadDepth, maxPreloads, preloadBudgetMiB)
        };

#if UNITY_EDITOR
        /// <summary>実行中のマップの生成元を Editor が特定するための弱い関連付け。</summary>
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<NavigationMap, NavigationCatalogAsset> Sources = new();

        /// <summary>このアセットから作ったマップかを判定する。</summary>
        internal bool Created(NavigationMap map) => Sources.TryGetValue(map, out var asset) && asset == this;
#endif

        /// <summary>ゲーム側の生成処理と宣言した型を照合し、実行用のプログラムを作る。</summary>
        /// <param name="bindings">画面、セッション、演出の登録先。</param>
        /// <param name="catalog">サービスの提供元を解決し、シーンキーを照合するカタログ。必須サービスがある場合に必要。</param>
        /// <returns>ホストに渡すマップ、設定、型付きの検索窓口。</returns>
        public NavigationProgram Bind(NavigationBindings bindings, SceneCatalog? catalog = null)
        {
            if (bindings == null) throw new ArgumentNullException(nameof(bindings));
            if (catalog == null)
            {
                if (screens.Any(s => s.requiredServices.Length > 0) || sessions.Any(s => s.requiredServices.Length > 0))
                    throw new ArgumentException("Provide the scene catalog to resolve required services.");
                ValidateTopology();
            }
            else Validate(catalog);
            var sessionMap = Sessions(bindings, catalog);
            var pages = new Dictionary<string, ScreenDefinition>(StringComparer.Ordinal);
            foreach (var data in screens)
            {
                Session? session = string.IsNullOrEmpty(data.session) ? null : sessionMap[data.session];
                var item = bindings.Create(data, session, Keys(data.scenes, data.requiredServices, catalog));
                if (!pages.TryAdd(data.id, item)) throw new ArgumentException("Duplicate screen " + data.id);
            }
            var program = new NavigationProgram(pages, sessionMap, CreateMap(pages), Options());
            program.Options.CreateEffect = bindings.Effects(this);
#if UNITY_EDITOR
            Sources.Add(program.Map, this);
#endif
            return program;
        }

        /// <summary>セッションの循環と未定義の親を検出し、親から順に定義を組み立てる。</summary>
        internal Dictionary<string, Session> Sessions(NavigationBindings bindings, SceneCatalog? catalog = null, bool validating = false)
        {
            var index = sessions.ToDictionary(s => s.id, StringComparer.Ordinal);
            var result = new Dictionary<string, Session>(StringComparer.Ordinal);
            var path = new Stack<SessionSpec>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var session in sessions)
            {
                if (result.ContainsKey(session.id)) continue;
                var current = session;
                seen.Clear();
                while (!result.ContainsKey(current.id))
                {
                    if (!seen.Add(current.id)) throw new ArgumentException("Session cycle at " + current.id);
                    path.Push(current);
                    if (string.IsNullOrEmpty(current.parent)) break;
                    if (!index.TryGetValue(current.parent, out var parent))
                        throw new ArgumentException("Unknown session " + current.parent);
                    current = parent;
                }
                while (path.Count != 0)
                {
                    var spec = path.Pop();
                    Session? parent = string.IsNullOrEmpty(spec.parent) ? null : result[spec.parent];
                    result.Add(spec.id, bindings.CreateSession(spec, Keys(spec.scenes, spec.requiredServices, catalog), parent, validating));
                }
            }
            return result;
        }

        /// <summary>明示したシーンと必須サービスの提供元を重複なく合算する。</summary>
        private static SceneKey[] Keys(string[] names, string[] services, SceneCatalog? catalog)
        {
            var scenes = names.Select(k => new SceneKey(k));
            if (catalog != null) scenes = scenes.Concat(services.Select(id => catalog.Service(id).Provider));
            return scenes.Distinct().ToArray();
        }

        /// <summary>各画面の規則と経路の先読み設定を適用し、実行時のマップを作る。</summary>
        private NavigationMap CreateMap(Dictionary<string, ScreenDefinition> pages)
        {
            var byId = screens.ToDictionary(s => s.id, StringComparer.Ordinal);
            ScreenDefinition? Lookup(string id)
            {
                if (string.IsNullOrEmpty(id)) return null;
                if (pages.TryGetValue(id, out var page)) return page;
                throw new ArgumentException("Unknown tree screen " + id);
            }
            var links = routes.Select(r => new Route(pages[r.from], pages[r.to],
                r.preload || byId[r.from].preloadAll, r.priority, r.order));
            bool tree = router == RouterMode.Tree;
            var rules = screens.Where(s => !s.Modal).Select(s => new ScreenRule(pages[s.id], !s.skipBack,
                tree ? Lookup(s.treeParent) : null, tree ? s.shortcut : Shortcut.None,
                tree && s.shortcut == Shortcut.Scoped ? Lookup(s.shortcutScope) : null));
            return new NavigationMap(router, pages.Values, links, rules);
        }

        /// <summary>ビューの生成やシーンのロードを行わずに、シーン、サービス、階層、経路の整合性を検証する。</summary>
        /// <param name="catalog">シーンと必須サービスの参照先。</param>
        public void Validate(SceneCatalog catalog)
        {
            foreach (var key in sessions.SelectMany(s => s.scenes).Concat(screens.SelectMany(s => s.scenes)))
                if (!catalog.Contains(key)) throw new ArgumentException("Unknown navigation scene " + key);
            foreach (var id in sessions.SelectMany(s => s.requiredServices).Concat(screens.SelectMany(s => s.requiredServices)))
                _ = catalog.Service(id);
            ValidateTopology();
        }

        /// <summary>ルート画面を含む完全な構成として検証する。</summary>
        internal void ValidateTopology() => ValidateTopology(false);

        /// <summary>編集途中に限り、ルート画面を追加する前の空グラフを許可する。</summary>
        internal void ValidateTopology(bool draft)
        {
            if (unpreloadAdjacentDepth < 0 || maxResidentMiB < 0 ||
                !Enum.IsDefined(typeof(TransitionMode), transition) || !Enum.IsDefined(typeof(TransitionOrder), order) ||
                !Enum.IsDefined(typeof(RouterMode), router))
                throw new ArgumentException("Invalid navigation options.");
            _ = Options();
            _ = Sessions(new NavigationBindings(), validating: true);
            ValidateScreenDefinitions();

            if (draft && screens.Length == 0) return;
            ValidateRouting();
        }

        /// <summary>画面定義とセッションの対応、経路の端点、遷移順序を検証する。</summary>
        private void ValidateScreenDefinitions()
        {
            var ids = screens.ToDictionary(s => s.id, StringComparer.Ordinal);
            foreach (var screen in screens)
            {
                if (string.IsNullOrWhiteSpace(screen.id) || screen.id.Contains("/") ||
                    (!screen.generateArguments && string.IsNullOrWhiteSpace(screen.arguments)) ||
                    screen.preparationMiB < 0 || screen.Modal && (screen.root || !string.IsNullOrEmpty(screen.backResult)))
                    throw new ArgumentException("Invalid screen definition " + screen.id);
                if (!string.IsNullOrEmpty(screen.session) && !sessions.Any(s => s.id == screen.session))
                    throw new ArgumentException("Unknown session " + screen.session);
            }
            var edges = new HashSet<(string, string)>();
            foreach (var route in routes)
                if (!ids.ContainsKey(route.from) || !ids.ContainsKey(route.to) || ids[route.from].Modal ||
                    ids[route.to].Modal || !edges.Add((route.from, route.to)))
                    throw new ArgumentException("Invalid navigation route " + route.from + " → " + route.to);
            if (sessions.Any(s => !Enum.IsDefined(typeof(TransitionOrder), s.order)) ||
                routes.Any(r => !Enum.IsDefined(typeof(TransitionOrder), r.order)))
                throw new ArgumentException("Unknown transition order.");
        }

        /// <summary>ゲーム側のファクトリを呼ばずに仮の画面で実行時の規則を検証し、経路方式では到達不能な画面も検出する。</summary>
        private void ValidateRouting()
        {
            var pages = screens.ToDictionary(s => s.id, s => s.Modal
                ? (ScreenDefinition)new Dialog<int, bool>(s.id, (_, _) => throw new NotSupportedException())
                : new Screen<int>(s.id, (_, _) => throw new NotSupportedException(), root: s.root), StringComparer.Ordinal);
            _ = CreateMap(pages);
            if (router != RouterMode.Routes) return;
            var visited = new HashSet<string>(StringComparer.Ordinal);
            var pending = new Queue<string>(screens.Where(s => s.root).Select(s => s.id));
            if (pending.Count == 0) throw new ArgumentException("Missing start screen.");
            var outgoing = routes.ToLookup(r => r.from);
            while (pending.Count != 0)
            {
                var id = pending.Dequeue();
                if (!visited.Add(id)) continue;
                foreach (var route in outgoing[id]) pending.Enqueue(route.to);
            }
            foreach (var page in screens)
                if (!page.Modal && !visited.Contains(page.id)) throw new ArgumentException("Unreachable screen " + page.id);
        }
    }

}
