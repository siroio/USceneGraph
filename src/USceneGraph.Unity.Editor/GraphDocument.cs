using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine.SceneManagement;

namespace USceneGraph.Unity.Editor
{
    /// <summary>グラフ上の接続の種類。宣言された関係と実行時の保持を区別する。</summary>
    internal enum Relation
    {
        /// <summary>利用するシーンやサービスを成立させる必須の依存。</summary>
        Dependency,

        /// <summary>カタログが先読みの候補に指定したシーンへの接続。</summary>
        Preload,

        /// <summary>保存したコンポーネントのフィールドから公開先への参照。</summary>
        Serialized,

        /// <summary>実行中のシーンが別のシーンの公開値を参照する関係。</summary>
        Read,

        /// <summary>スコープから公開先を監視する関係。監視だけでは保持を増やさない。</summary>
        Observe,

        /// <summary>スコープが発行した保持要求。取得待ちと取得済みを区別する。</summary>
        Lease
    }

    /// <summary>グラフ上の一つの関係。端点が同じでも別の要求やフィールドは別々に残す。</summary>
    internal sealed class GraphEdge
    {
        /// <summary>関係を宣言または要求したノード。</summary>
        internal GraphNode From;

        /// <summary>参照、保持、先読みなどの対象となるノード。</summary>
        internal GraphNode To;

        /// <summary>表示の絞り込みと端子の説明に使う関係の種類。</summary>
        internal Relation Kind;

        /// <summary>実行中の要求があるときだけ付く保持理由と要求番号。</summary>
        internal SceneDemand Demand;

        /// <summary>保持を要求済みで、まだ取得が完了していないか。</summary>
        internal bool Pending;

        /// <summary>検査で問題のある経路または参照と判定されたか。</summary>
        internal bool Invalid;

        /// <summary>参照先の宣言をまだ検査できていないか。</summary>
        internal bool Unverified;

        /// <summary>この依存を通して利用するサービスの名前。</summary>
        internal string Service;

        /// <summary>参照先で指定された公開 ID。</summary>
        internal string ExportId;

        /// <summary>公開値に求める型の名前。</summary>
        internal string Contract;

        /// <summary>参照元のシーンとフィールドを Editor で特定するための情報。</summary>
        internal SceneLocation Location;

        /// <summary>フィールド参照、読み取り、監視のように所有権を伴わない関係か。</summary>
        internal bool IsReference => Kind == Relation.Serialized || Kind == Relation.Observe || Kind == Relation.Read;

        /// <summary>スコープが直接取得済みの実行用の保持か。</summary>
        internal bool IsDirectRun => Kind == Relation.Lease && !Pending && Demand.Mode == SceneMode.Run;

        /// <summary>関係の種類、予約状態、利用するサービスを端子用の短い表記にする。</summary>
        internal string Label => Demand != null
            ? (Pending ? "予約 " : "") + Demand.Mode
            : Kind switch
            {
                Relation.Dependency => string.IsNullOrEmpty(Service) ? "必須" : "必須　" + Service,
                Relation.Preload => "先読み",
                Relation.Observe => "監視  " + ExportId,
                _ => ExportId
            };
    }

    /// <summary>シーンまたは保持元スコープについて、グラフと詳細欄が共有する一時点の情報。</summary>
    internal sealed class GraphNode
    {
        /// <summary>グラフで表示するシーンまたは保持元の名前。</summary>
        internal string Key;

        /// <summary>シーンのアセットパス、またはスコープ階層のパス。</summary>
        internal string Path;

        /// <summary>同じ名前の保持元も区別できる実行時の番号。シーンでは空。</summary>
        internal long? ScopeId;

        /// <summary>接続先のキーが宣言されているのに本体の定義が見つからないか。</summary>
        internal bool Missing;

        /// <summary>保存済みまたはロード中のシーンから検査した参照と公開宣言。</summary>
        internal IndexedScene Index;

