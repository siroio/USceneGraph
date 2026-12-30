using System;
using System.Collections.Generic;
using System.Linq;

namespace USceneGraph
{
    /// <summary>カタログの構築時に見つかった問題と、原因となるシーンの並び。</summary>
    public sealed class SceneCatalogIssue
    {
        /// <summary>検出した問題のコードと、原因の特定に必要なキーの並びを保存する。</summary>
        internal SceneCatalogIssue(string code, params SceneKey[] path)
        {
            Code = code;
            Path = Array.AsReadOnly(path);
        }

        /// <summary>循環、未登録の参照先、重複などを区別する診断コード。</summary>
        public string Code { get; }

        /// <summary>問題に関係するキーの順序。循環では閉路をたどれる。</summary>
        public IReadOnlyList<SceneKey> Path { get; }

        /// <summary>診断コードとシーンの経路を一行にまとめる。</summary>
        /// <returns>検証で見つかった問題と該当する経路の表示文字列。</returns>
        public override string ToString() => Code + " " + string.Join(" -> ", Path);
    }

    /// <summary>シーンの定義や依存関係を検証し、ロード順を確定できなかった場合の例外。</summary>
    public sealed class SceneCatalogException : ArgumentException
    {
        /// <summary>一度のカタログ検証で見つかった問題をまとめる。</summary>
        internal SceneCatalogException(List<SceneCatalogIssue> issues)
            : base("Invalid scene catalog: " + string.Join(", ", issues))
        {
            Issues = issues.AsReadOnly();
        }

        /// <summary>検証中に集めた問題の一覧。同時に複数の定義を修正する際に利用できる。</summary>
        public IReadOnlyList<SceneCatalogIssue> Issues { get; }
    }

    /// <summary>実行前にシーンの一意性と依存関係を検証し、同じ設定を複数のランタイムから利用できるようにする。</summary>
    public sealed partial class SceneCatalog
    {
        /// <summary>シーンキーを定義に対応付ける索引。</summary>
        private readonly Dictionary<SceneKey, SceneDefinition> _items = new();

        /// <summary>必須依存をその利用者より先に並べた、再現可能なロード順。</summary>
        public IReadOnlyList<SceneKey> LoadOrder { get; }

        /// <summary>登録したキーから、サービスの必須依存も反映した定義を取得する。</summary>
        /// <param name="key">検索するシーンキー。</param>
        /// <exception cref="KeyNotFoundException">未登録のキーを指定した場合。</exception>
        public SceneDefinition this[SceneKey key] => _items[key];

        /// <summary>指定したキーが登録されているか判定する。</summary>
        /// <param name="key">検索するシーンキー。</param>
        /// <returns>キーに対応する定義が存在する場合に true。</returns>
        public bool Contains(SceneKey key) => _items.ContainsKey(key);

        /// <summary>新しく作成するランタイムに適用する自動先読みの初期制限。</summary>
        public ScenePreloadLimits PreloadLimits { get; }

        /// <summary>カタログからたどれる先読み候補が一つ以上あるか。</summary>
        internal bool HasPreloadTargets { get; }

        /// <summary>自動先読みを無効にしたカタログを構築する。</summary>
        /// <param name="definitions">登録するシーン定義。</param>
        public SceneCatalog(IEnumerable<SceneDefinition> definitions) : this(definitions, ScenePreloadLimits.Disabled) { }

        /// <summary>シーンと自動先読みの上限を指定してカタログを構築する。</summary>
        /// <param name="definitions">登録するシーン定義。</param>
        /// <param name="preloadLimits">深さ、件数、メモリ見積もりの上限。</param>
        public SceneCatalog(IEnumerable<SceneDefinition> definitions, ScenePreloadLimits preloadLimits)
            : this(definitions, preloadLimits, Array.Empty<SceneService>()) { }

