using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine.SceneManagement;

namespace USceneGraph.Unity.Editor
{
    internal enum Relation { Dependency, Preload, Serialized, Read, Observe, Lease }

    internal sealed class GraphEdge
    {
        internal GraphNode From;
        internal GraphNode To;
        internal Relation Kind;
        internal SceneDemand Demand;
        internal bool Pending;
        internal bool Invalid;
        internal bool Unverified;
        internal string Service;
        internal string ExportId;
        internal string Contract;
        internal SceneLocation Location;

        internal bool IsReference => Kind == Relation.Serialized || Kind == Relation.Observe || Kind == Relation.Read;
        internal bool IsDirectRun => Kind == Relation.Lease && !Pending && Demand.Mode == SceneMode.Run;
        internal string Label => Demand != null ? (Pending ? "予約 " : "") + Demand.Mode :
            Kind == Relation.Dependency ? (string.IsNullOrEmpty(Service) ? "必須" : "必須　" + Service) : Kind == Relation.Preload ? "先読み" : Kind == Relation.Observe ? "監視  " + ExportId : ExportId;
    }

    internal sealed class GraphNode
    {
        internal string Key;
        internal string Path;
        internal long? ScopeId;
        internal bool Missing;
        internal IndexedScene Index;
        internal SceneCatalogAsset.NodeLayout Layout;
        internal bool DebugOnly;
        internal string AddressableGuid;
        internal SceneDelivery.Info Delivery;
        internal bool Addressable => !string.IsNullOrEmpty(AddressableGuid);
        internal int EstimatedMiB;
        internal int Priority;
        internal SceneSnapshot State;
        internal readonly List<GraphEdge> Incoming = new();
        internal readonly List<GraphEdge> Outgoing = new();
        internal readonly List<string> Problems = new();
        internal readonly List<SceneExportInfo> Exports = new();
        internal string Id => ScopeId.HasValue ? "scope/" + ScopeId : "scene/" + Key;
        internal bool IsScope => ScopeId.HasValue;
        internal bool IsProblem => Problems.Count != 0 || State?.IsIsolated == true;
        internal bool IsPresent => State != null && (State.Phase != ScenePhase.Absent || State.Pending.Count > 0);

        private List<RetentionReason> _reasons;
        internal IReadOnlyList<RetentionReason> Reasons => _reasons ??= Retention.Explain(this);

        // Use the same snapshot as the inspector. Observers and static dependencies
        // never count as live demands. Group duplicate requests only in this summary.
        private string _holdings;
        internal string Holdings => _holdings ??= DescribeHoldings();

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

    // This projection is deliberately non-authoritative. Never infer a lease from a reference or history.
    internal sealed class GraphDocument
    {
        internal readonly Dictionary<string, GraphNode> Scenes = new(StringComparer.Ordinal);
        internal readonly Dictionary<long, GraphNode> Scopes = new();
        internal readonly List<GraphEdge> Edges = new();
        internal readonly List<string> Issues = new();
        private readonly HashSet<string> _issueSet = new(StringComparer.Ordinal);
        private SceneCatalogAsset _source;
        private int _revision;
        internal bool IsCurrentCatalog => _source && UnityEditor.EditorUtility.GetDirtyCount(_source) == _revision;
        internal SceneRuntimeSnapshot Sample { get; private set; }
        internal SceneCatalog Catalog { get; private set; }
        internal GraphEdge LatestRun => Edges.Where(e => e.IsDirectRun)
            .OrderByDescending(e => e.Demand.LeaseId).FirstOrDefault();
        internal IEnumerable<GraphNode> Nodes => Scopes.Values.Concat(Scenes.Values);
        internal GraphNode Find(string id)
        {
            if (id == null) return null;
            if (id.StartsWith("scene/", StringComparison.Ordinal))
                return Scenes.TryGetValue(id.Substring(6), out var node) ? node : null;
            return id.StartsWith("scope/", StringComparison.Ordinal) && long.TryParse(id.Substring(6), out long key) &&
                Scopes.TryGetValue(key, out var scope) ? scope : null;
        }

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

        private GraphNode Scope(long id, string path)
        {
            if (Scopes.TryGetValue(id, out var node)) return node;
            node = new GraphNode { Key = path.Substring(path.LastIndexOf('/') + 1), Path = path, ScopeId = id };
            Scopes.Add(id, node);
            return node;
        }

