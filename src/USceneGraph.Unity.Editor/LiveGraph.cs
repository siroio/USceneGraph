using System;
using System.Collections.Generic;
using UnityEditor;
using USceneGraph.Navigation;
using USceneGraph.Streaming;

namespace USceneGraph.Unity.Editor
{
    /// <summary>Samples the selected runtime without acquiring or subscribing to any scenes.</summary>
    internal sealed class LiveGraph
    {
        private readonly List<UnitySceneHost> _hosts = new();
        private readonly List<Guid> _ids = new();
        private readonly SceneIndex _index = new();
        private readonly HashSet<string> _checked = new();
        private readonly Dictionary<string, IndexedScene> _declarations = new();
        private readonly Dictionary<string, SceneInstanceId> _inspected = new();
        internal IReadOnlyList<Guid> RuntimeIds => _ids;
        internal GraphDocument Document { get; private set; }
        internal NavigationSnapshot Navigation { get; private set; }
        internal WorldSnapshot World { get; private set; }
        internal double CapturedAt { get; private set; }

        internal bool Poll(Guid preferred = default, bool refresh = false)
        {
            try
            {
                UnitySceneLoader.CollectHosts(_hosts);
                bool changed = _ids.Count != _hosts.Count;
                UnitySceneHost selected = null;
                for (int i = 0; i < _hosts.Count; i++)
                {
                    var host = _hosts[i];
                    if (preferred == host.Runtime.RuntimeId || selected == null) selected = host;
                    if (!changed && _ids[i] != host.Runtime.RuntimeId) changed = true;
                }
                if (changed)
                {
                    _ids.Clear();
                    foreach (var host in _hosts) _ids.Add(host.Runtime.RuntimeId);
                }
                // A modal with no scene requirements and an observer in its grace period can
                // change state even when the scene ledger itself has no new revision.
                Navigation = selected?.Navigation?.Inspect();
                World = selected?.World?.Inspect();
                if (selected == null)
                {
                    Document = null;
                    _declarations.Clear();
                    _inspected.Clear();
                    return changed;
                }

                var previous = Document?.Sample;
                var sample = selected.Runtime.CaptureDiagnostics(refresh ? null : previous);
                if (ReferenceEquals(sample, previous)) return changed;
                if (previous?.RuntimeId != sample.RuntimeId || refresh)
                {
                    _declarations.Clear();
                    _inspected.Clear();
                    _checked.Clear();
                }

                foreach (var key in sample.Catalog.LoadOrder)
                {
                    var path = sample.Catalog[key].AssetId;
                    var state = sample.Scenes[key];
                    if (state.Phase is ScenePhase.Absent or ScenePhase.Loading or ScenePhase.Unloading)
                    {
                        if (_inspected.Remove(path)) _checked.Remove(path);
                        if (_checked.Add(path))
                        {
                            var saved = _index.Cached(path);
                            if (saved != null && saved.Fingerprint == AssetDatabase.GetAssetDependencyHash(path).ToString())
                                _declarations[path] = saved;
                            else _declarations.Remove(path);
                        }
                        continue;
                    }
                    if (_inspected.TryGetValue(path, out var id) && id == state.InstanceId) continue;
                    if (!selected.TryGetScene(state.InstanceId, out var scene)) continue;
                    _inspected[path] = state.InstanceId;
                    try { _declarations[path] = SceneIndex.Inspect(scene, path, false); }
                    catch (Exception error)
                    {
                        _declarations[path] = new IndexedScene { Path = path, Errors = { "検査失敗  " + error.Message } };
                    }
                    _declarations[path].Instance = true;
                }
                Document = GraphDocument.Live(sample, _declarations);
                CapturedAt = EditorApplication.timeSinceStartup;
                return true;
            }
            finally { _hosts.Clear(); }
        }
    }
}
