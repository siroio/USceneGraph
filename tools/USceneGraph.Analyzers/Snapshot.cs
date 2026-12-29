using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis.Text;

namespace USceneGraph.Analyzers
{
    /// <summary>A complete project graph, including edges across assembly boundaries.</summary>
    internal sealed class Snapshot
    {
        internal readonly List<(string Code, string Detail, int[] Lines)> Issues = new();
        private readonly HashSet<string> _assets = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<int> _buildIndices = new();

        internal bool IsManaged(object? asset) =>
            asset is int index ? _buildIndices.Contains(index) :
            asset is string name && _assets.Contains(name.Replace('\\', '/'));

        internal Snapshot(SourceText text, CancellationToken token)
        {
            var required = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var lines = new Dictionary<(string From, string To), int>();
            var links = new List<(string Kind, string From, string To, int Line)>();
            var assets = new HashSet<string>(StringComparer.Ordinal);
            void Error(string code, int line, string detail) => Issues.Add((code, detail, new[] { line }));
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
                else if (tokens.Length == 4 && tokens[0] == "asset" &&
                    int.TryParse(tokens[2], NumberStyles.None, CultureInfo.InvariantCulture, out int index))
                {
                    string path = Uri.UnescapeDataString(tokens[3]);
                    if (!assets.Add(tokens[1]) || !_buildIndices.Add(index) ||
                        !path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase) || !_assets.Add(path))
                    {
                        Error("USG009", i, row);
                        continue;
                    }
                    var shortPath = path.Substring(0, path.Length - 6);
                    _assets.Add(shortPath);
                    _assets.Add(shortPath.Substring(shortPath.LastIndexOf('/') + 1));
                    if (shortPath.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
                        _assets.Add(shortPath.Substring(7));
                    links.Add(("asset", tokens[1], tokens[1], i));
                }
                else Error("USG009", i, row);
            }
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
