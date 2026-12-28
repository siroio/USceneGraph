using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace USceneGraph.Unity.Editor
{
    // Keep only value data. No object from a closed preview scene may survive indexing.
    [Serializable]
    internal sealed class SceneLocation
    {
        public string ObjectPath;
        public string Component;
        public string Field;
        public int[] Route;
        public int ComponentIndex;

        internal static SceneLocation From(MonoBehaviour component, string field)
        {
            var route = new Stack<int>();
            var names = new Stack<string>();
            for (var t = component.transform; t; t = t.parent)
            {
                route.Push(t.GetSiblingIndex());
                names.Push(t.name);
            }
            return new SceneLocation
            {
                Route = route.ToArray(),
                ObjectPath = string.Join("/", names),
                ComponentIndex = Array.IndexOf(component.GetComponents<MonoBehaviour>(), component),
                Component = component.GetType().Name,
                Field = field
            };
        }

        internal Object Resolve(Scene scene)
        {
            if (!scene.isLoaded || Route.Length == 0) return null;
            var roots = scene.GetRootGameObjects();
            if (Route[0] >= roots.Length) return null;
            var current = roots[Route[0]].transform;
            for (int i = 1; i < Route.Length; ++i)
            {
                if (Route[i] >= current.childCount) return null;
                current = current.GetChild(Route[i]);
            }
            var all = current.GetComponents<MonoBehaviour>();
            if (ComponentIndex < 0 || ComponentIndex >= all.Length || !all[ComponentIndex]) return null;
            var script = all[ComponentIndex];
            return script.GetType().Name == Component && From(script, Field).ObjectPath == ObjectPath ? script : null;
        }
    }

    [Serializable]
    internal sealed class IndexedReference
    {
        public string Key;
        public string Id;
        public string Contract;
        public SceneLocation Location;
    }

    [Serializable]
    internal sealed class IndexedExport
    {
        public string Id;
        public string Contract;
        public bool Required;
    }

    [Serializable]
    internal sealed class IndexedScene
    {
        public string Path;
        public string Fingerprint;
        public bool Unsaved;
        [NonSerialized] public bool Instance;
        public bool HasController;
        public List<IndexedReference> References = new();
        public List<IndexedExport> Exports = new();
        public List<string> Errors = new();
    }

    internal sealed class SceneIndex
    {
        private readonly Dictionary<string, IndexedScene> _saved = new(StringComparer.Ordinal);

        // Persist inspected, saved declarations across the domain reload on entering Play.
        private static string CacheKey(string path) => "USceneGraph.Index.2." + path;

        internal IndexedScene Cached(string path)
        {
            if (_saved.TryGetValue(path, out var saved)) return saved;
            var json = SessionState.GetString(CacheKey(path), "");
            if (json.Length == 0) return null;
            return _saved[path] = JsonUtility.FromJson<IndexedScene>(json);
        }

        internal IndexedScene Read(string path, bool force = false)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Do not open preview scenes during play.");
            var loaded = SceneManager.GetSceneByPath(path);
            if (loaded.isLoaded && loaded.isDirty) return Inspect(loaded, path, true);
            if (!AssetDatabase.LoadAssetAtPath<SceneAsset>(path))
            {
                SessionState.EraseString(CacheKey(path));
                _saved.Remove(path);
                return new IndexedScene { Path = path, Errors = { "シーンが見つかりません" } };
            }

            var fingerprint = AssetDatabase.GetAssetDependencyHash(path).ToString();
            var cached = Cached(path);
            if (!force && cached != null && cached.Fingerprint == fingerprint) return cached;

            Scene preview = default;
            try
            {
                if (!loaded.isLoaded) loaded = preview = EditorSceneManager.OpenPreviewScene(path);
                var info = Inspect(loaded, path, false);
                info.Fingerprint = fingerprint;
                _saved[path] = info;
                SessionState.SetString(CacheKey(path), JsonUtility.ToJson(info));
                return info;
            }
            finally
            {
                if (preview.IsValid()) EditorSceneManager.ClosePreviewScene(preview);
            }
        }

        internal static IndexedScene Inspect(Scene scene, string path, bool unsaved)
        {
            var info = new IndexedScene { Path = path, Unsaved = unsaved };
            var roots = scene.GetRootGameObjects();
            int entries = 0;
            foreach (var root in roots)
            foreach (var script in root.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (!script)
                {
                    info.Errors.Add("Missing Script");
                    continue;
                }
                using var data = new SerializedObject(script);
                if (script is SceneEntry entry)
                {
                    ++entries;
                    if (!entry.enabled || !entry.gameObject.activeSelf || entry.transform.parent ||
                        !entry.ContentRoot || entry.ContentRoot.transform.parent != entry.transform ||
                        entry.transform.childCount != 1)
                        info.Errors.Add("SceneEntry と Content Root の構成が不正です");
                    ReadObjects(data, info, entry);
                }
                else
                {
                    if (script is SceneController)
                    {
                        if (info.HasController || script.transform.parent || !script.enabled)
                            info.Errors.Add("SceneController はルートに有効なものを最大 1 件配置してください");
                        info.HasController = true;
                    }
                    ReadLinks(data, script, info);
                }
            }
            if (entries != 1 || roots.Length != 1)
                info.Errors.Add($"SceneEntry がある単一のルートが必要です（入口 {entries} 件）");
            return info;
        }

        private static void ReadObjects(SerializedObject data, IndexedScene info, SceneEntry entry)
        {
            var objects = data.FindProperty("objects");
            var ids = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < objects.arraySize; i++)
            {
                var item = objects.GetArrayElementAtIndex(i);
                var id = item.FindPropertyRelative("id").stringValue;
                var go = item.FindPropertyRelative("target").objectReferenceValue as GameObject;
                if (string.IsNullOrWhiteSpace(id) || !ids.Add(id))
                    info.Errors.Add("公開 ID の欠落または重複  " + id);
                else if (!go || !entry.ContentRoot || !go.transform.IsChildOf(entry.ContentRoot.transform))
                    info.Errors.Add("公開先が見つかりません  " + id);
                else info.Exports.Add(new IndexedExport
                {
                    Id = id,
                    Required = item.FindPropertyRelative("required").boolValue,
                    Contract = typeof(GameObject).FullName
                });
            }
        }

        private static void ReadLinks(SerializedObject data, MonoBehaviour script, IndexedScene info)
        {
            using var field = data.GetIterator();
            HashSet<long> visited = null;
            bool children = true;
            while (field.Next(children))
            {
                children = field.propertyType == SerializedPropertyType.Generic ||
                    (field.propertyType == SerializedPropertyType.ManagedReference &&
                        (visited ??= new HashSet<long>()).Add(field.managedReferenceId));
                if (!children || field.isArray || !field.type.Contains(nameof(SerializedSceneRef))) continue;
                if (!(field.boxedValue is SerializedSceneRef link)) continue;
                children = false;
                if (string.IsNullOrEmpty(link.SceneKey) && string.IsNullOrEmpty(link.ExportId)) continue;
                info.References.Add(new IndexedReference
                {
                    Key = link.SceneKey, Id = link.ExportId, Contract = link.Contract.FullName,
                    Location = SceneLocation.From(script, field.propertyPath)
                });
            }
        }
    }
}
