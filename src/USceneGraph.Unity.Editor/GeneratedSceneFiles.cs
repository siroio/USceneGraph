using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

namespace USceneGraph.Unity.Editor
{
    [Serializable]
    internal sealed class SceneSourceMap
    {
        [Serializable]
        internal sealed class Origin
        {
            public int line;
            public string key, asset, field, destination, guid;
        }

        public List<Origin> rows = new();
    }

    [Serializable]
    internal sealed class SceneBuildManifest
    {
        public string schema = "USceneGraph/1";
        public string profile, catalog, target, inputs;
        public string[] files;
        public string[] hashes;
    }

    internal sealed class GeneratedSceneFiles
    {
        internal const string Snapshot = "Scenes.USceneGraph.additionalfile";
        internal const string Code = "SceneBindings.g.cs";
        internal const string Sources = "SceneSources.json";
        internal const string Manifest = "SceneManifest.json";
        private static readonly UTF8Encoding Utf8 = new(false);
        private readonly string _profile;
        internal readonly Dictionary<string, byte[]> Data = new(StringComparer.Ordinal);
        internal readonly string Folder;

        internal static string Hash(byte[] bytes)
        {
            using var hash = SHA256.Create();
            return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }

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

        private bool Matches(string name)
        {
            var file = Path.Combine(Folder, name);
            return File.Exists(file) && File.ReadAllBytes(file).SequenceEqual(Data[name]);
        }

        internal void Verify()
        {
            foreach (var name in Data.Keys)
                if (!Matches(name)) throw new InvalidOperationException(
                    $"生成物が古いか不足しています。保存後に再生成してください。\n{Folder}/{name}");
        }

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
                // The manifest is always last. A partial replacement fails byte-for-byte verification.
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