        /// <summary>サービス提供元を必須依存に加え、参照先と循環を検証してロード順を確定する。</summary>
        /// <param name="definitions">キーとアセット ID が一意なシーン定義。</param>
        /// <param name="preloadLimits">自動先読みの初期制限。</param>
        /// <param name="services">サービス名、公開元、必須とする利用者の対応。</param>
        /// <exception cref="SceneCatalogException">重複、自己参照、参照先の欠落、必須依存の循環などを検出した場合。</exception>
        /// <exception cref="ArgumentException">サービス名や提供元に矛盾がある場合。</exception>
        public SceneCatalog(IEnumerable<SceneDefinition> definitions, ScenePreloadLimits preloadLimits,
            IEnumerable<SceneService> services)
        {
            PreloadLimits = preloadLimits ?? throw new ArgumentNullException(nameof(preloadLimits));
            if (definitions == null) throw new ArgumentNullException(nameof(definitions));
            var issues = new List<SceneCatalogIssue>();
            RegisterScenes(definitions, issues);
            ResolveServices(services ?? throw new ArgumentNullException(nameof(services)));
            HasPreloadTargets = _items.Values.Any(scene => scene.PreloadTargets.Count > 0);
            LoadOrder = ValidateDependencies(issues);
        }

        /// <summary>論理キー、アセット、配信先の重複を検査し、最初の定義を検証対象に残す。</summary>
        private void RegisterScenes(IEnumerable<SceneDefinition> definitions, List<SceneCatalogIssue> issues)
        {
            var assets = new Dictionary<string, SceneKey>(StringComparer.Ordinal);
            var locations = new Dictionary<string, SceneKey>(StringComparer.Ordinal);
            foreach (var item in definitions)
            {
                if (item == null) throw new ArgumentException("Null scene definition.", nameof(definitions));

                if (!_items.TryAdd(item.Key, item))
                    issues.Add(new SceneCatalogIssue("USG009", item.Key));
                else if (!assets.TryAdd(item.AssetId, item.Key))
                    issues.Add(new SceneCatalogIssue("USG009", assets[item.AssetId], item.Key));
                else if (item.LocationKey != null && !locations.TryAdd(item.LocationKey, item.Key))
                    issues.Add(new SceneCatalogIssue("USG009", locations[item.LocationKey], item.Key));
            }

            if (_items.Count == 0) issues.Add(new SceneCatalogIssue("USG009"));
        }

        /// <summary>解決済みのサービスを含めて検証し、必須依存だけでロード順を決定する。</summary>
        private IReadOnlyList<SceneKey> ValidateDependencies(List<SceneCatalogIssue> issues)
        {
            var keys = _items.Keys.OrderBy(key => key).ToArray();
            var children = keys.ToDictionary(key => key, _ => new List<SceneKey>());
            foreach (var key in keys)
            {
                var scene = _items[key];
                ValidateLinks(key, scene.PreloadTargets, issues);
                ValidateLinks(key, scene.Requires, issues, children[key]);
            }

            var order = DependencyOrder.Compute(keys, children, Comparer<SceneKey>.Default,
                cycle => issues.Add(new SceneCatalogIssue("USG001", cycle)));
            if (issues.Count > 0) throw new SceneCatalogException(issues);
            return order.AsReadOnly();
        }

        /// <summary>並べ替え済みの参照先を一度走査し、必須辺を集める場合だけ有効なキーを追加する。</summary>
        private void ValidateLinks(SceneKey source, IReadOnlyList<SceneKey> targets,
            List<SceneCatalogIssue> issues, List<SceneKey>? required = null)
        {
            SceneKey previous = default;
            foreach (var target in targets)
            {
                if (target == previous) issues.Add(new SceneCatalogIssue("USG009", source, target));
                else if (target == source) issues.Add(new SceneCatalogIssue("USG002", source, target));
                else if (!Contains(target)) issues.Add(new SceneCatalogIssue("USG003", source, target));
                else required?.Add(target);
                previous = target;
            }
        }
    }
}
