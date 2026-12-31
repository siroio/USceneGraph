using System;
using System.Collections.Generic;
using UnityEngine;

namespace USceneGraph.Unity
{
    /// <summary>Inspector とグラフで編集し、実行時に独立したシーンカタログへ変換するアセット。</summary>
    [CreateAssetMenu(menuName = "USceneGraph/Scene Catalog", fileName = "SceneCatalog")]
    public sealed class SceneCatalogAsset : ScriptableObject
    {
        /// <summary>一つのシーンのロード元、必須依存、先読み候補を指定する項目。</summary>
        [Serializable]
        public sealed class Entry
        {
            /// <summary>コードとグラフで使用する安定したシーンキー。</summary>
            public string key = "";

            /// <summary>通常のリリース用カタログから除外するか。</summary>
            [Tooltip("通常の Player 向けカタログから除外します。")] public bool debugOnly;

            /// <summary>プロジェクト内のシーンアセットのパス。</summary>
            [ScenePath] public string assetPath = "";

            /// <summary>Addressables 経由で取得する場合の GUID。標準の加算ロードでは空欄。</summary>
            [HideInInspector]
            public string addressableGuid = "";

            /// <summary>このシーンを実行するための必須依存先。循環は許可されない。</summary>
            public string[] requires = Array.Empty<string>();

            /// <summary>自動先読みで検討する候補。必須の保持関係は作らない。</summary>
            public string[] preloadTargets = Array.Empty<string>();

            /// <summary>追加メモリの推定量。単位は MiB。0 は未設定として自動先読みから除く。</summary>
            [Min(0), Tooltip("追加メモリの見積もり。0 は未設定で、自動先読みの対象外です。")]
            public int estimatedMiB;

            /// <summary>先読み候補の優先度。大きい値を優先する。</summary>
            public int preloadPriority;
#if UNITY_EDITOR
            /// <summary>Editor で保存したノードの配置とグループ。</summary>
            [HideInInspector] public NodeLayout layout;
#endif

            /// <summary>Inspector から編集できる空の項目を作る。</summary>
            public Entry() { }

            /// <summary>標準ロード用のシーンと必須依存先を指定する。</summary>
            /// <param name="key">シーンキー。</param>
            /// <param name="assetPath">シーンアセットのパス。</param>
            /// <param name="requires">必須依存先のキー。</param>
            public Entry(string key, string assetPath, params string[] requires)
            {
                this.key = key;
                this.assetPath = assetPath;
                this.requires = requires;
            }
        }

        /// <summary>名前で参照するサービスと、その提供シーンの公開物の対応。</summary>
        [Serializable]
        public sealed class Service
        {
            /// <summary>サービスを指定するときの一意の名前。</summary>
            public string name = "";

            /// <summary>サービスの提供元となるシーンキー。</summary>
            public string provider = "";

            /// <summary>提供元が登録する公開 ID。</summary>
            public string exportId = "";

            /// <summary>サービスとして公開する契約型の完全名。</summary>
            [Tooltip("公開する契約型の完全名")] public string contract = "";

            /// <summary>このサービスを必須とするシーンキーの一覧。</summary>
            [Tooltip("このサービスを必須とするシーンのキー")] public string[] requiredBy = Array.Empty<string>();
        }

        /// <summary>名前で解決するサービスの契約と提供元。</summary>
        public Service[] services = Array.Empty<Service>();

        /// <summary>管理対象のシーンと依存先の一覧。</summary>
        public Entry[] scenes = Array.Empty<Entry>();

        /// <summary>シーンやサービスの参照を検証するナビゲーション設定。</summary>
        public NavigationCatalogAsset? navigation;

        /// <summary>区画とシーンキーを照合するためのワールド設定。</summary>
        public WorldMapAsset? world;

        /// <summary>シーン間の自動先読みでたどる最大深度。0 で無効。</summary>
        [Min(0), Tooltip("0 で自動先読みを無効にします。")] public int preloadDepth;

        /// <summary>先読みの対象にできるシーン数の上限。</summary>
        [Min(0)] public int maxPreloads = 4;

        /// <summary>シーンの先読みで追加できる推定容量。単位は MiB。</summary>
        [Min(0)] public int preloadBudgetMiB = 128;

#if UNITY_EDITOR
        /// <summary>テスト再生時に常駐させる起動シーン。管理対象のシーンを含めない。</summary>
        [Tooltip("テスト再生時だけ使う起動シーン。管理対象を含まない Bootstrap を指定します。")]
        public UnityEditor.SceneAsset? testStartScene;

        /// <summary>実行時の診断にも使える Editor のシーンノード配置。</summary>
        [Serializable]
        public struct NodeLayout
        {
            /// <summary>保存済みの座標を使うか。</summary>
            public bool positioned;

            /// <summary>グラフ上でのノードの位置。</summary>
            public Vector2 position;

            /// <summary>所属グループの名前。未分類のときは空欄。</summary>
            public string group;
        }

        /// <summary>実行中のカタログを延命せずに、構築時の配置を参照するための関連付け。</summary>
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SceneCatalog,
            Dictionary<SceneKey, NodeLayout>> Layouts = new();

        /// <summary>カタログごとに Editor での直接ロードを許可したシーン。</summary>
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SceneCatalog,
            HashSet<SceneKey>> DebugScenes = new();

