using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace USceneGraph
{
    /// <summary>A read from a specific activation, or a non-owning subscription from a scope.</summary>
    public sealed class SceneReferenceInfo
    {
        internal SceneReferenceInfo(SceneKey target, string id, Type contract, SceneInstanceId? source, SceneScope? scope)
        {
            Target = target;
            ExportId = id;
            Contract = contract;
            Source = source;
            ScopeId = scope?.ScopeId;
            OwnerPath = scope?.Path;
        }

        public SceneKey Target { get; }
        public string ExportId { get; }
        public Type Contract { get; }
        public SceneInstanceId? Source { get; }
        public long? ScopeId { get; }
        public string? OwnerPath { get; }
    }

    public sealed class SceneExportInfo
    {
        internal SceneExportInfo(SceneExport export)
        {
            InstanceId = export.Activation.InstanceId;
            ExportId = export.Id;
            Contract = export.Contract;
            Required = export.Required;
        }

        public SceneInstanceId InstanceId { get; }
        public string ExportId { get; }
        public Type Contract { get; }
        public bool Required { get; }
    }

    /// <summary>A coherent diagnostic read. No leases, live handles, or exported values are transferred.</summary>
    public sealed class SceneRuntimeSnapshot
    {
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

        public Guid RuntimeId { get; }
        public long Revision { get; }
        public SceneCatalog Catalog { get; }
        public ScenePreloadLimits PreloadLimits { get; }
        public IReadOnlyDictionary<SceneKey, SceneSnapshot> Scenes { get; }
        public IReadOnlyList<SceneReferenceInfo> References { get; }
        public IReadOnlyList<SceneExportInfo> Exports { get; }
        public IReadOnlyList<SceneEvent> History { get; }
    }

    public sealed partial class SceneRuntime
    {
        private readonly SceneCatalog _catalog;
        private readonly bool _trackDependencyReads;
        private long _revision;

        /// <summary>True only once shutdown and any outstanding recovery have finished.</summary>
        public bool IsRetired
        {
            get { lock (_gate) return Root.Closed && _operations == 0 && _blocked.Count == 0; }
        }

        /// <summary>
        /// Sample under one lock without probing exported objects. Pass the previous result to
        /// reuse it while nothing changes. OperationElapsed is measured at capture time.
        /// </summary>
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
                    scenes.Add(key, Explain(key));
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
