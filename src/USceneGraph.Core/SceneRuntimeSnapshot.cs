using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace USceneGraph
{
    /// <summary>必須依存からの読み取り、またはスコープによる所有権を伴わない監視を示す。</summary>
    public sealed class SceneReferenceInfo
    {
        /// <summary>公開元のキーと契約を、参照元の実体または監視スコープに対応付ける。</summary>
        internal SceneReferenceInfo(SceneKey target, string id, Type contract, SceneInstanceId? source, SceneScope? scope)
        {
            Target = target;
            ExportId = id;
            Contract = contract;
            Source = source;
            ScopeId = scope?.ScopeId;
            OwnerPath = scope?.Path;
        }

        /// <summary>公開元のシーンキー。</summary>
        public SceneKey Target { get; }

        /// <summary>読み取りまたは監視の対象となる公開 ID。</summary>
        public string ExportId { get; }

        /// <summary>利用者が指定した契約型。</summary>
        public Type Contract { get; }

        /// <summary>読み取り元の物理インスタンス。スコープからの監視では null。</summary>
        public SceneInstanceId? Source { get; }

        /// <summary>公開物を監視するスコープの番号。直接の依存読み取りでは null。</summary>
        public long? ScopeId { get; }

        /// <summary>監視を登録したスコープのパス。</summary>
        public string? OwnerPath { get; }
    }

    /// <summary>稼働中のシーンが公開している契約のメタデータ。公開物自体は保持しない。</summary>
    public sealed class SceneExportInfo
    {
        /// <summary>公開値そのものを保持しない形で ID、契約型、必須指定を保存する。</summary>
        internal SceneExportInfo(SceneExport export)
        {
            InstanceId = export.Activation.InstanceId;
            ExportId = export.Id;
            Contract = export.Contract;
            Required = export.Required;
        }

        /// <summary>公開元の物理シーンと世代。</summary>
        public SceneInstanceId InstanceId { get; }

        /// <summary>公開元内でオブジェクトを区別する ID。</summary>
        public string ExportId { get; }

        /// <summary>公開時に宣言した契約型。</summary>
        public Type Contract { get; }

        /// <summary>公開物の消失をシーンの障害として扱うかどうか。</summary>
        public bool Required { get; }
    }

    /// <summary>一つのリビジョンを読み取った診断結果。参照してもシーンや公開物の寿命は延びない。</summary>
    public sealed class SceneRuntimeSnapshot
    {
        /// <summary>同じ世代で採取したカタログ、所有者、参照、操作履歴をまとめる。</summary>
        internal SceneRuntimeSnapshot(Guid id, long revision, SceneCatalog catalog, ScenePreloadLimits limits,
            Dictionary<SceneKey, SceneSnapshot> scenes, List<SceneReferenceInfo> references,
            List<SceneExportInfo> exports, IReadOnlyList<SceneEvent> history)
        {
            RuntimeId = id;
            Revision = revision;
            Catalog = catalog;
            PreloadLimits = limits;
            Scenes = new ReadOnlyDictionary<SceneKey, SceneSnapshot>(scenes);
            References = references.AsReadOnly();
            Exports = exports.AsReadOnly();
            History = history;
        }

        /// <summary>診断した実行環境の識別子。</summary>
        public Guid RuntimeId { get; }

        /// <summary>状態が変化したことを検出する番号。別の RuntimeId 間では比較できない。</summary>
        public long Revision { get; }

        /// <summary>対象となるシーンと依存の定義。</summary>
        public SceneCatalog Catalog { get; }

        /// <summary>採取時にランタイムへ適用されていた先読み上限。</summary>
        public ScenePreloadLimits PreloadLimits { get; }

        /// <summary>未ロードのものも含めたキーごとの診断情報。</summary>
        public IReadOnlyDictionary<SceneKey, SceneSnapshot> Scenes { get; }

        /// <summary>記録された必須依存の読み取りと現在の監視先。</summary>
        public IReadOnlyList<SceneReferenceInfo> References { get; }

        /// <summary>稼働中のシーンで参照可能な公開物の定義。</summary>
        public IReadOnlyList<SceneExportInfo> Exports { get; }

        /// <summary>採取時点まで保存されているイベントを古い順に並べた一覧。</summary>
        public IReadOnlyList<SceneEvent> History { get; }
    }

    public sealed partial class SceneRuntime
    {
        /// <summary>ランタイムの生成時に検証したシーン定義の集合。</summary>
        private readonly SceneCatalog _catalog;

        /// <summary>診断用に実際の依存先の読み取りを記録するか。</summary>
        private readonly bool _trackDependencyReads;

        /// <summary>診断情報の更新を検出するための世代。</summary>
        private long _revision;

        /// <summary>同じ状態で個別に照会されたシーンの診断。進行中の操作は経過時間が変わるため除く。</summary>
        private readonly Dictionary<SceneKey, SceneSnapshot> _explanations = new();

        /// <summary>保持理由や参照が変わる前の診断を破棄し、次の照会で最新の状態を渡す。</summary>
        private void DiagnosticsChanged()
        {
            _revision++;
            _explanations.Clear();
        }

        /// <summary>ルートの終了後、進行中の操作と復旧待ちのシーンもなくなったかどうか。</summary>
        public bool IsRetired
        {
            get { lock (_gate) return Root.Closed && _operations == 0 && _blocked.Count == 0; }
        }

        /// <summary>シーン、参照、公開物、履歴を同じ時点で取得する。</summary>
        /// <param name="previous">前回の結果。同じランタイムでリビジョンが変わらなければ再利用する。</param>
        /// <returns>公開された実体や新しい取得を含まない診断スナップショット。</returns>
        /// <remarks>経過時間も採取時点の値。更新したい場合は前回の結果を渡さずに呼び出す。</remarks>
        public SceneRuntimeSnapshot CaptureDiagnostics(SceneRuntimeSnapshot? previous = null)
        {
            lock (_gate)
            {
                if (previous != null && previous.RuntimeId == RuntimeId && previous.Revision == _revision)
                    return previous;

                var scenes = new Dictionary<SceneKey, SceneSnapshot>(_nodes.Count);
                var references = new List<SceneReferenceInfo>();
                var exports = new List<SceneExportInfo>();
                foreach (var key in _catalog.LoadOrder)
                {
                    var node = _nodes[key];
                    SceneSnapshot? prior = null;
                    if (node.Phase == ScenePhase.Absent) previous?.Scenes.TryGetValue(key, out prior);
                    scenes.Add(key, Describe(node, prior));
                    if (node.Observers != null)
                        foreach (var observer in node.Observers)
                            references.Add(new SceneReferenceInfo(key, observer.Id, observer.Contract, null, observer.Owner));
                    var activation = node.Activation;
                    if (activation == null) continue;
                    if (activation.Reads != null)
                        foreach (var read in activation.Reads)
                            references.Add(new SceneReferenceInfo(read.Key, read.Id, read.Contract, node.Id, null));
                    if (node.Phase == ScenePhase.Active)
                        foreach (var export in activation.Exports.Values)
                            exports.Add(new SceneExportInfo(export));
                }
                return new SceneRuntimeSnapshot(RuntimeId, _revision, _catalog, _preloadLimits,
                    scenes, references, exports, History());
            }
        }
    }
}