        /// <summary>ビルド一覧にないシーンをデバッグ用としてロードできるか判定する。</summary>
        internal static bool AllowsDebug(SceneCatalog catalog, SceneKey key) =>
            DebugScenes.TryGetValue(catalog, out var keys) && keys.Contains(key);

        /// <summary>カタログを構築した時点でのグラフの配置を取得する。</summary>
        /// <param name="catalog">参照する実行時カタログ。</param>
        /// <param name="key">表示するシーンのキー。</param>
        /// <returns>保存した配置。未設定の場合は既定値。</returns>
        public static NodeLayout GetLayout(SceneCatalog catalog, SceneKey key) =>
            Layouts.TryGetValue(catalog, out var nodes) && nodes.TryGetValue(key, out var layout) ? layout : default;
#endif

        /// <summary>現在の設定を検証し、ゲームセッション用のホストを作る。再生中のメインスレッドで呼ぶ。</summary>
        /// <param name="options">同時ロード数や診断履歴などの設定。省略すると既定値。</param>
        /// <returns>セッション終了時に DisposeAsync で閉じるホスト。画面やワールドで共有する。</returns>
        public UnitySceneHost CreateHost(SceneRuntimeOptions? options = null) => new(Build(), options);

        /// <summary>実行時のカタログを作る。Editor またはデバッグビルドではデバッグ用シーンも含める。</summary>
        /// <returns>作成後のアセット変更に影響されないカタログ。</returns>
        public SceneCatalog Build() => Build(Application.isEditor || Debug.isDebugBuild);

        /// <summary>デバッグ用シーンを含めるか指定して依存先、サービス、関連アセットを検証する。</summary>
        /// <param name="includeDebug">デバッグ用シーンも含める場合に true。</param>
        /// <returns>検証済みのカタログ。</returns>
        public SceneCatalog Build(bool includeDebug)
        {
            if (scenes == null) throw new ArgumentException("Missing catalog entries.");
            var definitions = new List<SceneDefinition>(scenes.Length);
            var excluded = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in scenes)
            {
                if (entry == null) throw new ArgumentException("Missing catalog entry.");
                if (!includeDebug && entry.debugOnly)
                {
                    excluded.Add(entry.key);
                    continue;
                }
                definitions.Add(CreateDefinition(entry));
            }

            var contracts = CreateServices(excluded);
            var limits = new ScenePreloadLimits(preloadDepth, maxPreloads, preloadBudgetMiB);
            var catalog = new SceneCatalog(definitions, limits, contracts);
#if UNITY_EDITOR
            RegisterEditorData(catalog, includeDebug);
#endif
            if (navigation) navigation!.Validate(catalog);
            if (world) world!.Validate(catalog);
            return catalog;
        }

        /// <summary>配信方式を検証し、アセット上の配列を実行時のキーと先読み設定に変換する。</summary>
        private static SceneDefinition CreateDefinition(Entry entry)
        {
            var required = Array.ConvertAll(entry.requires ?? Array.Empty<string>(), key => new SceneKey(key));
            var targets = Array.ConvertAll(entry.preloadTargets ?? Array.Empty<string>(), key => new SceneKey(key));
            SceneDefinition definition;
            if (string.IsNullOrEmpty(entry.addressableGuid))
                definition = SceneDefinition.ForAsset(entry.key, entry.assetPath, required);
            else
            {
                if (entry.debugOnly || !Guid.TryParseExact(entry.addressableGuid, "N", out var guid) || guid == Guid.Empty)
                    throw new ArgumentException("Invalid Addressables GUID or debug-only scene: " + entry.key);
                definition = SceneDefinition.ForLocation(entry.key, entry.assetPath, guid.ToString("N"), required);
            }
            return definition.WithPreload(entry.estimatedMiB, entry.preloadPriority, targets);
        }

        /// <summary>除外したデバッグシーンを利用者から外し、通常シーンから要求される契約は検証のため残す。</summary>
        private List<SceneService> CreateServices(HashSet<string> excluded)
        {
            var contracts = new List<SceneService>();
            foreach (var service in services)
            {
                var owners = new List<SceneKey>();
                foreach (var key in service.requiredBy)
                    if (!excluded.Contains(key)) owners.Add(key);
                if (excluded.Contains(service.provider) && owners.Count == 0) continue;
                contracts.Add(new SceneService(service.name, service.provider, service.exportId, service.contract, owners.ToArray()));
            }
            return contracts;
        }

#if UNITY_EDITOR
        /// <summary>実行時のカタログに対応する保存済み配置とデバッグ専用シーンの許可情報を記録する。</summary>
        private void RegisterEditorData(SceneCatalog catalog, bool includeDebug)
        {
            var layouts = new Dictionary<SceneKey, NodeLayout>();
            foreach (var entry in scenes)
                if (entry.layout.positioned || !string.IsNullOrWhiteSpace(entry.layout.group))
                    layouts.Add(entry.key, entry.layout);
            if (layouts.Count > 0) Layouts.Add(catalog, layouts);
            if (includeDebug)
            {
                var keys = new HashSet<SceneKey>();
                foreach (var entry in scenes)
                    if (entry.debugOnly) keys.Add(entry.key);
                if (keys.Count != 0) DebugScenes.Add(catalog, keys);
            }
        }
#endif
    }

    /// <summary>シーンアセットの選択欄として表示するパス文字列を示す属性。</summary>
    internal sealed class ScenePathAttribute : PropertyAttribute { }
}
