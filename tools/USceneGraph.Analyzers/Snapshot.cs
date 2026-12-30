using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis.Text;

namespace USceneGraph.Analyzers
{
    /// <summary>アセンブリ間の辺も含む解析用カタログ。呼び出し検査では構築済みの索引を参照する。</summary>
    internal sealed class Snapshot
    {
        /// <summary>診断コードと詳細、関連する入力行の組。</summary>
        internal readonly List<(string Code, string Detail, int[] Lines)> Issues = new();

        /// <summary>SceneManager に指定できるパスと短縮名。</summary>
        private readonly HashSet<string> _assets = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>大文字小文字を区別して調べる Addressables の GUID とアドレス。</summary>
        private readonly HashSet<string> _locations = new(StringComparer.Ordinal);

        /// <summary>定数が管理対象のアドレスか調べる。</summary>
        internal bool IsLocation(object? asset) => asset is string key && _locations.Contains(key);

        /// <summary>管理対象に登録されたビルド番号。</summary>
        private readonly HashSet<int> _buildIndices = new();

        /// <summary>定数が管理対象のビルド番号、パスまたは名前か調べる。</summary>
        internal bool IsManaged(object? asset) =>
            asset is int index ? _buildIndices.Contains(index) :
            asset is string name && _assets.Contains(name.Replace('\\', '/'));

        /// <summary>追加ファイルを行単位で解析し、シーン一覧が確定した後に参照先を検証する。</summary>
        internal Snapshot(SourceText text, CancellationToken token)
        {
            var required = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var links = new List<(string Kind, string From, string To, int Line)>();
            var assets = new HashSet<string>(StringComparer.Ordinal);
            var guids = new HashSet<Guid>();
            if (text.Lines[0].ToString().Trim() != "version 1") Error("USG009", 0, "version");
            for (int i = 1; i < text.Lines.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var row = text.Lines[i].ToString();
                var tokens = row.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (tokens.Length == 0) continue;
                if (tokens.Length == 2 && tokens[0] == "scene")
                {
                    if (required.ContainsKey(tokens[1])) Error("USG009", i, tokens[1]);
                    else required.Add(tokens[1], new List<string>());
                }
                else if (tokens.Length == 3 && tokens[0] is "requires" or "observe" or "route" or "service")
                    links.Add((tokens[0], tokens[1], tokens[2], i));
                else if ((tokens.Length == 4 && tokens[0] == "asset") ||
                    (tokens.Length is 4 or 5 && tokens[0] == "addressable"))
                {
                    if (RegisterAsset(tokens, assets, guids))
                        links.Add(("asset", tokens[1], tokens[1], i));
                    else
                        Error("USG009", i, row);
                }
                else Error("USG009", i, row);
            }
            ValidateLinks(required, links, token);
        }

        /// <summary>診断に対応する入力行を記録する。</summary>
        private void Error(string code, int line, string detail) => Issues.Add((code, detail, new[] { line }));

        /// <summary>ビルド番号またはアドレスと、シーンを直接指定できるパスや短縮名を登録する。</summary>
        private bool RegisterAsset(string[] tokens, HashSet<string> assets, HashSet<Guid> guids)
        {
            bool valid;
            if (tokens[0] == "asset")
                valid = int.TryParse(tokens[2], NumberStyles.None, CultureInfo.InvariantCulture, out var index)
                    && _buildIndices.Add(index);
            else
            {
                valid = Guid.TryParseExact(tokens[2], "N", out var guid) && guid != Guid.Empty && guids.Add(guid);
                if (valid)
                {
                    _locations.Add(tokens[2]);
                    if (tokens.Length == 5) _locations.Add(Uri.UnescapeDataString(tokens[4]));
                }
            }
            string path = Uri.UnescapeDataString(tokens[3]);
            if (!valid || !assets.Add(tokens[1]) ||
                !path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase) || !_assets.Add(path))
                return false;
            var shortPath = path.Substring(0, path.Length - 6);
            _assets.Add(shortPath);
            _assets.Add(shortPath.Substring(shortPath.LastIndexOf('/') + 1));
            if (shortPath.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
                _assets.Add(shortPath.Substring(7));
            return true;
        }

        /// <summary>未登録の端点を除外し、必須サービスの所有関係と必須依存の循環を検査する。</summary>
        private void ValidateLinks(Dictionary<string, List<string>> required,
            List<(string Kind, string From, string To, int Line)> links, CancellationToken token)
        {
            var lines = new Dictionary<(string From, string To), int>();
            if (required.Count == 0) Error("USG009", 0, "empty catalog");
            foreach (var (kind, from, to, line) in links)
            {
                if (!required.ContainsKey(from) || !required.ContainsKey(to))
                    Error("USG003", line, from + " -> " + to);
                else if (kind == "requires")
                {
                    if (from == to) Error("USG002", line, from);
                    else if (lines.ContainsKey((from, to))) Error("USG009", line, from + " -> " + to);
                    else
                    {
                        required[from].Add(to);
                        lines.Add((from, to), line);
                    }
                }
            }
            foreach (var (kind, from, to, line) in links)
                if (kind == "service" && required.ContainsKey(from) && required.ContainsKey(to) && !lines.ContainsKey((from, to)))
                    Error("USG007", line, from + " -> " + to);
            token.ThrowIfCancellationRequested();
            foreach (var edges in required.Values) edges.Sort(StringComparer.Ordinal);
            var keys = required.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
            DependencyOrder.Compute(keys, required, StringComparer.Ordinal, path =>
            {
                token.ThrowIfCancellationRequested();
                var locations = new int[path.Length - 1];
                for (int i = 0; i < locations.Length; i++) locations[i] = lines[(path[i], path[i + 1])];
                Issues.Add(("USG001", string.Join(" -> ", path.Select(Uri.UnescapeDataString)), locations));
            });
        }
    }
}
