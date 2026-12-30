using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Entry = USceneGraph.Unity.SceneCatalogAsset.Entry;

namespace USceneGraph.Unity.Editor
{
    /// <summary>シーンカタログ上で接続、切断できる関係の種類。</summary>
    public enum SceneLink
    {
        /// <summary>対象シーンの稼働に必要な必須依存。</summary>
        Required,

        /// <summary>容量と優先度に応じて検討する先読み候補。</summary>
        Preload
    }

    /// <summary>カタログ上のシーンと依存先を編集する。変更を Unity の Undo に記録し、Save で対象アセットを保存する。</summary>
    public sealed class SceneGraphAuthoring
    {
        /// <summary>編集結果を保存するシーンカタログ。</summary>
        private readonly SceneCatalogAsset _asset;

        /// <summary>未設定の場合も列挙できるカタログの登録シーン。</summary>
        internal Entry[] Entries => _asset.scenes ?? Array.Empty<Entry>();

        /// <summary>管理対象への重複登録を禁止するテスト用の起点。</summary>
        internal SceneAsset TestStartScene => _asset.testStartScene;

        /// <summary>編集するシーンカタログを指定する。</summary>
        /// <param name="asset">変更先のアセット。</param>
        public SceneGraphAuthoring(SceneCatalogAsset asset) =>
            _asset = asset ? asset : throw new ArgumentNullException(nameof(asset));

