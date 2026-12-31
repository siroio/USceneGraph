// Imported only into the isolated Addressables test project.
using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEngine;
using UnityEngine.SceneManagement;
using USceneGraph.Fixtures;
using USceneGraph.Unity;
using USceneGraph.Unity.Editor;

namespace USceneGraph.PackageProbe
{
    public static class Builder
    {
        public static void Setup()
        {
            if (!Application.isBatchMode || !TestDesktop.IsolatedRun())
                throw new InvalidOperationException("Requires the isolated test desktop.");
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(SceneEntry).Assembly);
            Debug.Log($"USG-TEST delivery UPM {package.name}@{package.version} source={package.source}");
            var profile = AssetDatabase.LoadAssetAtPath<SceneGenerationProfile>(Paths.Profile);
            var catalog = profile.catalog;
            var edit = new SceneGraphAuthoring(catalog);
            var settings = AddressableAssetSettingsDefaultObject.GetSettings(true);
            settings.BuildAddressablesWithPlayerBuild = AddressableAssetSettings.PlayerBuildOption.BuildWithPlayer;
            var group = settings.DefaultGroup;
            var schema = group.GetSchema<BundledAssetGroupSchema>();
            schema.IncludeGUIDInCatalog = true;
            schema.IncludeAddressInCatalog = true;
            schema.IncludeInBuild = true;
            schema.BundleMode = BundledAssetGroupSchema.BundlePackingMode.PackSeparately;
            EditorUtility.SetDirty(settings);
            EditorUtility.SetDirty(schema);

            void Register(string key, string folder, string fileName, string address)
            {
                string path = "Assets/Scenes/" + folder + "/" + fileName + ".unity";
                if (!AssetDatabase.IsValidFolder("Assets/Scenes/" + folder)) AssetDatabase.CreateFolder("Assets/Scenes", folder);
                if (!File.Exists(path) && !AssetDatabase.CopyAsset(Paths.Plain, path)) throw new IOException(path);
                string guid = AssetDatabase.AssetPathToGUID(path);
                var item = settings.CreateOrMoveEntry(guid, group);
                item.address = address;
                if (SceneUtility.GetBuildIndexByScenePath(path) >= 0) throw new InvalidOperationException("Duplicate source.");
                if (catalog.scenes.All(s => s.key != key))
                {
                    edit.AddScene(AssetDatabase.LoadAssetAtPath<SceneAsset>(path), Vector2.zero, key);
                    edit.Connect(key, "Terrain", SceneLink.Required);
                    edit.SetEstimate(key, 2, 0);
                }
                if (catalog.scenes.Single(s => s.key == key).addressableGuid != guid)
                    throw new InvalidOperationException("Automatic registration failed for " + key);
            }

            foreach (var side in new[] { "East", "West" })
            {
                string key = "Pack" + side;
                Register(key, key, "Area", "world " + side);
                edit.SetAddressable(key, false);
                edit.SetAddressable(key, true);
            }

            for (int i = 0; i < 64; i++)
            {
                string cell = "Cell" + i;
                Register(cell, "Packed", cell, "world/" + cell);
                CellContent.Populate(i);
            }

            settings.SetDirty(AddressableAssetSettings.ModificationEvent.EntryModified, null, true, true);
            AssetDatabase.SaveAssets();
            edit.SetAddressable("PackWest", false);
            edit.SetDebugOnly("PackWest", true);
            edit.Save();
            try
            {
                SceneGraphGenerator.Generate(profile);
                throw new InvalidOperationException("A debug-only bundle would ship.");
            }
            catch (ArgumentException error) when (error.Message.Contains("Addressables"))
            {
                Debug.Log("USG-TEST rejected debug-only scene in a shipped group");
            }
            edit.SetDebugOnly("PackWest", false);
            edit.SetAddressable("PackWest", true);
            edit.Save();
            schema.IncludeGUIDInCatalog = false;
            try
            {
                try
                {
                    SceneGraphGenerator.Generate(profile);
                    throw new InvalidOperationException("An unusable group was accepted.");
                }
                catch (InvalidOperationException error) when (error.Message.Contains("Include GUID"))
                {
                    Debug.Log("USG-TEST rejected a group with GUID lookup disabled");
                }
            }
            finally
            {
                schema.IncludeGUIDInCatalog = true;
                EditorUtility.SetDirty(schema);
                AssetDatabase.SaveAssets();
            }
            SceneGraphGenerator.Generate(profile);
            SceneGraphGenerator.Verify(profile, EditorUserBuildSettings.activeBuildTarget, false);
            Debug.Log("USG-TEST two addressable scenes prepared plus 64 streamed cells via Unity groups");
        }
    }
}
