using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Entry = USceneGraph.Unity.SceneCatalogAsset.Entry;

namespace USceneGraph.Unity.Editor
{
    public enum SceneLink { Required, Preload }

    /// <summary>Editor-only catalog edits. Mutations join the current Unity undo group. Save writes this asset only.</summary>
    public sealed class SceneGraphAuthoring
    {
        private readonly SceneCatalogAsset _asset;
        internal Entry[] Entries => _asset.scenes ?? Array.Empty<Entry>();
        internal SceneAsset TestStartScene => _asset.testStartScene;

        public SceneGraphAuthoring(SceneCatalogAsset asset) =>
            _asset = asset ? asset : throw new ArgumentNullException(nameof(asset));

        private void CheckEditable()
        {
            if (!_asset || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("編集モードのカタログが必要です。");
            if (EditorUtility.IsPersistent(_asset) && !AssetDatabase.IsOpenForEdit(_asset))
                throw new InvalidOperationException("カタログは読み取り専用です。");
        }

        private void Change(string operation, Action edit)
        {
            CheckEditable();
            Undo.RecordObject(_asset, "Scene Graph " + operation);
            edit();
            EditorUtility.SetDirty(_asset);
        }

        public void Save()
        {
            CheckEditable();
            AssetDatabase.SaveAssetIfDirty(_asset);
        }

        private Entry Find(string key)
        {
            var entry = Entries.SingleOrDefault(e => e != null && e.key == key);
            return entry ?? throw new ArgumentException("未登録のキーです  " + key);
        }

        private static string PathOf(SceneAsset scene)
        {
            if (!scene || !AssetDatabase.Contains(scene)) throw new ArgumentException("SceneAsset を指定してください。");
            return AssetDatabase.GetAssetPath(scene);
        }

        private string ManagedScenePath(SceneAsset scene)
        {
            string path = PathOf(scene);
            if (scene == TestStartScene) throw new ArgumentException("テスト起点は管理対象に追加できません。");
            return path;
        }

        public string AddScene(SceneAsset scene, Vector2 position, string key = null) =>
            Add(new[] { scene }, position, key)[0];

        public IReadOnlyList<string> AddScenes(IEnumerable<SceneAsset> scenes, Vector2 position) =>
            Add(scenes, position, null);

        internal string AddSceneFromList(SceneAsset scene) => Add(new[] { scene }, null, null)[0];

        private string[] Add(IEnumerable<SceneAsset> scenes, Vector2? position, string key)
        {
            var added = PrepareScenes(scenes, position, key);
            if (added.Count != 0) Change("Add", () => _asset.scenes = Entries.Concat(added).ToArray());
            return added.Select(e => e.key).ToArray();
        }

        internal void AddAndConnect(string source, SceneAsset scene, Vector2? position, SceneLink kind)
        {
            var origin = Find(source);
            var added = PrepareScenes(new[] { scene }, position, null).Single();
            var links = NewLinks(origin, added.key, kind);
            // One Undo record. A stale picker or an invalid connection must leave neither edit behind.
            Change("Add and connect", () =>
            {
                _asset.scenes = Entries.Append(added).ToArray();
                AssignLinks(origin, kind, links);
            });
        }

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
                // A list has no canvas coordinates. Let the graph lay out those new nodes.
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

        /// <summary>Only catalog links are rewritten. External references in scenes and source code are left intact.</summary>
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

        private static bool CanEdit(UnityEngine.Object item) =>
            !EditorUtility.IsPersistent(item) || AssetDatabase.IsOpenForEdit(item);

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

        private static string[] Links(Entry entry, SceneLink kind) => (kind switch
        {
            SceneLink.Required => entry.requires,
            SceneLink.Preload => entry.preloadTargets,
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        }) ?? Array.Empty<string>();

        private static void AssignLinks(Entry entry, SceneLink kind, string[] links)
        {
            if (kind == SceneLink.Required) entry.requires = links;
            else entry.preloadTargets = links;
        }

        private void SetLinks(Entry entry, SceneLink kind, string[] links) =>
            Change(kind.ToString(), () => AssignLinks(entry, kind, links));

        // One traversal per port drag. A new required edge cannot point to an ancestor.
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

        public void Connect(string source, string target, SceneLink kind)
        {
            var entry = Find(source);
            Find(target);
            SetLinks(entry, kind, NewLinks(entry, target, kind));
        }

        private string[] NewLinks(Entry entry, string target, SceneLink kind)
        {
            if (Incompatible(entry.key, kind, true).Contains(target))
                throw new ArgumentException($"重複、自己参照、または必須依存の循環です  {entry.key} → {target}");
            return Links(entry, kind).Append(target).ToArray();
        }

        public void Disconnect(string source, string target, SceneLink kind)
        {
            var entry = Find(source);
            if (kind == SceneLink.Required && _asset.services.Any(s => s.provider == target && s.requiredBy.Contains(source)))
                throw new InvalidOperationException("必須サービスを使用中です。カタログの Services を確認してください。");
            var links = Links(entry, kind);
            if (links.Contains(target)) SetLinks(entry, kind, links.Where(k => k != target).ToArray());
        }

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

        internal string NextGroupName() => ObjectNames.GetUniqueName(
            Entries.Where(e => e != null && !string.IsNullOrEmpty(e.layout.group)).Select(e => e.layout.group).ToArray(),
            "Group");

        public void RenameGroup(string current, string name)
        {
            name = name?.Trim();
            if (string.IsNullOrWhiteSpace(current) || string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("グループ名を入力してください。");
            if (name == current) return;
            if (Entries.Any(e => e?.layout.group == name)) throw new ArgumentException("使用中のグループ名です。");
            // A search result may show only some members. A title change applies to the whole group.
            var items = Entries.Where(e => e?.layout.group == current).ToList();
            if (items.Count == 0) throw new ArgumentException("グループが見つかりません。");
            Change("Group name", () => items.ForEach(item => item.layout.group = name));
        }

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

        public void SetAddressable(string key, bool enabled)
        {
            var entry = Find(key);
            if (enabled && entry.debugOnly) throw new ArgumentException("デバッグ専用を解除してください。");
            var next = enabled ? SceneDelivery.Require(entry.assetPath) : "";
            if (entry.addressableGuid != next) Change("Addressables", () => entry.addressableGuid = next);
        }

        public void SetDebugOnly(string key, bool enabled)
        {
            var entry = Find(key);
            if (enabled && !string.IsNullOrEmpty(entry.addressableGuid))
                throw new ArgumentException("Addressables を解除してください。");
            if (entry.debugOnly != enabled) Change("Debug Only", () => entry.debugOnly = enabled);
        }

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

        public void SetTestStartScene(SceneAsset scene)
        {
            if (scene && Entries.Any(entry => entry?.assetPath == PathOf(scene)))
                throw new ArgumentException("管理対象を含まない起動シーンを選択してください。");
            Change("Test start", () => _asset.testStartScene = scene);
        }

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