        /// <summary>再生中、カタログの消失、読み取り専用の状態を変更前に検出する。</summary>
        private void CheckEditable()
        {
            if (!_asset || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("編集モードのカタログが必要です。");
            if (EditorUtility.IsPersistent(_asset) && !AssetDatabase.IsOpenForEdit(_asset))
                throw new InvalidOperationException("カタログは読み取り専用です。");
        }

        /// <summary>一件の操作にまとめて Undo を記録し、変更したカタログを保存対象にする。</summary>
        private void Change(string operation, Action edit)
        {
            CheckEditable();
            Undo.RecordObject(_asset, "Scene Graph " + operation);
            edit();
            EditorUtility.SetDirty(_asset);
        }

        /// <summary>対象のシーンカタログを保存する。</summary>
        public void Save()
        {
            CheckEditable();
            AssetDatabase.SaveAssetIfDirty(_asset);
        }

        /// <summary>シーンキーで既存の定義を取得し、古い選択による未登録キーは拒否する。</summary>
        private Entry Find(string key)
        {
            var entry = Entries.SingleOrDefault(e => e != null && e.key == key);
            return entry ?? throw new ArgumentException("未登録のキーです  " + key);
        }

        /// <summary>指定されたシーンが Project 内のアセットであることを確かめてパスを返す。</summary>
        private static string PathOf(SceneAsset scene)
        {
            if (!scene || !AssetDatabase.Contains(scene)) throw new ArgumentException("SceneAsset を指定してください。");
            return AssetDatabase.GetAssetPath(scene);
        }

        /// <summary>テスト起点を除き、管理対象に追加できるシーンのパスを返す。</summary>
        private string ManagedScenePath(SceneAsset scene)
        {
            string path = PathOf(scene);
            if (scene == TestStartScene) throw new ArgumentException("テスト起点は管理対象に追加できません。");
            return path;
        }

        /// <summary>シーンを一つ登録してグラフに配置する。</summary>
        /// <param name="scene">登録するシーンアセット。</param>
        /// <param name="position">グラフ上の位置。</param>
        /// <param name="key">指定するキー。省略時はアセットから決める。</param>
        /// <returns>登録したシーンキー。</returns>
        public string AddScene(SceneAsset scene, Vector2 position, string key = null) =>
            Add(new[] { scene }, position, key)[0];

        /// <summary>複数のシーンを一括で検査して追加する。</summary>
        /// <param name="scenes">追加するシーンアセット。</param>
        /// <param name="position">配置の基準となるグラフ座標。</param>
        /// <returns>追加したシーンキーの一覧。</returns>
        public IReadOnlyList<string> AddScenes(IEnumerable<SceneAsset> scenes, Vector2 position) =>
            Add(scenes, position, null);

        /// <summary>一覧からシーンを登録する。位置は未指定のままグラフの自動配置に任せる。</summary>
        internal string AddSceneFromList(SceneAsset scene) => Add(new[] { scene }, null, null)[0];

        /// <summary>登録予定のシーンをまとめて検証してから追加し、割り当てたキーを返す。</summary>
        private string[] Add(IEnumerable<SceneAsset> scenes, Vector2? position, string key)
        {
            var added = PrepareScenes(scenes, position, key);
            if (added.Count != 0) Change("Add", () => _asset.scenes = Entries.Concat(added).ToArray());
            return added.Select(e => e.key).ToArray();
        }

        /// <summary>シーン追加と接続を一回の Undo にまとめる。接続できない場合はシーンも追加しない。</summary>
        internal void AddAndConnect(string source, SceneAsset scene, Vector2? position, SceneLink kind)
        {
            var origin = Find(source);
            var added = PrepareScenes(new[] { scene }, position, null).Single();
            var links = NewLinks(origin, added.key, kind);
            Change("Add and connect", () =>
            {
                _asset.scenes = Entries.Append(added).ToArray();
                AssignLinks(origin, kind, links);
            });
        }

        /// <summary>カタログを変更する前に、パスとキーの重複を調べて追加する定義を組み立てる。</summary>
        private List<Entry> PrepareScenes(IEnumerable<SceneAsset> scenes, Vector2? position, string key)
        {
            var entries = Entries.Where(e => e != null).ToList();
            var paths = new HashSet<string>(entries.Select(e => e.assetPath));
            var names = entries.Select(e => e.key).ToList();
            var added = new List<Entry>();
            foreach (var scene in scenes)
            {
                var path = ManagedScenePath(scene);
                if (!paths.Add(path)) throw new ArgumentException("登録済みです  " + path);
                string id = key ?? ObjectNames.GetUniqueName(names.ToArray(), scene.name);
                if (string.IsNullOrWhiteSpace(id) || names.Contains(id))
                    throw new ArgumentException("空または重複したキーです  " + id);
                var entry = new Entry(id, path) { addressableGuid = SceneDelivery.Find(path).Guid ?? "" };
                if (position.HasValue)
                {
                    entry.layout.positioned = true;
                    entry.layout.position = position.Value + new Vector2(0, 260 * added.Count);
                }
                added.Add(entry);
                names.Add(id);
            }
            return added;
        }

        /// <summary>キーを維持したままシーンの参照先を変更する。</summary>
        /// <param name="key">変更対象のキー。</param>
        /// <param name="scene">新しいシーンアセット。</param>
        public void SetScene(string key, SceneAsset scene)
        {
            var entry = Find(key);
            string path = ManagedScenePath(scene);
            string guid = entry.debugOnly ? "" : SceneDelivery.Find(path).Guid ?? "";
            if (entry.assetPath == path && (entry.addressableGuid ?? "") == guid) return;
            if (Entries.Any(e => e != entry && e?.assetPath == path)) throw new ArgumentException("登録済みです  " + path);
            Change("Scene", () =>
            {
                entry.assetPath = path;
                entry.addressableGuid = guid;
            });
        }

        /// <summary>シーンキーと、関連するカタログ、画面、セッション、区画内の指定をまとめて変更する。</summary>
        /// <param name="key">現在のキー。</param>
        /// <param name="name">重複しない新しいキー。</param>
        /// <remarks>シーンやプレハブに個別に保存された参照は置換対象に含まれない。</remarks>
        public void Rename(string key, string name)
        {
            var entry = Find(key);
            if (key == name) return;
            if (string.IsNullOrWhiteSpace(name) || Entries.Any(e => e?.key == name))
                throw new ArgumentException("空または重複したキーです  " + name);
            void Replace(string[] keys)
            {
                if (keys == null) return;
                for (int i = 0; i < keys.Length; i++) if (keys[i] == key) keys[i] = name;
            }
            var nav = _asset.navigation;
            var world = _asset.world;
            var navKeys = nav ? nav.screens.Select(s => s.scenes).Concat(nav.sessions.Select(s => s.scenes))
                .Where(list => list.Contains(key)).ToArray() : Array.Empty<string[]>();
            bool mapChanged = world && world.areas.Any(a => a.key == key);
            if (navKeys.Length > 0 && !CanEdit(nav) || mapChanged && !CanEdit(world))
                throw new InvalidOperationException("関連する画面またはマップが読み取り専用です。");
            Change("Rename", () =>
            {
                entry.key = name;
                foreach (var service in _asset.services)
                {
                    if (service.provider == key) service.provider = name;
                    Replace(service.requiredBy);
                }
                if (navKeys.Length != 0)
                {
                    Undo.RecordObject(nav, "Scene Graph Rename");
                    foreach (var list in navKeys) Replace(list);
                    EditorUtility.SetDirty(nav);
                }
                if (mapChanged)
                {
                    Undo.RecordObject(world, "Scene Graph Rename");
                    foreach (var area in world.areas)
                        if (area.key == key) area.key = name;
                    EditorUtility.SetDirty(world);
                }
                foreach (var item in Entries)
                {
                    Replace(item?.requires);
                    Replace(item?.preloadTargets);
                }
            });
        }

        /// <summary>複数の関連アセットにまたがる変更を適用できるか調べる。</summary>
        private static bool CanEdit(UnityEngine.Object item) =>
            !EditorUtility.IsPersistent(item) || AssetDatabase.IsOpenForEdit(item);

        /// <summary>カタログからシーンとその依存、先読みの辺を取り除く。</summary>
        /// <param name="keys">削除するシーンキー。</param>
        /// <exception cref="InvalidOperationException">ワールド、ナビゲーションまたはサービスでまだ使われている場合。</exception>
        public void RemoveScenes(IEnumerable<string> keys)
        {
            var removed = new HashSet<string>(keys);
            if (removed.Count == 0) return;
            foreach (var key in removed) Find(key);
            var nav = _asset.navigation;
            if ((_asset.world && _asset.world.areas.Any(a => removed.Contains(a.key))) ||
                (nav && nav.screens.Select(s => s.scenes).Concat(nav.sessions.Select(s => s.scenes))
                    .Any(row => row.Any(removed.Contains))) ||
                _asset.services.Any(s => removed.Contains(s.provider) || s.requiredBy.Any(removed.Contains)))
                throw new InvalidOperationException("先に画面、マップ、サービスから該当シーンの指定を外してください。");
            string[] Keep(string[] list) => (list ?? Array.Empty<string>()).Where(k => !removed.Contains(k)).ToArray();
            Change("Remove", () =>
            {
                _asset.scenes = Entries.Where(e => e == null || !removed.Contains(e.key)).ToArray();
                foreach (var item in Entries)
                {
                    if (item == null) continue;
                    item.requires = Keep(item.requires);
                    item.preloadTargets = Keep(item.preloadTargets);
                }
            });
        }

        /// <summary>指定された関係に対応する必須依存または先読みのキーを取り出す。</summary>
        private static string[] Links(Entry entry, SceneLink kind) => (kind switch
        {
            SceneLink.Required => entry.requires,
            SceneLink.Preload => entry.preloadTargets,
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        }) ?? Array.Empty<string>();

        /// <summary>必須依存と先読みを区別して指定された側の配列だけを置き換える。</summary>
        private static void AssignLinks(Entry entry, SceneLink kind, string[] links)
        {
            if (kind == SceneLink.Required) entry.requires = links;
            else entry.preloadTargets = links;
        }

        /// <summary>接続先の変更を元に戻せるカタログの操作として記録する。</summary>
        private void SetLinks(Entry entry, SceneLink kind, string[] links) =>
            Change(kind.ToString(), () => AssignLinks(entry, kind, links));

        /// <summary>一度の探索で接続できない相手を集める。必須依存では祖先への接続による循環も除外する。</summary>
        internal HashSet<string> Incompatible(string key, SceneLink kind, bool output)
        {
            var forbidden = new HashSet<string> { key };
            var adjacent = new Dictionary<string, List<string>>();
            foreach (var entry in Entries)
            {
                if (string.IsNullOrWhiteSpace(entry?.key)) continue;
                IEnumerable<string> links = Links(entry, kind);
                if (kind == SceneLink.Required)
                    links = links.Concat(_asset.services.Where(s => s.requiredBy.Contains(entry.key)).Select(s => s.provider));
                foreach (var other in links)
                {
                    if (string.IsNullOrWhiteSpace(other)) continue;
                    var from = output ? entry.key : other;
                    var to = output ? other : entry.key;
                    if (from == key) forbidden.Add(to);
                    if (kind != SceneLink.Required) continue;
                    if (!adjacent.TryGetValue(to, out var list)) adjacent.Add(to, list = new List<string>());
                    list.Add(from);
                }
            }
            var queue = new Queue<string>();
            queue.Enqueue(key);
            while (queue.Count != 0)
                if (adjacent.TryGetValue(queue.Dequeue(), out var next))
                    foreach (var item in next)
                        if (forbidden.Add(item)) queue.Enqueue(item);
            return forbidden;
        }

        /// <summary>シーン間に一方向の関係を追加する。必須依存を追加するときは循環を拒否する。</summary>
        /// <param name="source">要求元のキー。</param>
        /// <param name="target">参照先のキー。</param>
        /// <param name="kind">必須依存または先読み。</param>
        public void Connect(string source, string target, SceneLink kind)
        {
            var entry = Find(source);
            Find(target);
            SetLinks(entry, kind, NewLinks(entry, target, kind));
        }

        /// <summary>接続元と対象を検証し、まだ保存していない新しい接続先一覧を作る。</summary>
        private string[] NewLinks(Entry entry, string target, SceneLink kind)
        {
            if (Incompatible(entry.key, kind, true).Contains(target))
                throw new ArgumentException($"重複、自己参照、または必須依存の循環です  {entry.key} → {target}");
            return Links(entry, kind).Append(target).ToArray();
        }

        /// <summary>関係を解除する。必須サービスを支える依存は保護される。</summary>
        /// <param name="source">要求元のキー。</param>
        /// <param name="target">参照先のキー。</param>
        /// <param name="kind">解除する関係の種類。</param>
        public void Disconnect(string source, string target, SceneLink kind)
        {
            var entry = Find(source);
            if (kind == SceneLink.Required && _asset.services.Any(s => s.provider == target && s.requiredBy.Contains(source)))
                throw new InvalidOperationException("必須サービスを使用中です。カタログの Services を確認してください。");
            var links = Links(entry, kind);
            if (links.Contains(target)) SetLinks(entry, kind, links.Where(k => k != target).ToArray());
        }

        /// <summary>選択したシーンのノード位置を記録する。</summary>
        /// <param name="positions">シーンキーとグラフ座標の対応。</param>
        public void Move(IReadOnlyDictionary<string, Vector2> positions)
        {
            var moved = Entries.Where(e => e != null && positions.ContainsKey(e.key) &&
                (!e.layout.positioned || e.layout.position != positions[e.key])).ToArray();
            if (moved.Length == 0) return;
            Change("Move", () =>
            {
                foreach (var item in moved)
                {
                    item.layout.positioned = true;
                    item.layout.position = positions[item.key];
                }
            });
        }

        /// <summary>現在のカタログ内で既存のグループと重ならない名前を選ぶ。</summary>
        internal string NextGroupName() => ObjectNames.GetUniqueName(
            Entries.Where(e => e != null && !string.IsNullOrEmpty(e.layout.group)).Select(e => e.layout.group).ToArray(),
            "Group");

        /// <summary>絞り込みで非表示になっているメンバーを含め、グループ全体の名前を変更する。</summary>
        /// <param name="current">現在のグループ名。</param>
        /// <param name="name">重複しない新しい名前。</param>
        public void RenameGroup(string current, string name)
        {
            name = name?.Trim();
            if (string.IsNullOrWhiteSpace(current) || string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("グループ名を入力してください。");
            if (name == current) return;
            if (Entries.Any(e => e?.layout.group == name)) throw new ArgumentException("使用中のグループ名です。");
            var items = Entries.Where(e => e?.layout.group == current).ToList();
            if (items.Count == 0) throw new ArgumentException("グループが見つかりません。");
            Change("Group name", () => items.ForEach(item => item.layout.group = name));
        }

        /// <summary>選択したノードをグループにまとめる。</summary>
        /// <param name="keys">変更するシーンキー。</param>
        /// <param name="name">所属先の名前。空欄で所属を解除する。</param>
        public void SetGroup(IEnumerable<string> keys, string name)
        {
            string group = name?.Trim() ?? "";
            var moved = keys.Select(Find).Where(e => (e.layout.group ?? "") != group).ToArray();
            if (moved.Length == 0) return;
            Change("Group", () =>
            {
                foreach (var entry in moved) entry.layout.group = group;
            });
        }

        /// <summary>シーンの取得方式を切り替える。デバッグ専用との併用はできない。</summary>
        /// <param name="key">対象のシーンキー。</param>
        /// <param name="enabled">Addressables の GUID を利用するか。</param>
        public void SetAddressable(string key, bool enabled)
        {
            var entry = Find(key);
            if (enabled && entry.debugOnly) throw new ArgumentException("デバッグ専用を解除してください。");
            var next = enabled ? SceneDelivery.Require(entry.assetPath) : "";
            if (entry.addressableGuid != next) Change("Addressables", () => entry.addressableGuid = next);
        }

        /// <summary>通常のリリース用カタログから除外するか変更する。</summary>
        /// <param name="key">対象のシーンキー。</param>
        /// <param name="enabled">デバッグ専用にするか。</param>
        public void SetDebugOnly(string key, bool enabled)
        {
            var entry = Find(key);
            if (enabled && !string.IsNullOrEmpty(entry.addressableGuid))
                throw new ArgumentException("Addressables を解除してください。");
            if (entry.debugOnly != enabled) Change("Debug Only", () => entry.debugOnly = enabled);
        }

        /// <summary>シーンの推定容量と先読み優先度を変更する。</summary>
        /// <param name="key">対象のシーンキー。</param>
        /// <param name="estimatedMiB">推定容量。0 は未設定。</param>
        /// <param name="priority">先読みの優先度。</param>
        public void SetEstimate(string key, int estimatedMiB, int priority)
        {
            var entry = Find(key);
            if (estimatedMiB < 0) throw new ArgumentOutOfRangeException(nameof(estimatedMiB));
            Change("Estimate", () =>
            {
                entry.estimatedMiB = estimatedMiB;
                entry.preloadPriority = priority;
            });
        }

        /// <summary>テスト再生で起点とするシーンを設定する。</summary>
        /// <param name="scene">管理対象を含まない起動シーン。</param>
        public void SetTestStartScene(SceneAsset scene)
        {
            if (scene && Entries.Any(entry => entry?.assetPath == PathOf(scene)))
                throw new ArgumentException("管理対象を含まない起動シーンを選択してください。");
            Change("Test start", () => _asset.testStartScene = scene);
        }

        /// <summary>シーン単位の自動先読みの上限を更新する。</summary>
        /// <param name="depth">最大の探索深度。0 で無効。</param>
        /// <param name="maxScenes">先読みするシーン数の上限。</param>
        /// <param name="budgetMiB">追加容量の上限。単位は MiB。</param>
        public void SetLimits(int depth, int maxScenes, int budgetMiB)
        {
            var limits = new ScenePreloadLimits(depth, maxScenes, budgetMiB);
            Change("Preload", () =>
            {
                _asset.preloadDepth = limits.Depth;
                _asset.maxPreloads = limits.MaxScenes;
                _asset.preloadBudgetMiB = limits.BudgetMiB;
            });
        }
    }
}
