using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;

namespace USceneGraph.Unity.Editor
{
    /// <summary>Editor のカタログ検証で Addressables のグループとビルド設定を調べる。</summary>
    [InitializeOnLoad]
    internal static class AddressableGroupLookup
    {
        /// <summary>オプションの検索処理をエディターの初期化時に登録する。</summary>
        static AddressableGroupLookup() => SceneDelivery.Lookup = Lookup;

        /// <summary>GUID に対応するエントリーを探し、ビルド対象とカタログへの GUID 登録を確認する。</summary>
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
