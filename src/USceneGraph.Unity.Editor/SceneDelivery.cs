using System;
using UnityEditor;
using UnityEngine.SceneManagement;

namespace USceneGraph.Unity.Editor
{
    /// <summary>Addressables の Editor 連携があるときに配信設定を読み取る窓口。参照時に設定を新規作成しない。</summary>
    internal static class SceneDelivery
    {
        /// <summary>一つのシーンアセットについて照合した配信設定と問題の有無。</summary>
        internal readonly struct Info
        {
            /// <summary>配信対象のアセットを識別する GUID。</summary>
            internal readonly string Guid;

            /// <summary>グループに登録されている読み込みアドレス。</summary>
            internal readonly string Address;

            /// <summary>登録された Addressables グループ名。</summary>
            internal readonly string Group;

            /// <summary>ビルドや読み込みに影響する設定上の指摘。</summary>
            internal readonly string Issue;

            /// <summary>このアセットが配信対象に含まれているか。</summary>
            internal readonly bool Included;

            /// <summary>参照した設定をアセット本体から独立した値にまとめる。</summary>
            internal Info(string guid, string address, string group, bool included, string issue)
            {
                Guid = guid;
                Address = address;
                Group = group;
                Included = included;
                Issue = issue;
            }
        }

        /// <summary>オプションの Editor アセンブリが登録する GUID から配信設定を引く関数。</summary>
        internal static Func<string, Info> Lookup;

        /// <summary>シーンのパスから既存の配信設定を探し、利用できない場合は既定値を返す。</summary>
        internal static Info Find(string path)
        {
            if (Lookup == null || string.IsNullOrEmpty(path)) return default;
            var guid = AssetDatabase.AssetPathToGUID(path);
            return string.IsNullOrEmpty(guid) ? default : Lookup(guid);
        }

        /// <summary>Unity の Addressables Groups ウィンドウを開く。</summary>
        internal static void OpenGroups() =>
            EditorApplication.ExecuteMenuItem("Window/Asset Management/Addressables/Groups");

        /// <summary>カタログへ登録できる設定か確認し、有効なら GUID を返す。</summary>
        internal static string Require(string path)
        {
            var info = Find(path);
            var error = Check(info, path, info.Guid);
            return error == null ? info.Guid : throw new ArgumentException(error);
        }

        /// <summary>配信設定の有無、GUID、Scene List との重複と登録先の問題を調べる。</summary>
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
