using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using USceneGraph.Fixtures;
using USceneGraph.Unity;
using USceneGraph.Unity.Editor;

namespace USceneGraph.Tests
{
    // Only used to author the dedicated integration-test project's saved scenes.
    public static class FixtureBuilder
    {
        public static void Create()
        {
            if (!Application.isBatchMode) throw new System.InvalidOperationException("Use a clean batch Editor.");
            var paths = new[] { Paths.Bootstrap, Paths.Terrain, Paths.East, Paths.West,
                Paths.Audio, Paths.Missing, Paths.Duplicate, Paths.Plain };
            foreach (var path in paths)
            {
                if (File.Exists(path)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                if (path == Paths.Bootstrap || path == Paths.Missing)
                    new GameObject("Unmanaged");
                else
                {
                    CreateEntry(path);
                    if (path == Paths.Duplicate) CreateEntry(path);
                }
                if (!EditorSceneManager.SaveScene(scene, path))
                    throw new IOException("Cannot save " + path);
            }
            AssetDatabase.Refresh();
            EditorBuildSettings.scenes = paths.Select(p => new EditorBuildSettingsScene(p, true)).ToArray();
            EditorSceneManager.OpenScene(Paths.Bootstrap);
        }

        public static void CreateGraphAssets()
        {
            if (!Application.isBatchMode) throw new System.InvalidOperationException("Use a clean batch Editor.");
            if (!File.Exists(Paths.GraphCatalog))
            {
                var catalog = ScriptableObject.CreateInstance<SceneCatalogAsset>();
                var source = Paths.Catalog();
                catalog.scenes = new[] { "A", "B", "Terrain", "Audio" }.Select(key =>
                    new SceneCatalogAsset.Entry(key, source[key].AssetId,
                        source[key].Requires.Select(dep => dep.Value).ToArray())).ToArray();
                AssetDatabase.CreateAsset(catalog, Paths.GraphCatalog);
                AssetDatabase.SaveAssets();
            }

            var scene = EditorSceneManager.OpenScene(Paths.East);
            var door = scene.GetRootGameObjects().Single().transform.Find("Content/Door").gameObject;
            if (!door.GetComponent<DoorLink>())
            {
                var link = new SerializedObject(door.AddComponent<DoorLink>());
                var destination = link.FindProperty("destination");
                destination.FindPropertyRelative("sceneKey").stringValue = "B";
                destination.FindPropertyRelative("exportId").stringValue = "Door";
                link.ApplyModifiedPropertiesWithoutUndo();
                if (!EditorSceneManager.SaveScene(scene)) throw new IOException(Paths.East);
            }
            EditorSceneManager.OpenScene(Paths.Bootstrap);
        }

        public static void CreatePreloadCatalog()
        {
            if (!Application.isBatchMode) throw new System.InvalidOperationException("Use a clean batch Editor.");
            if (File.Exists(Paths.PreloadCatalog)) return;
            var asset = ScriptableObject.CreateInstance<SceneCatalogAsset>();
            AssetDatabase.CreateAsset(asset, Paths.PreloadCatalog);
            var edit = new SceneGraphAuthoring(asset);
            SceneAsset Scene(string path) => AssetDatabase.LoadAssetAtPath<SceneAsset>(path);
            edit.AddScene(Scene(Paths.East), Vector2.zero, "A");
            edit.AddScene(Scene(Paths.West), new Vector2(370, 220), "B");
            edit.AddScene(Scene(Paths.Terrain), new Vector2(800, 0));
            edit.AddScene(Scene(Paths.Audio), new Vector2(800, 480));
            edit.SetGroup(new[] { "A", "B" }, "World");
            edit.SetGroup(new[] { "Terrain", "Audio" }, "Common");
            edit.Connect("A", "Terrain", SceneLink.Required);
            edit.Connect("B", "Terrain", SceneLink.Required);
            edit.Connect("A", "B", SceneLink.Preload);
            edit.Connect("B", "Audio", SceneLink.Preload);
            edit.SetEstimate("A", 8, 5);
            edit.SetEstimate("B", 8, 5);
            edit.SetEstimate("Terrain", 32, 0);
            edit.SetEstimate("Audio", 3, 0);
            edit.SetLimits(2, 2, 16);
            edit.SetTestStartScene(Scene(Paths.Bootstrap));
            edit.Save();
        }

        public static void CreateWorldWorkset()
        {
            if (!Application.isBatchMode) throw new System.InvalidOperationException("Use a clean batch Editor.");
            if (File.Exists(Paths.WorldWorkset)) return;
            var set = ScriptableObject.CreateInstance<SceneWorkset>();
            set.catalog = AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>(Paths.PreloadCatalog);
            set.scenes = new[] { Paths.East, Paths.West }.Select(AssetDatabase.LoadAssetAtPath<SceneAsset>).ToArray();
            set.activeScene = set.scenes[1];
            if (!set.catalog || set.scenes.Any(s => !s)) throw new IOException("Build World.asset and its scenes first.");
            AssetDatabase.CreateAsset(set, Paths.WorldWorkset);
            AssetDatabase.SaveAssetIfDirty(set);
        }

        private static void CreateEntry(string path)
        {
            var entry = new GameObject("Entry", typeof(SceneEntry));
            if (path != Paths.Plain) entry.AddComponent<FixtureController>();
            var content = new GameObject("Content", typeof(ContentProbe));
            content.transform.SetParent(entry.transform, false);
            var door = new GameObject("Door");
            door.transform.SetParent(content.transform, false);
            if (path == Paths.Audio) content.AddComponent<AudioSource>().playOnAwake = false;
            var data = new SerializedObject(entry.GetComponent<SceneEntry>());
            data.FindProperty("contentRoot").objectReferenceValue = content;
            var objects = data.FindProperty("objects");
            objects.arraySize = 2;
            Assign(objects.GetArrayElementAtIndex(0), "Root", content, true);
            Assign(objects.GetArrayElementAtIndex(1), "Door", door, false);
            data.ApplyModifiedPropertiesWithoutUndo();
        }

        private static void Assign(SerializedProperty obj, string id, GameObject target, bool required)
        {
            obj.FindPropertyRelative("id").stringValue = id;
            obj.FindPropertyRelative("target").objectReferenceValue = target;
            obj.FindPropertyRelative("required").boolValue = required;
        }
    }
}