        /// <summary>カタログに保存された位置と所属グループ。</summary>
        internal SceneCatalogAsset.NodeLayout Layout;

        /// <summary>デバッグ用のビルドでのみ利用するシーンか。</summary>
        internal bool DebugOnly;

        /// <summary>配信対象を特定するアセットの GUID。</summary>
        internal string AddressableGuid;

        /// <summary>現在の配信設定から取得したグループとアドレス。</summary>
        internal SceneDelivery.Info Delivery;

        /// <summary>カタログが Addressables による読み込みを指定しているか。</summary>
        internal bool Addressable => !string.IsNullOrEmpty(AddressableGuid);

        /// <summary>シーンの推定常駐量。単位は MiB。</summary>
        internal int EstimatedMiB;

        /// <summary>先読み候補としての優先度。</summary>
        internal int Priority;

        /// <summary>同じ取得時点のシーンの実行状態。編集時は空。</summary>
        internal SceneSnapshot State;

        /// <summary>このノードを参照または保持する側からの接続。</summary>
        internal readonly List<GraphEdge> Incoming = new();

        /// <summary>このノードから必要な相手へ向かう接続。</summary>
        internal readonly List<GraphEdge> Outgoing = new();

        /// <summary>このノードに関係する重複のない診断メッセージ。</summary>
        internal readonly List<string> Problems = new();

        /// <summary>実行時にこのシーンが提供している公開値の情報。</summary>
        internal readonly List<SceneExportInfo> Exports = new();

        /// <summary>シーンキーとスコープ番号を混同せずに選択を復元する識別子。</summary>
        internal string Id => ScopeId.HasValue ? "scope/" + ScopeId : "scene/" + Key;

        /// <summary>保持元スコープを表すノードか。</summary>
        internal bool IsScope => ScopeId.HasValue;

        /// <summary>検査の指摘があるか、ランタイムがシーンを隔離しているか。</summary>
        internal bool IsProblem => Problems.Count != 0 || State?.IsIsolated == true;

        /// <summary>シーンの実体、進行中の処理、取得待ちのいずれかがあるか。</summary>
        internal bool IsPresent => State != null && (State.Phase != ScenePhase.Absent || State.Pending.Count > 0);

        /// <summary>一度調べた保持経路をこのノードの存続中だけ再利用するための記録。</summary>
        private List<RetentionReason> _reasons;

        /// <summary>保持元からこのノードまでの経路を最初に必要になった時点で計算する。</summary>
        internal IReadOnlyList<RetentionReason> Reasons => _reasons ??= Retention.Explain(this);

        /// <summary>検索と一覧で共有する保持関係の要約。</summary>
        private string _holdings;

        /// <summary>このノードに関係する実際の要求を方向付きで表示する。</summary>
        internal string Holdings => _holdings ??= DescribeHoldings();

        /// <summary>実際の要求を相手と予約状態でまとめて件数を表示する。静的依存と監視は数えない。</summary>
        private string DescribeHoldings()
        {
            var links = (IsScope ? Outgoing : Incoming).Where(e => e.Demand != null);
            var names = links.GroupBy(e => (Peer: IsScope ? e.To : e.From, e.Pending))
                .Select(group =>
                {
                    var peer = group.Key.Peer;
                    string name = peer.IsScope ? $"{peer.Path} #{peer.ScopeId}" : peer.Key;
                    if (group.Key.Pending) name += " (予約)";
                    if (group.Count() > 1) name += $" ×{group.Count()}";
                    return name;
                });
            var peers = string.Join(", ", names);
            return peers.Length == 0 ? "" : (IsScope ? "→ " : "← ") + peers;
        }