        private GraphEdge Connect(GraphNode from, GraphNode to, Relation kind)
        {
            var edge = new GraphEdge { From = from, To = to, Kind = kind };
            Edges.Add(edge);
            from.Outgoing.Add(edge);
            to.Incoming.Add(edge);
            return edge;
        }

        private void Problem(GraphNode node, string message)
        {
            if (node != null && !node.Problems.Contains(message)) node.Problems.Add(message);
            if (_issueSet.Add(message)) Issues.Add(message);
        }

        internal static GraphDocument Authoring(SceneCatalogAsset asset, IReadOnlyDictionary<string, IndexedScene> index, bool includeDebug = true)
        {
            var doc = new GraphDocument();
            if (!asset) return doc;
            doc._source = asset;
            doc._revision = UnityEditor.EditorUtility.GetDirtyCount(asset);
            var entries = asset.scenes ?? Array.Empty<SceneCatalogAsset.Entry>();
            for (int i = 0; i < entries.Length; i++)
            {
                var entry = entries[i];
                if (entry == null || string.IsNullOrWhiteSpace(entry.key))
                {
                    doc.Problem(null, $"USG009  scenes[{i}] のキーが空です");
                    continue;
                }
                if (!includeDebug && entry.debugOnly) continue;
                var node = doc.Scene(entry.key);
                if (!node.Missing)
                {
                    doc.Problem(node, "USG009  キーの重複  " + entry.key);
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
                    doc.Connect(node, doc.Scene(target), Relation.Preload);
                var buildIndex = node.Path.Length > 0 ? SceneUtility.GetBuildIndexByScenePath(node.Path) : -1;
                node.Delivery = SceneDelivery.Find(node.Path);
                if (node.Addressable)
                {
                    var issue = SceneDelivery.Check(node.Delivery, node.Path, node.AddressableGuid);
                    if (issue != null) doc.Problem(node, $"{node.Key}  {issue}  {node.Path}");
                }
                else if (node.Delivery.Included)
                {
                    string issue = entry.debugOnly ? "デバッグ用シーンが Addressables のビルド対象です。" :
                        buildIndex >= 0 ? "Scene List と Addressables への二重登録です。" :
                        "グループに登録済みです。Addressables を有効にしてください。";
                    doc.Problem(node, $"{node.Key}  {issue}  {node.Path}");
                }
                else if ((buildIndex < 0 || SceneUtility.GetScenePathByBuildIndex(buildIndex) != node.Path) &&
                    !(entry.debugOnly && UnitySceneLoader.IsEditorScene(node.Path)))
                    doc.Problem(node, $"{node.Key}  Scene List に未登録  {node.Path}");
                foreach (var key in entry.requires ?? Array.Empty<string>())
                    doc.Connect(node, doc.Scene(key), Relation.Dependency);
            }

            foreach (var service in asset.services)
                foreach (var consumer in service.requiredBy)
                    if (!string.IsNullOrWhiteSpace(consumer) && !string.IsNullOrWhiteSpace(service.provider) &&
                        (includeDebug || doc.Scenes.ContainsKey(consumer)))
                        doc.ServiceLink(consumer, service.provider, service.name);
            try { doc.Catalog = asset.Build(includeDebug); }
            catch (SceneCatalogException error)
            {
                foreach (var issue in error.Issues)
                {
                    var message = issue.ToString();
                    doc.Problem(null, message);
                    GraphNode last = null;
                    foreach (var key in issue.Path)
                    {
                        var node = doc.Scene(key.Value);
                        doc.Problem(node, message);
                        if (last != null)
                            foreach (var edge in last.Outgoing.Where(e => e.To == node)) edge.Invalid = true;
                        last = node;
                    }
                }
            }
            catch (ArgumentException error) { doc.Problem(null, "USG009  " + error.Message); }

            doc.AttachIndex(index);
            return doc;
        }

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

        private void ServiceLink(string from, string provider, string service)
        {
            var source = Scene(from);
            var target = Scene(provider);
            var edge = source.Outgoing.FirstOrDefault(e => e.To == target && e.Kind == Relation.Dependency)
                ?? Connect(source, target, Relation.Dependency);
            edge.Service = string.IsNullOrEmpty(edge.Service) ? service : edge.Service + ", " + service;
        }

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
