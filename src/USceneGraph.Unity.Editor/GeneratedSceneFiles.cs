using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

namespace USceneGraph.Unity.Editor
{
    /// <summary>Roslyn が指摘した追加ファイルの行から、元のシーンやカタログの項目へ戻る対応表。</summary>
    [Serializable]
    internal sealed class SceneSourceMap
    {
        /// <summary>一行の検査データを生成したアセットと参照元の位置。</summary>
        [Serializable]
        internal sealed class Origin
        {
            /// <summary>診断で指定される 1 始まりの行番号。</summary>
            public int line;

            /// <summary>グラフ上で選択するシーンキー。</summary>
            public string key;

            /// <summary>この行の宣言が保存されたアセットパス。</summary>
            public string asset;

            /// <summary>宣言または参照が見つかったフィールド。</summary>
            public string field;

            /// <summary>接続先として記録するキーや公開 ID。</summary>
            public string destination;

            /// <summary>移動後もアセットを識別するための Unity の GUID。</summary>
            public string guid;
        }

        /// <summary>追加ファイルの出力順に並ぶ宣言元の一覧。</summary>
        public List<Origin> rows = new();
    }

    /// <summary>生成時とビルド時の入力、出力、対象プラットフォームを照合するための記録。</summary>
    [Serializable]
    internal sealed class SceneBuildManifest
    {
        /// <summary>マニフェストの形式とバージョン。</summary>
        public string schema = "USceneGraph/1";

        /// <summary>生成を行ったプロファイルの GUID。</summary>
        public string profile;

        /// <summary>生成に使用したカタログの識別情報。</summary>
        public string catalog;

        /// <summary>生成時のビルド対象。</summary>
        public string target;

        /// <summary>正規化した生成入力のハッシュ。</summary>
        public string inputs;

        /// <summary>検証対象となる生成物を名前順に並べた配列。</summary>
        public string[] files;

        /// <summary>各ファイルと同じ順番で記録した内容のハッシュ。</summary>
        public string[] hashes;
    }

    /// <summary>同じ入力から作った定義コード、検査用データ、行の対応表を一組として検証・保存する。</summary>
    internal sealed class GeneratedSceneFiles
    {
        /// <summary>Roslyn に渡す追加ファイルの名前。</summary>
        internal const string Snapshot = "Scenes.USceneGraph.additionalfile";

        /// <summary>型付きのシーン定義と画面操作を出力する C# ファイル名。</summary>
        internal const string Code = "SceneBindings.g.cs";

        /// <summary>診断行から元のアセットを引く対応表のファイル名。</summary>
        internal const string Sources = "SceneSources.json";

        /// <summary>全ファイルの書き込み後に更新する生成記録の名前。</summary>
        internal const string Manifest = "SceneManifest.json";

        /// <summary>生成物のバイト列を環境に依存させない BOM なしの文字コード。</summary>
        private static readonly UTF8Encoding Utf8 = new(false);

        /// <summary>既存の出力先を別プロファイルから上書きしないための識別子。</summary>
        private readonly string _profile;

        /// <summary>ファイル名と検証済みの出力バイト列の対応。</summary>
        internal readonly Dictionary<string, byte[]> Data = new(StringComparer.Ordinal);

        /// <summary>このプロファイル専用の生成先フォルダー。</summary>
        internal readonly string Folder;

        /// <summary>生成物の内容を比較する SHA-256 を小文字の十六進表記に変換する。</summary>
        internal static string Hash(byte[] bytes)
        {
            using var hash = SHA256.Create();
            return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }

        /// <summary>改行と文字コードを揃えた出力を用意し、ファイル順を固定して生成記録を作る。</summary>
        internal GeneratedSceneFiles(string folder, string profile, string catalog, string target,
            string normalized, string snapshot, string code, SceneSourceMap sources)
        {
            Folder = folder;
            _profile = profile;
            void Add(string name, string text) => Data.Add(name, Utf8.GetBytes(text.Replace("\r\n", "\n")));
            Add(Code, code);
            Add(Snapshot, snapshot);
            Add(Sources, JsonUtility.ToJson(sources, true) + "\n");
            var files = Data.Keys.OrderBy(s => s, StringComparer.Ordinal).ToArray();
            Add(Manifest, JsonUtility.ToJson(new SceneBuildManifest
            {
                profile = profile, catalog = catalog, target = target, files = files,
                inputs = Hash(Utf8.GetBytes(normalized)),
                hashes = files.Select(file => Hash(Data[file])).ToArray()
            }, true) + "\n");
        }

        /// <summary>ディスク上の生成物が今回の出力とバイト単位で同じか調べる。</summary>
        private bool Matches(string name)
        {
            var file = Path.Combine(Folder, name);
            return File.Exists(file) && File.ReadAllBytes(file).SequenceEqual(Data[name]);
        }

        /// <summary>不足または変更されたファイルを検出し、再生成が必要なときは処理を止める。</summary>
        internal void Verify()
        {
            foreach (var name in Data.Keys)
                if (!Matches(name)) throw new InvalidOperationException(
                    $"生成物が古いか不足しています。保存後に再生成してください。\n{Folder}/{name}");
        }

        /// <summary>変更のあるファイルを一時領域で検証してから置き換える。途中で失敗した場合に検出できるよう生成記録を最後に更新する。</summary>
        internal bool Write()
        {
            var changed = Data.Keys.Where(name => !Matches(name)).OrderBy(name => name == Manifest).ToArray();
            if (changed.Length == 0) return false;
            var marker = Path.Combine(Folder, Manifest);
            if (File.Exists(marker))
            {
                var previous = JsonUtility.FromJson<SceneBuildManifest>(File.ReadAllText(marker));
                if (previous?.profile != _profile || previous.schema != "USceneGraph/1")
                    throw new IOException("別のプロファイルの生成物があります。 " + Folder);
            }
            else if (Data.Keys.Any(key => File.Exists(Path.Combine(Folder, key))))
                throw new IOException("同名のファイルがあります。出力先を確認してください。 " + Folder);

            Directory.CreateDirectory(Folder);
            var pending = new List<(string Temp, string Destination)>();
            try
            {
                foreach (var name in changed)
                {
                    var destination = Path.Combine(Folder, name);
                    var temp = destination + "." + Guid.NewGuid().ToString("N") + "~";
                    pending.Add((temp, destination));
                    File.WriteAllBytes(temp, Data[name]);
                    if (!File.ReadAllBytes(temp).SequenceEqual(Data[name])) throw new IOException("Write failed: " + name);
                }
                foreach (var file in pending)
                    if (File.Exists(file.Destination)) File.Replace(file.Temp, file.Destination, null);
                    else File.Move(file.Temp, file.Destination);
                Verify();
                return true;
            }
            finally
            {
                foreach (var file in pending)
                    if (File.Exists(file.Temp)) File.Delete(file.Temp);
            }
        }
    }
}
