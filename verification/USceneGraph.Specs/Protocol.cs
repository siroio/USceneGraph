namespace USceneGraph.Specs;

internal sealed class WaitToken(Problem? error, Action release) : IDisposable
{
    public Problem? Error { get; } = error;
    public void Dispose() => release();
}

// Nodes are operation IDs. Remove one wait at a time even if the endpoints match.
internal sealed class WaitGraph
{
    private readonly Dictionary<int, (string From, string To)> _edges = [];
    private int _id;

    public WaitToken Enter(string source, string target)
    {
        IEnumerable<string> Adjacent(string node) =>
            _edges.Values.Where(e => e.From == node).Select(e => e.To).Order(StringComparer.Ordinal);
        var path = Catalog.FindPath(target, source, Adjacent);
        if (path != null)
            return new WaitToken(new Problem("USG008", [source, .. path], []), () => { });
        int id = ++_id;
        _edges.Add(id, (source, target));
        return new WaitToken(null, () => _edges.Remove(id));
    }
}

// Minimal contract for the two animations, the commit point and retirement of the losing entry.
internal sealed class Handoff
{
    private readonly Model _model;
    private readonly Ticket _from;
    private readonly Ticket _to;
    private readonly Dictionary<string, bool> _finished = [];
    public Ticket Current { get; private set; }

    public Handoff(Model model, Ticket from, Ticket to)
    {
        if (from == to || model.Resolve(from) == null || model.Resolve(to) == null)
            throw new InvalidOperationException("Two independent running entries are required");
        _model = model;
        _from = Current = from;
        _to = to;
    }

    public void Finish(string branch, bool success = true)
    {
        if (branch is not ("open" or "close")) throw new ArgumentException(nameof(branch));
        if (!_finished.TryAdd(branch, success)) return;
        if (_finished.Count == 2 && _finished.Values.All(ok => ok) && _model.Resolve(_to) != null)
            Current = _to;
    }

    public void Terminated()
    {
        if (_finished.Count != 2) throw new InvalidOperationException("Animations still in flight");
        _model.Release(Current == _to ? _from : _to);
    }
}