        /// <summary>シーン名やパスだけでなく、グループ、公開先、保持元を含めて検索する。</summary>
        internal bool Matches(string query)
        {
            bool Contains(string text) => text?.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
            return string.IsNullOrEmpty(query) || Contains(Key) || Contains(Path) || Contains(Layout.group) ||
                Contains(AddressableGuid) || Contains(Delivery.Group) || Contains(Delivery.Address) ||
                IsScope && Contains("#" + ScopeId) || (IsScope || State != null) && Contains(Holdings) ||
                Incoming.Concat(Outgoing).Any(e => Contains(e.Demand?.Reason) || Contains(e.ExportId) ||
                    e.Location != null && (Contains(e.Location.ObjectPath) || Contains(e.Location.Component) ||
                        Contains(e.Location.Field) || query.IndexOf('.') >= 0 && Contains(e.Location.Component + "." + e.Location.Field))) ||
                Exports.Any(e => Contains(e.ExportId)) || Index?.Exports.Exists(e => Contains(e.Id)) == true ||
                Problems.Any(Contains);
        }
    }

    /// <summary>カタログまたは一回の診断結果から作る閲覧用のグラフ。参照や遷移履歴から所有権を推測しない。</summary>
    internal sealed class GraphDocument
    {
        /// <summary>参照先が未登録のものも含めたシーンキー別のノード。</summary>
        internal readonly Dictionary<string, GraphNode> Scenes = new(StringComparer.Ordinal);

        /// <summary>実行時のスコープ番号で区別する保持元ノード。</summary>
        internal readonly Dictionary<long, GraphNode> Scopes = new();

        /// <summary>表示上の集約や絞り込みを行う前の全接続。</summary>
        internal readonly List<GraphEdge> Edges = new();

        /// <summary>同じ内容を一度だけ含むグラフ全体の診断一覧。</summary>
        internal readonly List<string> Issues = new();

        /// <summary>診断の追加順を保ったまま重複を検出する集合。</summary>
        private readonly HashSet<string> _issueSet = new(StringComparer.Ordinal);

        /// <summary>この編集用グラフの元になったカタログ。</summary>
        private SceneCatalogAsset _source;

        /// <summary>グラフ作成時に Unity が付けていた変更回数。</summary>
        private int _revision;

        /// <summary>グラフ作成後に元のカタログが編集されていないか。</summary>
        internal bool IsCurrentCatalog => _source && UnityEditor.EditorUtility.GetDirtyCount(_source) == _revision;

        /// <summary>表示中の全ノードと保持経路の根拠になる同一時点の診断結果。</summary>
        internal SceneRuntimeSnapshot Sample { get; private set; }

        /// <summary>検証に成功したカタログ、または実行中のカタログ。</summary>
        internal SceneCatalog Catalog { get; private set; }

        /// <summary>直近に直接取得された実行用の保持を追跡表示の候補にする。</summary>
        internal GraphEdge LatestRun => Edges.Where(e => e.IsDirectRun)
            .OrderByDescending(e => e.Demand.LeaseId).FirstOrDefault();

        /// <summary>スコープとシーンを表示制限の適用前に列挙する。</summary>
        internal IEnumerable<GraphNode> Nodes => Scopes.Values.Concat(Scenes.Values);

        /// <summary>選択の保存に使った識別子から現在のグラフのノードを探す。</summary>
        internal GraphNode Find(string id)
        {
            if (id == null) return null;
            if (id.StartsWith("scene/", StringComparison.Ordinal))
                return Scenes.TryGetValue(id.Substring(6), out var node) ? node : null;
            return id.StartsWith("scope/", StringComparison.Ordinal) && long.TryParse(id.Substring(6), out long key) &&
                Scopes.TryGetValue(key, out var scope) ? scope : null;
        }

        /// <summary>同じキーに同じノードを返し、未定義の参照先も表示できるようにする。</summary>
        private GraphNode Scene(string key)
        {
            key = string.IsNullOrWhiteSpace(key) ? "(missing key)" : key;
            if (!Scenes.TryGetValue(key, out var node))
            {
                node = new GraphNode { Key = key, Path = "", Missing = true };
                Scenes.Add(key, node);
            }
            return node;
        }

