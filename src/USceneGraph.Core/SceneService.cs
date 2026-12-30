using System;
using System.Collections.Generic;
using System.Linq;

namespace USceneGraph
{
    /// <summary>公開サービスの名前と契約型、提供シーン、その提供元を必須とするシーンを定義する。</summary>
    public sealed class SceneService
    {
        /// <summary>カタログ内でサービスを検索するための一意な名前。</summary>
        public string Name { get; }

        /// <summary>このサービスを提供するシーン。</summary>
        public SceneKey Provider { get; }

        /// <summary>提供シーン内の公開 ID。</summary>
        public string ExportId { get; }

        /// <summary>公開した契約型の完全名。</summary>
        public string Contract { get; }

        /// <summary>提供シーンを必須依存に追加するシーンのキー。</summary>
        public IReadOnlyList<SceneKey> RequiredBy { get; }

        /// <summary>サービスと利用シーンの対応を作成する。</summary>
        /// <param name="name">検索用の名前。</param>
        /// <param name="provider">サービスを提供するシーン。</param>
        /// <param name="exportId">提供元で登録した公開 ID。</param>
        /// <param name="contract">公開型の完全名。</param>
        /// <param name="requiredBy">サービスを必須とするシーン。</param>
        public SceneService(string name, SceneKey provider, string exportId, string contract, params SceneKey[] requiredBy)
        {
            if (string.IsNullOrWhiteSpace(name) || provider == default || string.IsNullOrWhiteSpace(exportId) ||
                string.IsNullOrWhiteSpace(contract) || requiredBy == null || requiredBy.Any(key => key == default))
                throw new ArgumentException("USG007 Invalid service declaration: " + name);
            Name = name;
            Provider = provider;
            ExportId = exportId;
            Contract = contract;
            RequiredBy = Array.AsReadOnly(requiredBy.Distinct().OrderBy(k => k).ToArray());
        }

        /// <summary>指定した契約型が一致することを確認して型付き参照を作成する。</summary>
        /// <typeparam name="T">提供元が公開した契約型。</typeparam>
        /// <returns>提供シーンと公開 ID を保持する型付き参照。作成時点ではロードしない。</returns>
        /// <exception cref="ArgumentException">型の完全名が契約と異なる場合。</exception>
        public SceneRef<T> Reference<T>() where T : class => typeof(T).FullName == Contract ?
            new SceneRef<T>(Provider, ExportId) : throw new ArgumentException("USG007 Wrong contract: " + Name);
    }

    public sealed partial class SceneCatalog
    {
        /// <summary>サービス名を公開契約に対応付ける索引。</summary>
        private readonly Dictionary<string, SceneService> _services = new(StringComparer.Ordinal);

        /// <summary>提供元のシーンごとに必須公開を検査するための契約一覧。</summary>
        private readonly Dictionary<SceneKey, List<SceneService>> _provided = new();

        /// <summary>このカタログに登録された共有サービスの定義。</summary>
        public IReadOnlyList<SceneService> Services { get; private set; } = Array.Empty<SceneService>();

        /// <summary>名前でサービスの提供元と契約を取得する。</summary>
        /// <param name="id">登録したサービス名。</param>
        /// <returns>登録された提供シーンと公開値の契約を表す定義。</returns>
        /// <exception cref="ArgumentException">サービスが未登録の場合。</exception>
        public SceneService Service(string id) => _services.TryGetValue(id, out var service) ? service :
            throw new ArgumentException("USG007 Unknown service: " + id);

        /// <summary>起動したシーンが提供する必要のあるサービスの一覧を取得する。</summary>
        internal IReadOnlyList<SceneService> ProvidedBy(SceneKey key) => _provided.TryGetValue(key, out var list)
            ? list : Array.Empty<SceneService>();

        /// <summary>必須サービスの提供元を依存に加える。明示された辺の重複は通常の検証で検出できるよう残す。</summary>
        private void ResolveServices(IEnumerable<SceneService> services)
        {
            var providers = new Dictionary<SceneKey, HashSet<SceneKey>>();
            foreach (var service in services)
            {
                if (service == null || !Contains(service.Provider) || !_services.TryAdd(service.Name, service))
                    throw new ArgumentException("USG007 Missing or ambiguous service provider: " + service?.Name);
                if (!_provided.TryGetValue(service.Provider, out var list))
                    _provided.Add(service.Provider, list = new List<SceneService>());
                if (list.Any(s => s.ExportId == service.ExportId && s.Contract != service.Contract))
                    throw new ArgumentException("USG007 Conflicting export contract: " + service.Name);
                list.Add(service);
                foreach (var key in service.RequiredBy)
                {
                    if (!Contains(key)) throw new ArgumentException("USG003 Unknown service consumer: " + key);
                    if (!providers.TryGetValue(key, out var required)) providers.Add(key, required = new HashSet<SceneKey>());
                    required.Add(service.Provider);
                }
            }
            Services = Array.AsReadOnly(_services.Values.OrderBy(s => s.Name, StringComparer.Ordinal).ToArray());
            foreach (var pair in providers)
            {
                var item = _items[pair.Key];
                var merged = item.Requires.Concat(pair.Value.Except(item.Requires)).ToArray();
                _items[item.Key] = item.WithRequires(merged);
            }
        }
    }
}
