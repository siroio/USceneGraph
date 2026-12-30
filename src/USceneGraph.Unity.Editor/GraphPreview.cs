using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace USceneGraph.Unity.Editor
{
    /// <summary>グラフから明示的に開始したテストの所有者。外部のゲームで開いたデバッグ用スコープは弱参照だけを記録する。</summary>
    internal sealed class GraphPreview
    {
        /// <summary>ウィンドウが開始し、テスト終了時に破棄するシーンホスト。</summary>
        private UnitySceneHost _host;

        /// <summary>テストで現在実行するシーンのスコープ。</summary>
        private SceneScope _run;

        /// <summary>切り替え中も固定したシーンを保持するためのスコープ。</summary>
        private SceneScope _hold;

        /// <summary>現在の実行対象として取得したシーン参照。</summary>
        private SceneLease _current;

        /// <summary>キー別に手動で固定したテスト用の保持。</summary>
        private readonly Dictionary<string, SceneLease> _pins = new();

        /// <summary>ゲーム側が所有するデバッグ用スコープをランタイムとシーンごとに引く弱参照。</summary>
        private readonly Dictionary<(Guid Host, string Scene), WeakReference<SceneScope>> _debug = new();

        /// <summary>終了したホストや利用できなくなったデバッグ操作の記録を取り除く。</summary>
        internal void ForgetRetiredHosts()
        {
            if (_debug.Count == 0) return;
            foreach (var key in new List<(Guid Host, string Scene)>(_debug.Keys))
                if (!_debug[key].TryGetTarget(out var scope) || !scope.IsOpen)
                    _debug.Remove(key);
        }

        /// <summary>指定ホストの対象シーンでデバッグ用スコープがまだ有効か調べる。</summary>
        internal bool Debugging(Guid id, string key) => _debug.TryGetValue((id, key), out var weak) &&
            weak.TryGetTarget(out var scope) && scope.IsOpen;

        /// <summary>対象のゲーム側ホストでデバッグ用の保持を開始または終了する。</summary>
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

        /// <summary>ウィンドウが所有するテストのランタイム。</summary>
        internal SceneRuntime Runtime => _host?.Runtime;

        /// <summary>現在実行中のテストシーンのキー。失効した場合は空。</summary>
        internal string Current => _current?.IsValid == true ? _current.InstanceId.Key.Value : null;

        /// <summary>手動で固定したシーンの保持が現在も有効か調べる。</summary>
        internal bool Pinned(string key) => _pins.TryGetValue(key, out var pin) && pin.IsValid;

        /// <summary>カタログからテスト用のホストを作り、指定したシーンを実行する。</summary>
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

        /// <summary>次のシーンを先に取得し、失敗や取り消しの場合は現在のシーンを維持する。</summary>
        internal async Task SwitchAsync(string key)
        {
            if (Current == key) return;
            var next = await _run.AcquireAsync(key, SceneMode.Run, "グラフからテスト再生");
            if (!next.IsValid) return;
            var previous = _current;
            _current = next;
            if (previous != null) await previous.DisposeAsync();
        }

        /// <summary>実行対象の切り替えとは独立して、指定したシーンの保持を開始または解除する。</summary>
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

        /// <summary>ウィンドウが所有するテストの参照とホストを解放する。</summary>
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
