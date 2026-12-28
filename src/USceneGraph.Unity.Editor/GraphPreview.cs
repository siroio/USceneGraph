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
            if (host != null) await host.DisposeAsync();
        }
    }
}
