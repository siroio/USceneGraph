using System;
using UnityEditor;
using UnityEngine.SceneManagement;

namespace USceneGraph.Unity.Editor
{
    // Filled by the optional Addressables editor assembly. Reading does not create project settings.
    internal static class SceneDelivery
    {
        internal readonly struct Info
        {
            internal readonly string Guid, Address, Group, Issue;
            internal readonly bool Included;
            internal Info(string guid, string address, string group, bool included, string issue)
            {
                Guid = guid;
                Address = address;
                Group = group;
                Included = included;
                Issue = issue;
            }
        }

        internal static Func<string, Info> Lookup;

        internal static Info Find(string path)
        {
            if (Lookup == null || string.IsNullOrEmpty(path)) return default;
            var guid = AssetDatabase.AssetPathToGUID(path);
            return string.IsNullOrEmpty(guid) ? default : Lookup(guid);
        }

        internal static void OpenGroups() =>
            EditorApplication.ExecuteMenuItem("Window/Asset Management/Addressables/Groups");

        internal static string Require(string path)
        {
            var info = Find(path);
            var error = Check(info, path, info.Guid);
            return error == null ? info.Guid : throw new ArgumentException(error);
        }

        internal static string Check(Info info, string path, string guid)
        {
            if (Lookup == null) return "Addressables 2.9.1 以降の互換パッケージが必要です。";
            if (string.IsNullOrEmpty(info.Guid)) return "Addressables Groups にシーンを登録してください。";
            if (info.Guid != guid) return "GUID が一致しません。Addressables を再設定してください。";
            if (SceneUtility.GetBuildIndexByScenePath(path) >= 0)
                return "Scene List と Addressables への二重登録です。";
            return info.Issue;
        }
    }
}