        /// <summary>実行時のスコープ番号に対応する保持元ノードを一つだけ作る。</summary>
        private GraphNode Scope(long id, string path)
        {
            if (Scopes.TryGetValue(id, out var node)) return node;
            node = new GraphNode { Key = path.Substring(path.LastIndexOf('/') + 1), Path = path, ScopeId = id };
            Scopes.Add(id, node);
            return node;
        }

        /// <summary>グラフ全体と両端の入出力一覧に同じ接続を登録する。</summary>
        private GraphEdge Connect(GraphNode from, GraphNode to, Relation kind)
        {
            var edge = new GraphEdge { From = from, To = to, Kind = kind };
            Edges.Add(edge);
            from.Outgoing.Add(edge);
            to.Incoming.Add(edge);
            return edge;
        }

        /// <summary>グラフ全体と該当するノードに重複を除いて指摘を追加する。</summary>
        private void Problem(GraphNode node, string message)
        {
            if (node != null && !node.Problems.Contains(message)) node.Problems.Add(message);
            if (_issueSet.Add(message)) Issues.Add(message);
        }

        /// <summary>カタログ、配信設定、シーンの検査結果を編集用のグラフにまとめる。</summary>
        internal static GraphDocument Authoring(SceneCatalogAsset asset, IReadOnlyDictionary<string, IndexedScene> index, bool includeDebug = true)
        {
            var doc = new GraphDocument();
            if (!asset) return doc;
            doc._source = asset;
            doc._revision = UnityEditor.EditorUtility.GetDirtyCount(asset);
            doc.AddScenes(asset, includeDebug);
            doc.AddServices(asset, includeDebug);
            doc.ValidateCatalog(asset, includeDebug);
            doc.AttachIndex(index);
            return doc;
        }

        /// <summary>カタログ順にシーンを登録する。先に別のシーンから参照されたキーは同じノードに定義を補う。</summary>
        private void AddScenes(SceneCatalogAsset asset, bool includeDebug)
        {
            var entries = asset.scenes ?? Array.Empty<SceneCatalogAsset.Entry>();
            for (int i = 0; i < entries.Length; i++)
            {
                var entry = entries[i];
                if (entry == null || string.IsNullOrWhiteSpace(entry.key))
                {
                    Problem(null, $"USG009  scenes[{i}] のキーが空です");
                    continue;
                }
                if (!includeDebug && entry.debugOnly) continue;
                var node = Scene(entry.key);
                if (!node.Missing)
                {
                    Problem(node, "USG009  キーの重複  " + entry.key);
                    continue;
                }
                node.Missing = false;
                node.Path = entry.assetPath ?? "";
                node.Layout = entry.layout;
                node.DebugOnly = entry.debugOnly;
                node.AddressableGuid = entry.addressableGuid;
                node.EstimatedMiB = entry.estimatedMiB;
                node.Priority = entry.preloadPriority;
                foreach (var target in entry.preloadTargets ?? Array.Empty<string>())
                    Connect(node, Scene(target), Relation.Preload);
                CheckDelivery(node);
                foreach (var key in entry.requires ?? Array.Empty<string>())
                    Connect(node, Scene(key), Relation.Dependency);
            }
        }

        /// <summary>Scene List と Addressables への二重登録、未登録、デバッグ用シーンの混入を記録する。</summary>
        private void CheckDelivery(GraphNode node)
        {
            var buildIndex = node.Path.Length > 0 ? SceneUtility.GetBuildIndexByScenePath(node.Path) : -1;
            node.Delivery = SceneDelivery.Find(node.Path);
            if (node.Addressable)
            {
                var issue = SceneDelivery.Check(node.Delivery, node.Path, node.AddressableGuid);
                if (issue != null) Problem(node, $"{node.Key}  {issue}  {node.Path}");
            }
            else if (node.Delivery.Included)
            {
                string issue = node.DebugOnly ? "デバッグ用シーンが Addressables のビルド対象です。" :
                    buildIndex >= 0 ? "Scene List と Addressables への二重登録です。" :
                    "グループに登録済みです。Addressables を有効にしてください。";
                Problem(node, $"{node.Key}  {issue}  {node.Path}");
            }
            else if ((buildIndex < 0 || SceneUtility.GetScenePathByBuildIndex(buildIndex) != node.Path) &&
                !(node.DebugOnly && UnitySceneLoader.IsEditorScene(node.Path)))
            {
                Problem(node, $"{node.Key}  Scene List に未登録  {node.Path}");
            }
        }

