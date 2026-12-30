using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace USceneGraph.Unity.Editor
{
    /// <summary>シーンを閉じた後でも宣言元を探せるよう、Unity オブジェクトへの参照を使わずに記録したフィールドの位置。</summary>
    [Serializable]
    internal sealed class SceneLocation
    {
        /// <summary>検査時の GameObject の階層名。</summary>
        public string ObjectPath;

        /// <summary>参照が見つかったコンポーネントの型名。</summary>
        public string Component;

        /// <summary>SerializedProperty が示すフィールドのパス。</summary>
        public string Field;

        /// <summary>ルートと各階層での子の番号を順に並べた経路。</summary>
        public int[] Route;

        /// <summary>同じ GameObject にある複数のコンポーネントを識別する位置。</summary>
        public int ComponentIndex;

        /// <summary>参照元のコンポーネントとプロパティ名を再検索用の値へ変換する。</summary>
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

        /// <summary>記録した位置をたどり、階層名と型名が現在も一致する場合だけコンポーネントを返す。</summary>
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

    /// <summary>一つのシリアライズされたシーン参照と、それを宣言したフィールドの位置。</summary>
    [Serializable]
    internal sealed class IndexedReference
    {
        /// <summary>参照先のシーンキー。</summary>
        public string Key;

        /// <summary>参照先で公開されている値の ID。</summary>
        public string Id;

        /// <summary>参照側が求める値の完全修飾型名。</summary>
        public string Contract;

        /// <summary>設定を確認または修正するための参照元の位置。</summary>
        public SceneLocation Location;
    }

    /// <summary>シーンの公開宣言を値として記録した検査結果。</summary>
    [Serializable]
    internal sealed class IndexedExport
    {
        /// <summary>シーン内で重複が許されない公開 ID。</summary>
        public string Id;

        /// <summary>公開値の型を表す完全修飾名。</summary>
        public string Contract;

        /// <summary>実行時に有効な公開先を必要とする指定か。</summary>
        public bool Required;
    }

    /// <summary>一つのシーンから取り出した公開宣言、参照、検査結果。閉じたプレビューシーンを保持しない。</summary>
    [Serializable]
    internal sealed class IndexedScene
    {
        /// <summary>検査したシーンのプロジェクト内のアセットパス。</summary>
        public string Path;

        /// <summary>保存された依存アセットも含めて変更を検出するハッシュ。</summary>
        public string Fingerprint;

        /// <summary>保存前のシーンにある編集を含んだ結果か。</summary>
        public bool Unsaved;

        /// <summary>再生中の実体を直接調べた結果か。保存用の検査記録には含めない。</summary>
        [NonSerialized] public bool Instance;

        /// <summary>実行時の公開処理を担当するコントローラーがあるか。</summary>
        public bool HasController;

        /// <summary>シーン内の各コンポーネントで見つかったシーン間の参照。</summary>
        public List<IndexedReference> References = new();

        /// <summary>このシーンが宣言した公開先。</summary>
        public List<IndexedExport> Exports = new();

        /// <summary>シーン構造や公開宣言の検査で検出した問題。</summary>
        public List<string> Errors = new();
    }

    /// <summary>シーンを必要なときだけ検査し、保存済みの宣言は再生開始時のドメイン再読み込みをまたいで利用する。</summary>
    internal sealed class SceneIndex
    {
        /// <summary>現在のドメインで読み取ったシーンごとの保存済み検査結果。</summary>
        private readonly Dictionary<string, IndexedScene> _saved = new(StringComparer.Ordinal);

        /// <summary>検査形式の版とパスから SessionState の保存先を決める。</summary>
        private static string CacheKey(string path) => "USceneGraph.Index.2." + path;

        /// <summary>メモリまたは SessionState から最後に保存した検査結果を取得する。</summary>
        internal IndexedScene Cached(string path)
        {
            if (_saved.TryGetValue(path, out var saved)) return saved;
            var json = SessionState.GetString(CacheKey(path), "");
            if (json.Length == 0) return null;
            return _saved[path] = JsonUtility.FromJson<IndexedScene>(json);
        }

        /// <summary>未保存の編集を優先し、保存済みで依存ハッシュが一致していれば再検査を省く。</summary>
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

        /// <summary>シーンの入口とコントローラーの配置、公開宣言、シーン間参照を検査する。</summary>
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

        /// <summary>公開 ID の重複と、対象がコンテンツの配下にあることを検証して記録する。</summary>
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

        /// <summary>入れ子のフィールドからシーン参照を探す。マネージ参照は ID で訪問を管理して循環を避ける。</summary>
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
