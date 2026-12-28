namespace USceneGraph.Specs;

internal enum Mode { None, Hold, Run }
internal enum Phase { Absent, Loading, Held, Starting, Active, Stopping, Unloading, Quarantined }
internal enum Outcome { Pending, Granted, Released, Cancelled, Failed, Lost }
internal sealed record Operation(object Runtime, int Id, string Key, int Generation, Phase Kind);
internal readonly record struct Handle(object Runtime, int Lease, int Generation, int Activation);
internal sealed class Scope(string label, Scope? parent = null)
{
    public string Label { get; } = label;
    public Scope? Parent { get; } = parent;
    public string Path => Parent == null ? Label : $"{Parent.Path}/{Label}";
}
internal sealed class Ticket(Scope owner, string key, Mode mode, int id)
{
    public Scope Owner { get; } = owner;
    public string Key { get; } = key;
    public Mode Mode { get; } = mode;
    public int Id { get; } = id;
    public Outcome Result { get; internal set; }
}
internal sealed class Model
{
    private sealed class Slot(string key)
    {
        public string Key { get; } = key;
        public Phase Phase;
        public Operation? Work;
        public Phase FailedWork;
        public bool Isolated;
        public int Generation;
        public int Activation;
        public Mode Target;
        public readonly List<(Slot Parent, Mode Mode)> Parents = [];

        // Even an orphaned native operation can still touch its dependencies.
        public Mode ChildDemand => Phase switch
        {
            Phase.Unloading => Mode.Hold,
            Phase.Quarantined => FailedWork == Phase.Stopping ? Mode.Run : Mode.Hold,
            Phase.Active or Phase.Starting or Phase.Stopping => Mode.Run,
            Phase.Held or Phase.Loading when Target == Mode.None => Mode.Hold,
            _ => Target
        };
    }

    private readonly object _runtime = new();
    private readonly Catalog _catalog;
    private readonly Dictionary<string, Slot> _slots;
    private readonly Slot[] _dependencyFirst;
    private readonly HashSet<Scope> _closed = [];
    private readonly List<Ticket> _requests = [];
    private readonly HashSet<string> _recovering = [];
    private string? _missing;

    public Model(string text)
    {
        _catalog = Catalog.Parse(text);
        _dependencyFirst = _catalog.DependencyFirst().Select(k => new Slot(k)).ToArray();
        _slots = _dependencyFirst.ToDictionary(s => s.Key);
    }

    public IEnumerable<Operation> Operations => _dependencyFirst.Select(s => s.Work).OfType<Operation>();
    public List<Operation> Begun { get; } = [];
    private IEnumerable<(string Text, bool Granted)> Sources(string key)
    {
        var slot = _slots[key];
        foreach (var t in _requests)
            if (t.Key == key && t.Result is Outcome.Pending or Outcome.Granted)
                yield return ($"{t.Owner.Path} #{t.Id} {t.Mode}", t.Result == Outcome.Granted);

        foreach (var (parent, mode) in slot.Parents)
        {
            // A loaded parent retains its existing lease while the dependency is being upgraded.
            var loaded = parent.Phase != Phase.Absent;
            var generation = loaded ? parent.Generation : parent.Generation + 1;
            yield return ($"{parent.Key}@{generation} {mode}", loaded || Meets(slot, mode));
        }
    }

    public string[] Explain(string key) =>
        Sources(key).Select(s => s.Granted ? s.Text : s.Text + " (pending)").ToArray();
    public int Owners(string key) => Sources(key).Count(s => s.Granted);
    public int Loads(string key) => _slots[key].Generation;
    public Phase State(string key) => _slots[key].Phase;

    public Ticket Acquire(Scope owner, string key, Mode mode)
    {
        if (!_slots.ContainsKey(key) || mode is not (Mode.Run or Mode.Hold))
            throw new ArgumentException("Unknown scene or mode");
        for (var p = owner; p != null; p = p.Parent)
            if (_closed.Contains(p)) throw new InvalidOperationException("Scope closed");
        if (_recovering.Contains(key) || _slots.Values.Any(s =>
                s.Isolated && DependsOn(key, s.Key)))
            throw new InvalidOperationException("Scene unavailable");

        var ticket = new Ticket(owner, key, mode, _requests.Count + 1);
        _requests.Add(ticket);
        Reconcile();
        return ticket;
    }

    public void Cancel(Ticket ticket) => End(ticket, Outcome.Pending, Outcome.Cancelled);
    public void Release(Ticket ticket) => End(ticket, Outcome.Granted, Outcome.Released);

    private void End(Ticket ticket, Outcome from, Outcome to)
    {
        if (ticket.Result != from || !_requests.Contains(ticket)) return;
        ticket.Result = to;
        Reconcile();
    }

    public void Close(Scope owner)
    {
        if (!_closed.Add(owner)) return;
        foreach (var ticket in _requests)
        {
            for (var p = ticket.Owner; p != null; p = p.Parent)
            {
                if (p != owner) continue;
                if (ticket.Result == Outcome.Pending) ticket.Result = Outcome.Cancelled;
                if (ticket.Result == Outcome.Granted) ticket.Result = Outcome.Released;
                break;
            }
        }
        Reconcile();
    }

    public Handle? Resolve(Ticket ticket)
    {
        if (ticket.Result != Outcome.Granted || ticket.Mode != Mode.Run || !_requests.Contains(ticket))
            return null;
        var slot = _slots[ticket.Key];
        return slot.Phase == Phase.Active ? new Handle(_runtime, ticket.Id, slot.Generation, slot.Activation) : null;
    }

    public bool Valid(Handle handle) =>
        handle.Lease > 0 && handle.Lease <= _requests.Count && Resolve(_requests[handle.Lease - 1]) == handle;