        /// <summary>サービス名を経由する依存を、利用側から提供側への接続として追加する。</summary>
        private void AddServices(SceneCatalogAsset asset, bool includeDebug)
        {
            foreach (var service in asset.services)
            {
                if (string.IsNullOrWhiteSpace(service.provider)) continue;
                foreach (var consumer in service.requiredBy)
                {
                    if (string.IsNullOrWhiteSpace(consumer)) continue;
                    if (includeDebug || Scenes.ContainsKey(consumer))
                        ServiceLink(consumer, service.provider, service.name);
                }
            }
        }

        /// <summary>実行時と同じ検証を使い、構築できないカタログも問題の位置を確認できる状態で残す。</summary>
        private void ValidateCatalog(SceneCatalogAsset asset, bool includeDebug)
        {
            try
            {
                Catalog = asset.Build(includeDebug);
            }
            catch (SceneCatalogException error)
            {
                foreach (var issue in error.Issues) MarkIssuePath(issue);
            }
            catch (ArgumentException error)
            {
                Problem(null, "USG009  " + error.Message);
            }
        }

        /// <summary>検証結果の経路上にあるシーンと、隣り合うシーンを結ぶ辺に問題を紐付ける。</summary>
        private void MarkIssuePath(SceneCatalogIssue issue)
        {
            var message = issue.ToString();
            Problem(null, message);
            GraphNode previous = null;
            foreach (var key in issue.Path)
            {
                var node = Scene(key.Value);
                Problem(node, message);
                if (previous != null)
                {
                    foreach (var edge in previous.Outgoing.Where(edge => edge.To == node))
                        edge.Invalid = true;
                }
                previous = node;
            }
        }

        /// <summary>同じ診断結果から宣言、実際の保持、監視と公開値を別々の関係として構築する。</summary>
        internal static GraphDocument Live(SceneRuntimeSnapshot sample, IReadOnlyDictionary<string, IndexedScene> index)
        {
            var doc = new GraphDocument { Sample = sample, Catalog = sample.Catalog };
            foreach (var key in sample.Catalog.LoadOrder)
            {
                var definition = sample.Catalog[key];
                var node = doc.Scene(key.Value);
                node.Missing = false;
                node.Path = definition.AssetId;
                node.State = sample.Scenes[key];
                node.Layout = SceneCatalogAsset.GetLayout(sample.Catalog, key);
                node.DebugOnly = SceneCatalogAsset.AllowsDebug(sample.Catalog, key);
                node.AddressableGuid = definition.LocationKey;
                node.EstimatedMiB = definition.EstimatedMiB;
                node.Priority = definition.PreloadPriority;
                foreach (var target in definition.PreloadTargets)
                    doc.Connect(node, doc.Scene(target.Value), Relation.Preload);
                foreach (var child in definition.Requires)
                    doc.Connect(node, doc.Scene(child.Value), Relation.Dependency);
            }
            foreach (var service in sample.Catalog.Services)
                foreach (var consumer in service.RequiredBy)
                    doc.ServiceLink(consumer.Value, service.Provider.Value, service.Name);
            foreach (var export in sample.Exports)
                doc.Scene(export.InstanceId.Key.Value).Exports.Add(export);

            foreach (var node in doc.Scenes.Values)
            {
                foreach (var owner in node.State.Owners) doc.AddDemand(node, owner, false);
                foreach (var request in node.State.Pending) doc.AddDemand(node, request, true);
                if (node.State.Preload?.State == ScenePreloadState.Failed)
                    doc.Problem(node, node.Key + "  先読み失敗  " + node.State.LastFailure?.InnerException?.Message);
                if (node.State.IsIsolated)
                    doc.Problem(node, node.Key + "  隔離中  " + node.State.LastFailure?.InnerException?.Message);
            }
            foreach (var usage in sample.References)
            {
                var from = usage.Source.HasValue ? doc.Scene(usage.Source.Value.Key.Value)
                    : doc.Scope(usage.ScopeId.Value, usage.OwnerPath);
                var edge = doc.Connect(from, doc.Scene(usage.Target.Value),
                    usage.Source.HasValue ? Relation.Read : Relation.Observe);
                edge.ExportId = usage.ExportId;
                edge.Contract = usage.Contract.FullName;
            }
            doc.AttachIndex(index);
            return doc;
        }

