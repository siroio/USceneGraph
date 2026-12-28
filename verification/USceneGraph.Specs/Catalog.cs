namespace USceneGraph.Specs;

// Line numbers refer to the review snapshot, not to the originating Unity assets.
internal sealed record Problem(string Code, string[] Path, int[] Lines);

internal sealed class Catalog
{
    private readonly Dictionary<string, List<string>> _required = new(StringComparer.Ordinal);
    private readonly Dictionary<(string From, string To), int> _lines = [];
    private string[] _order = [];
    public List<Problem> Problems { get; } = [];
    public IReadOnlyList<string> Required(string key) => _required[key];

    public string[] DependencyFirst() => Problems.Count == 0
        ? [.. _order] : throw new InvalidOperationException("Invalid catalog");

    public static Catalog Parse(string data)
    {
        var graph = new Catalog();
        var edges = new List<(string Kind, string From, string To, int Line)>();
        var lines = data.Split('\n');
        void Error(string code, int line, params string[] path) =>
            graph.Problems.Add(new Problem(code, path, [line]));

        if (lines[0].Trim() != "version 1") Error("USG009", 1, "version");
        for (int i = 1; i < lines.Length; i++)
        {
            var parts = lines[i].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) continue;
            if (parts is ["scene", var key])
            {
                if (!graph._required.TryAdd(key, [])) Error("USG009", i + 1, key);
            }
            else if (parts is ["requires" or "observe" or "route", var from, var to])
                edges.Add((parts[0], from, to, i + 1));
            else Error("USG009", i + 1, lines[i]);
        }
        if (graph._required.Count == 0) Error("USG009", 1, "empty catalog");

        foreach (var (kind, from, to, line) in edges)
        {
            if (!graph._required.ContainsKey(from) || !graph._required.ContainsKey(to))
                Error("USG003", line, from, to);
            else if (kind == "requires")
            {
                if (from == to) Error("USG002", line, from, to);
                else if (!graph._lines.TryAdd((from, to), line)) Error("USG009", line, from, to);
                else graph._required[from].Add(to);
            }
        }
        graph.Analyze();
        return graph;
    }

    // Iterative Kosaraju. The first pass also gives dependency-first order for valid inputs.
    private void Analyze()
    {
        var reverse = _required.Keys.ToDictionary(k => k, _ => new List<string>());
        foreach (var (key, deps) in _required)
        {
            deps.Sort(StringComparer.Ordinal);
            foreach (var dep in deps) reverse[dep].Add(key);
        }

        var seen = new HashSet<string>();
        var postorder = new List<string>();
        var stack = new Stack<(string Key, bool Exit)>();
        foreach (var root in _required.Keys.Order(StringComparer.Ordinal))
        {
            stack.Push((root, false));
            while (stack.TryPop(out var node))
            {
                if (node.Exit) { postorder.Add(node.Key); continue; }
                if (!seen.Add(node.Key)) continue;
                stack.Push((node.Key, true));
                var deps = _required[node.Key];
                for (int i = deps.Count - 1; i >= 0; --i) stack.Push((deps[i], false));
            }
        }
        _order = postorder.ToArray();
        seen.Clear();
        var cycles = new List<Problem>();
        foreach (var root in postorder.AsEnumerable().Reverse())
        {
            if (!seen.Add(root)) continue;
            var group = new HashSet<string> { root };
            var todo = new Stack<string>();
            todo.Push(root);
            while (todo.TryPop(out var key))
                foreach (var parent in reverse[key])
                    if (seen.Add(parent)) { group.Add(parent); todo.Push(parent); }

            if (group.Count == 1) continue;
            // An alphabetically sorted component is not necessarily a real path.
            string first = group.Min(StringComparer.Ordinal)!;
            string second = _required[first].First(group.Contains);
            var path = FindPath(second, first, n => _required[n].Where(group.Contains))!;
            string[] cycle = [first, ..path];
            int[] locations = cycle.Zip(path, (a, b) => _lines[(a, b)]).ToArray();
            cycles.Add(new Problem("USG001", cycle, locations));
        }
        Problems.AddRange(cycles.OrderBy(p => p.Path[0], StringComparer.Ordinal));
    }

    public static string[]? FindPath(string from, string to, Func<string, IEnumerable<string>> adjacent)
    {
        var previous = new Dictionary<string, string?> { [from] = null };
        var pending = new Queue<string>();
        pending.Enqueue(from);
        while (pending.TryDequeue(out var node))
        {
            if (node == to)
            {
                var path = new Stack<string>();
                for (string? p = node; p != null; p = previous[p]) path.Push(p);
                return path.ToArray();
            }
            foreach (var next in adjacent(node))
                if (previous.TryAdd(next, node)) pending.Enqueue(next);
        }
        return null;
    }
}
