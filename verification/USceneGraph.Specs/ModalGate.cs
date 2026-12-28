namespace USceneGraph.Specs;

internal enum Reply { Answered, OwnerEnded, Dismissed, DependencyLost }
internal sealed class Opening(Scope owner)
{
    public Scope Owner { get; } = owner;
}

internal sealed class Dialog(Scope owner)
{
    public Scope Owner { get; } = owner;
    public Reply? InvalidatedBy { get; internal set; }
    public Reply? Result { get; internal set; }
}

// One event per method. Showing is split into two events so input and owner loss can race it.
internal sealed class ModalGate
{
    private readonly HashSet<Scope> _ended = [];
    private Opening? _opening;
    public List<Dialog> Stack { get; } = [];
    public List<Dialog> Completed { get; } = [];
    public Dialog? Top => Stack.LastOrDefault();

    private bool Ended(Scope owner)
    {
        for (var p = owner; p != null; p = p.Parent)
            if (_ended.Contains(p)) return true;
        return false;
    }

    public Opening? Begin(Scope owner)
    {
        if (_opening != null || Ended(owner)) return null;
        return _opening = new Opening(owner);
    }

    public Dialog? Shown(Opening attempt)
    {
        if (attempt != _opening) return null;
        _opening = null;
        if (RetireInvalidated() || Ended(attempt.Owner)) return null;
        var dialog = new Dialog(attempt.Owner);
        Stack.Add(dialog);
        return dialog;
    }

    public bool Answer(Dialog dialog)
    {
        if (_opening != null || Top != dialog) return false;
        Pop(Reply.Answered);
        return true;
    }

    public void DependencyLost(Dialog dialog) => InvalidateFrom(Stack.IndexOf(dialog), Reply.DependencyLost);

    public void End(Scope owner)
    {
        _ended.Add(owner);
        InvalidateFrom(Stack.FindIndex(d => Ended(d.Owner)), Reply.OwnerEnded);
    }

    private void InvalidateFrom(int index, Reply cause)
    {
        if (index < 0) return;
        for (int i = index; i < Stack.Count; ++i) Stack[i].InvalidatedBy ??= cause;
        if (_opening == null) RetireInvalidated();
    }

    private bool RetireInvalidated()
    {
        int count = Stack.Count;
        while (Top?.InvalidatedBy is { } cause) Pop(cause);
        return Stack.Count != count;
    }

    public void Reset(bool committed)
    {
        if (_opening != null || !committed) return;
        while (Stack.Count > 0) Pop(Reply.Dismissed);
    }

    private void Pop(Reply reply)
    {
        var dialog = Stack[^1];
        Stack.RemoveAt(Stack.Count - 1);
        dialog.Result = reply;
        Completed.Add(dialog);
    }
}
