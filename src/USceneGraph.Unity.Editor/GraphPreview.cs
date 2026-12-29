using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace USceneGraph.Unity.Editor
{
    // Explicit, window-owned test session. LiveGraph stays a non-owning observer.
    internal sealed class GraphPreview
    {
        private UnitySceneHost _host;
        private SceneScope _run;
        private SceneScope _hold;
        private SceneLease _current;
        private readonly Dictionary<string, SceneLease> _pins = new();
        // The runtime owns its child scopes. A window must not keep a retired game alive.
        private readonly Dictionary<(Guid Host, string Scene), WeakReference<SceneScope>> _debug = new();

        internal void ForgetRetiredHosts()
        {
            if (_debug.Count == 0) return;
            foreach (var key in new List<(Guid Host, string Scene)>(_debug.Keys))
                if (!_debug[key].TryGetTarget(out var scope) || !scope.IsOpen)
                    _debug.Remove(key);
        }

        internal bool Debugging(Guid id, string key) => _debug.TryGetValue((id, key), out var weak) &&
            weak.TryGetTarget(out var scope) && scope.IsOpen;

        internal async Task ToggleDebugAsync(Guid id, string key)
        {
            var row = (id, key);
            if (_debug.Remove(row, out var saved) && saved.TryGetTarget(out var existing))
            {
                await existing.DisposeAsync();
                return;
            }
            var hosts = new List<UnitySceneHost>();
            UnitySceneLoader.CollectHosts(hosts);
            var host = hosts.Find(h => h.Runtime.RuntimeId == id);
            if (!Application.isPlaying || host == null || !SceneCatalogAsset.AllowsDebug(host.Runtime.Catalog, key))
                throw new InvalidOperationException("対象ホストにデバッグ専用シーンがありません。");
            var scope = host.Runtime.Root.CreateChild("EditorDebug");
            var record = new WeakReference<SceneScope>(scope);
            _debug.Add(row, record);
            try
            {
                var lease = await scope.AcquireAsync(key, SceneMode.Run, "Scene Graph デバッグ");
                if (!lease.IsValid) throw new OperationCanceledException();
            }
            catch
            {
                if (_debug.TryGetValue(row, out var current) && current == record) _debug.Remove(row);
                await scope.DisposeAsync();
                throw;
            }
        }

        internal SceneRuntime Runtime => _host?.Runtime;
        internal string Current => _current?.IsValid == true ? _current.InstanceId.Key.Value : null;
        internal bool Pinned(string key) => _pins.TryGetValue(key, out var pin) && pin.IsValid;

        internal async Task StartAsync(SceneCatalogAsset asset, string key)
        {
            if (!Application.isPlaying || !asset) throw new InvalidOperationException("再生中のカタログが必要です。");
            var hosts = new List<UnitySceneHost>();
            UnitySceneLoader.CollectHosts(hosts);
            if (hosts.Count != 0 || _host != null)
                throw new InvalidOperationException("既存のホストを検出しました。テスト起動を中止し、観察だけを行います。");
            _host = new UnitySceneHost(asset.Build());
            _run = Runtime.Root.CreateChild("Preview");
            _hold = Runtime.Root.CreateChild("Pin");
            try { await SwitchAsync(key); }
            catch
            {
                await StopAsync();
                throw;
            }
        }

        internal async Task SwitchAsync(string key)
        {
            if (Current == key) return;
            // Acquire first. A failed or cancelled switch leaves the previous scene usable.
            var next = await _run.AcquireAsync(key, SceneMode.Run, "グラフからテスト再生");
            if (!next.IsValid) return;
            var previous = _current;
            _current = next;
            if (previous != null) await previous.DisposeAsync();
        }

        internal async Task TogglePinAsync(string key)
        {
            if (Pinned(key))
            {
                var pin = _pins[key];
                _pins.Remove(key);
                await pin.DisposeAsync();
                return;
            }
            var lease = await _hold.AcquireAsync(key, SceneMode.Hold, "テスト用に保持");
            if (lease.IsValid) _pins[key] = lease;
        }

        internal async Task StopAsync()
        {
            var host = _host;
            _host = null;
            _current = null;
            _hold = _run = null;
            _pins.Clear();
            var closing = new List<Task>();
            foreach (var record in _debug.Values)
                if (record.TryGetTarget(out var scope)) closing.Add(scope.DisposeAsync().AsTask());
            _debug.Clear();
            if (host != null) closing.Add(host.DisposeAsync().AsTask());
            await Task.WhenAll(closing);
        }
    }
}
