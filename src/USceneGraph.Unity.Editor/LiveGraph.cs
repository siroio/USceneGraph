using System;
using System.Collections.Generic;
using UnityEditor;
using USceneGraph.Navigation;
using USceneGraph.Streaming;

namespace USceneGraph.Unity.Editor
{
    /// <summary>ランタイムを新たに保持したり購読したりせずに、選択中の実行状態を取得する。</summary>
    internal sealed class LiveGraph
    {
        /// <summary>各取得中だけ使い、完了時に参照を手放すホストの一覧。</summary>
        private readonly List<UnitySceneHost> _hosts = new();

        /// <summary>ランタイム選択欄の変更を検出するために残す ID の並び。</summary>
        private readonly List<Guid> _ids = new();

        /// <summary>未ロードのシーンで参照する保存済みの検査結果。</summary>
        private readonly SceneIndex _index = new();

        /// <summary>保存時の依存ハッシュを確認済みのシーンパス。</summary>
        private readonly HashSet<string> _checked = new();

        /// <summary>シーンごとに現在表示できる参照と公開宣言の値。</summary>
        private readonly Dictionary<string, IndexedScene> _declarations = new();

        /// <summary>実体を検査した世代。再ロードされたら同じパスでも検査し直す。</summary>
        private readonly Dictionary<string, SceneInstanceId> _inspected = new();

        /// <summary>現在選択できる実行中のランタイムの識別子。</summary>
        internal IReadOnlyList<Guid> RuntimeIds => _ids;

        /// <summary>直近のシーン診断結果から構築したグラフ。</summary>
        internal GraphDocument Document { get; private set; }

        /// <summary>シーンに変化がない場合も更新する画面とモーダルの状態。</summary>
        internal NavigationSnapshot Navigation { get; private set; }

        /// <summary>シーンに変化がない場合も更新する観測者と解放猶予の状態。</summary>
        internal WorldSnapshot World { get; private set; }

        /// <summary>最後にシーンのグラフを構築した Editor 起動後の秒数。</summary>
        internal double CapturedAt { get; private set; }

        /// <summary>選択中のホストを調べ、シーンのグラフまたはランタイム一覧の更新が必要なときに真を返す。</summary>
        internal bool Poll(Guid preferred = default, bool refresh = false)
        {
            try
            {
                var selected = SelectHost(preferred, out var changed);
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

                ReadDeclarations(selected, sample);
                Document = GraphDocument.Live(sample, _declarations);
                CapturedAt = EditorApplication.timeSinceStartup;
                return true;
            }
            finally
            {
                _hosts.Clear();
            }
        }

        /// <summary>指定したランタイムがなければ先頭を選び、選択欄に並ぶ ID の変化も返す。</summary>
        private UnitySceneHost SelectHost(Guid preferred, out bool changed)
        {
            UnitySceneLoader.CollectHosts(_hosts);
            changed = _ids.Count != _hosts.Count;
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
            return selected;
        }

        /// <summary>ロード済みなら実体を世代ごとに一度だけ検査し、実体のないシーンでは保存済みの宣言を使う。</summary>
        private void ReadDeclarations(UnitySceneHost selected, SceneRuntimeSnapshot sample)
        {
            foreach (var key in sample.Catalog.LoadOrder)
            {
                var path = sample.Catalog[key].AssetId;
                var state = sample.Scenes[key];
                if (state.Phase is ScenePhase.Absent or ScenePhase.Loading or ScenePhase.Unloading)
                {
                    ReadSavedDeclarations(path);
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
        }

        /// <summary>実体が消えた直後は保存時の依存ハッシュを照合し、古い索引から参照を表示しない。</summary>
        private void ReadSavedDeclarations(string path)
        {
            if (_inspected.Remove(path)) _checked.Remove(path);
            if (!_checked.Add(path)) return;

            var saved = _index.Cached(path);
            if (saved != null && saved.Fingerprint == AssetDatabase.GetAssetDependencyHash(path).ToString())
                _declarations[path] = saved;
            else
                _declarations.Remove(path);
        }
    }
}
