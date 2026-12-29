using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;

namespace USceneGraph.Unity.Editor
{
    [InitializeOnLoad]
    internal static class AddressableGroupLookup
    {
        static AddressableGroupLookup() => SceneDelivery.Lookup = Lookup;

        private static SceneDelivery.Info Lookup(string guid)
        {
            var settings = AddressableAssetSettingsDefaultObject.GetSettings(false);
            var entry = settings ? settings.FindAssetEntry(guid, true) : null;
            if (entry == null) return default;
            var schema = entry.parentGroup?.GetSchema<BundledAssetGroupSchema>();
            string issue = !schema || !schema.IncludeInBuild ? "Addressables グループの Include In Build が必要です。" :
                !schema.IncludeGUIDInCatalog ? "Addressables グループの Include GUIDs in Catalog が必要です。" : null;
            return new SceneDelivery.Info(guid, schema && schema.IncludeAddressInCatalog ? entry.address : null,
                entry.parentGroup?.Name, schema && schema.IncludeInBuild, issue);
        }
    }
}