        /// <summary>同じ提供元への必須依存が既にあれば、その接続へサービス名を補う。</summary>
        private void ServiceLink(string from, string provider, string service)
        {
            var source = Scene(from);
            var target = Scene(provider);
            var edge = source.Outgoing.FirstOrDefault(e => e.To == target && e.Kind == Relation.Dependency)
                ?? Connect(source, target, Relation.Dependency);
            edge.Service = string.IsNullOrEmpty(edge.Service) ? service : edge.Service + ", " + service;
        }

        /// <summary>直接の保持と依存を通じて伝わった要求を、それぞれの発生元から結ぶ。</summary>
        private void AddDemand(GraphNode node, SceneDemand demand, bool pending)
        {
            GraphEdge edge;
            if (demand.Parent.HasValue)
            {
                var parent = Scene(demand.Parent.Value.Key.Value);
                edge = node.Incoming.First(e => e.Kind == Relation.Dependency && e.From == parent);
            }
            else edge = Connect(Scope(demand.ScopeId.Value, demand.OwnerPath), node, Relation.Lease);
            edge.Demand = demand;
            edge.Pending = pending;
        }

        /// <summary>検査済みシーンの公開 ID と型を照合し、参照元の位置と問題を記録する。</summary>
        private void AttachIndex(IReadOnlyDictionary<string, IndexedScene> index)
        {
            var known = Scenes.Values.Where(n => !n.Missing).ToArray();
            foreach (var node in known)
                if (index.TryGetValue(node.Path, out var info))
                {
                    node.Index = info;
                    foreach (var message in info.Errors) Problem(node, node.Key + "  " + message);
                }

            foreach (var node in known)
            {
                if (node.Index == null) continue;
                foreach (var link in node.Index.References)
                {
                    var target = Scene(link.Key);
                    var edge = Connect(node, target, Relation.Serialized);
                    edge.ExportId = link.Id;
                    edge.Contract = link.Contract;
                    edge.Location = link.Location;
                    string error = null;
                    var saved = target.Index?.Exports.Find(e => e.Id == link.Id);
                    var active = target.Exports.Find(e => e.ExportId == link.Id);
                    var declaredType = active?.Contract.FullName ?? saved?.Contract ??
                        Catalog?.Services.FirstOrDefault(s => s.Provider == link.Key && s.ExportId == link.Id)?.Contract;
                    if (target.Missing || string.IsNullOrWhiteSpace(link.Id)) error = "参照先が不明です";
                    else if (declaredType != null && declaredType != link.Contract)
                        error = $"型が異なります  {link.Contract} / {declaredType}";
                    else if (declaredType == null)
                    {
                        if (target.Index != null && !target.Index.HasController) error = "公開 ID がありません";
                        else edge.Unverified = true;
                    }
                    if (error == null) continue;
                    edge.Invalid = true;
                    Problem(node, $"{node.Key} → {target.Key}/{link.Id}  {error}");
                }
            }
            foreach (var node in Scenes.Values.Where(n => n.Missing))
                Problem(node, "未登録のシーン  " + node.Key);
        }
    }
}