    private bool DependsOn(string key, string dependency) =>
        Catalog.FindPath(key, dependency, _catalog.Required) != null;

    // This scenario injects an external loss into a settled graph only.
    public void ExternalLoss(string key)
    {
        if (Operations.Any() || State(key) is not (Phase.Held or Phase.Active))
            throw new InvalidOperationException("External loss requires a settled, loaded graph");
        _missing = key;
        foreach (var slot in _dependencyFirst)
            if (DependsOn(slot.Key, key)) _recovering.Add(slot.Key);
        foreach (var ticket in _requests)
            if (ticket.Result == Outcome.Granted && _recovering.Contains(ticket.Key))
                ticket.Result = Outcome.Lost;
        _slots[key].Phase = Phase.Absent;
        Reconcile();
    }

    // Recompute the DAG for clarity. This is a specification, not a per-frame algorithm.
    private void Reconcile()
    {
        if (_recovering.Count > 0 && _recovering.All(k => State(k) == Phase.Absent))
        {
            _recovering.Clear();
            _missing = null;
        }
        foreach (var slot in _dependencyFirst)
        {
            slot.Target = Mode.None;
            slot.Parents.Clear();
        }

        void Demand(Slot slot, Mode mode, Slot? parent = null)
        {
            if (mode == Mode.None || slot.Key == _missing) return;
            if (mode > slot.Target) slot.Target = mode;
            if (parent != null) slot.Parents.Add((parent, mode));
        }

        foreach (var t in _requests)
            if (t.Result is Outcome.Pending or Outcome.Granted)
                Demand(_slots[t.Key], t.Mode);

        // Every direct parent contributes once, independent of the number of its own owners.
        for (int i = _dependencyFirst.Length - 1; i >= 0; i--)
        {
            var parent = _dependencyFirst[i];
            foreach (string dependency in _catalog.Required(parent.Key))
                Demand(_slots[dependency], parent.ChildDemand, parent);
        }

        bool loadSlotFree = !Operations.Any(op => op.Kind == Phase.Loading);
        foreach (var slot in _dependencyFirst)
        {
            if (slot.Work != null || slot.Phase == Phase.Quarantined) continue;
            bool prepared = _catalog.Required(slot.Key).All(dep => Meets(_slots[dep], slot.Target));
            switch (slot.Phase)
            {
                case Phase.Absent when slot.Target != Mode.None && prepared && loadSlotFree:
                    slot.Generation++;
                    Begin(slot, Phase.Loading);
                    loadSlotFree = false;
                    break;
                case Phase.Held when slot.Target == Mode.Run && prepared:
                    Begin(slot, Phase.Starting);
                    break;
                case Phase.Held when slot.Target == Mode.None:
                    Begin(slot, Phase.Unloading);
                    break;
                case Phase.Active when slot.Target != Mode.Run:
                    Begin(slot, Phase.Stopping);
                    break;
            }
        }

        foreach (var t in _requests)
            if (t.Result == Outcome.Pending && Meets(_slots[t.Key], t.Mode))
                t.Result = Outcome.Granted;
    }

    private static bool Meets(Slot slot, Mode mode) =>
        slot.Phase == Phase.Active || (slot.Phase == Phase.Held && mode == Mode.Hold);

    private void Begin(Slot slot, Phase phase)
    {
        slot.Phase = phase;
        slot.Work = new Operation(_runtime, Begun.Count + 1, slot.Key, slot.Generation, phase);
        Begun.Add(slot.Work);
    }

    public void Retry(string key)
    {
        var slot = _slots[key];
        if (slot.Phase != Phase.Quarantined) throw new InvalidOperationException("No failed cleanup");
        Begin(slot, slot.FailedWork);
        Reconcile();
    }

    public void Finish(string key, Phase phase, bool success = true) =>
        Complete(Operations.Single(o => o.Key == key && o.Kind == phase), success);

    public bool Complete(Operation operation, bool success = true)
    {
        if (operation.Runtime != _runtime || !_slots.TryGetValue(operation.Key, out var slot) ||
            slot.Work != operation) return false;
        slot.Work = null;
        if (success)
        {
            slot.Phase = operation.Kind switch
            {
                Phase.Loading or Phase.Stopping => Phase.Held,
                Phase.Starting => Phase.Active,
                Phase.Unloading => Phase.Absent,
                _ => throw new InvalidOperationException()
            };
            if (slot.Phase == Phase.Active) slot.Activation++;
            if (slot.Phase == Phase.Absent) slot.Isolated = false;
        }
        else
        {
            // Failed start here means compensation successfully restored the held state.
            slot.FailedWork = operation.Kind;
            slot.Phase = operation.Kind switch
            {
                Phase.Loading => Phase.Absent,
                Phase.Starting => Phase.Held,
                _ => Phase.Quarantined
            };
            if (slot.Phase == Phase.Quarantined) slot.Isolated = true;
            foreach (var t in _requests)
            {
                if (t.Result is not (Outcome.Pending or Outcome.Granted) || !DependsOn(t.Key, slot.Key)) continue;
                if (operation.Kind == Phase.Starting && t.Mode == Mode.Hold) continue;
                t.Result = t.Result == Outcome.Pending ? Outcome.Failed : Outcome.Lost;
            }
        }
        Reconcile();
        return true;
    }

    public void Drain()
    {
        int budget = _slots.Count * 8;
        while (Operations.FirstOrDefault() is { } op)
        {
            if (--budget < 0) throw new InvalidOperationException("No convergence");
            Complete(op);
        }
        if (_requests.Any(t => t.Result == Outcome.Pending))
            throw new InvalidOperationException("No runnable work for a pending request");
    }
}
