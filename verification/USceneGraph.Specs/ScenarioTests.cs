using static USceneGraph.Specs.Mode;
using static USceneGraph.Specs.Phase;

namespace USceneGraph.Specs;

internal sealed class ScenarioTests
{
    [Test]
    public void ExplainTownChecksAndPrintsTheOwnerTrail()
    {
        var m = new Model(OwnershipTests.Towns);
        var play = new Scope("Play");
        var world = new Scope("World", play);
        var quest = new Scope("Quest42", play);
        var a = m.Acquire(world, "A", Run);
        var q = m.Acquire(quest, "A", Hold);
        var b = m.Acquire(world, "B", Run);
        m.Drain();

        void Show(string action, Phase phase, params string[] edges)
        {
            var parents = m.Explain("Terrain");
            TestContext.Out.WriteLine($"{action} | Terrain {m.State("Terrain")} | {string.Join(", ", parents)}");
            Assert.AreEqual(phase, m.State("Terrain"));
            Assert.That(parents, Is.EquivalentTo(edges));
        }

        Assert.That(m.Explain("A"), Is.EquivalentTo(new[] { "Play/World #1 Run", "Play/Quest42 #2 Hold" }));
        Show("A + B", Active, "A@1 Run", "B@1 Run");
        m.Release(a);
        m.Drain();
        Show("leave A", Active, "A@1 Hold", "B@1 Run");
        m.Release(b);
        m.Drain();
        Show("leave B", Held, "A@1 Hold");
        m.Release(q);
        m.Drain();
        Show("quest complete", Absent);
    }

    [Test]
    public void LosingGroundAfterWorldAndDebugExitRevokesTheQuestAndLeavesAudioRunning()
    {
        var m = new Model(OwnershipTests.Towns);
        var app = new Scope("App");
        var play = new Scope("Play", app);
        var world = new Scope("World", play);
        var quest = new Scope("Quest42", play);
        var debug = new Scope("Debug", app);
        var audio = m.Acquire(app, "Audio", Run);
        var player = m.Acquire(world, "A", Run);
        var door = m.Acquire(quest, "A", Run);
        m.Acquire(debug, "A", Hold);
        m.Drain();
        var handle = m.Resolve(door)!.Value;
        m.Close(debug);
        m.Close(world);
        m.Drain();
        Assert.AreEqual(Outcome.Released, player.Result);
        Assert.True(m.Valid(handle));
        Assert.That(m.Explain("A"), Is.EqualTo(new[] { "App/Play/Quest42 #3 Run" }));
        Assert.AreEqual(1, m.Loads("A"));

        m.ExternalLoss("Terrain");
        Assert.False(m.Valid(handle));
        Assert.AreEqual(Outcome.Lost, door.Result);
        Assert.Throws<InvalidOperationException>(() => m.Acquire(quest, "A", Run));
        m.Drain();
        Assert.AreEqual(Absent, m.State("A"));
        var recovered = m.Acquire(quest, "A", Run);
        m.Drain();
        Assert.False(m.Valid(handle));
        Assert.NotNull(m.Resolve(recovered));
        Assert.AreEqual(2, m.Loads("Terrain"));

        m.Close(play);
        m.Drain();
        Assert.AreEqual(Absent, m.State("A"));
        Assert.AreEqual(Absent, m.State("Terrain"));
        Assert.AreEqual(1, m.Loads("Audio"));
        Assert.NotNull(m.Resolve(audio));
        m.Close(app);
        m.Drain();
        Assert.AreEqual(Absent, m.State("Audio"));
    }

    // 6! / 2^3 schedules. Uppercase acquires, lowercase ends that request.
    private static IEnumerable<string> Schedules(string prefix)
    {
        if (prefix.Length == 6) { yield return prefix; yield break; }
        foreach (var c in "AQBaqb")
        {
            if (prefix.Contains(c) || (char.IsLower(c) && !prefix.Contains(char.ToUpperInvariant(c)))) continue;
            foreach (var path in Schedules(prefix + c)) yield return path;
        }
    }

    [Test]
    public void EveryRequestOrderAndDrainBoundaryPreservesTheTownContract()
    {
        int count = 0;
        foreach (var order in Schedules(""))
        for (int mask = 0; mask < 32; mask++)
        {
            var m = new Model(OwnershipTests.Towns);
            var active = new Dictionary<char, Ticket>();
            for (int i = 0; i < order.Length; ++i)
            {
                char op = order[i];
                char id = char.ToUpperInvariant(op);
                if (char.IsUpper(op))
                    active.Add(id, m.Acquire(new Scope(id.ToString()), id == 'B' ? "B" : "A", id == 'Q' ? Hold : Run));
                else
                {
                    var end = active[id];
                    if (end.Result == Outcome.Pending) m.Cancel(end);
                    else m.Release(end);
                    active.Remove(id);
                }
                if (i != 5 && (mask & (1 << i)) == 0) continue;
                m.Drain();
                string trace = $"{order} mask={mask} event={i}";
                bool a = active.ContainsKey('A'), b = active.ContainsKey('B'), quest = active.ContainsKey('Q');
                Assert.AreEqual(a ? Active : quest ? Held : Absent, m.State("A"), trace);
                Assert.AreEqual(b ? Active : Absent, m.State("B"), trace);
                Assert.AreEqual(a || b ? Active : quest ? Held : Absent, m.State("Terrain"), trace);
                Assert.AreEqual((a || quest ? 1 : 0) + (b ? 1 : 0), m.Owners("Terrain"), trace);
                Assert.True(active.Values.All(t => t.Result == Outcome.Granted), trace);
            }
            count++;
        }
        Assert.AreEqual(2880, count);
    }

    [Test]
    public void ReproducibleEventStreamsPreserveLivenessAndNoDuplicateLoads()
    {
        for (int seed = 0; seed < 64; ++seed)
        {
            var random = new Random(seed);
            var m = new Model(OwnershipTests.Towns);
            var owner = new Scope("Play");
            var requests = new List<Ticket>();
            for (int i = 0; i < 128; ++i)
            {
                int choice = random.Next(5);
                if (choice < 2 || requests.Count == 0)
                {
                    string key = random.Next(2) == 0 ? "A" : "B";
                    requests.Add(m.Acquire(owner, key, random.Next(2) == 0 ? Hold : Run));
                }
                else if (choice == 2)
                {
                    var t = requests[random.Next(requests.Count)];
                    if (t.Result == Outcome.Pending) m.Cancel(t);
                    else m.Release(t);
                }
                else if (m.Operations.Any())
                {
                    var ops = m.Operations.ToArray();
                    var op = ops[random.Next(ops.Length)];
                    Assert.True(m.Complete(op));
                    Assert.False(m.Complete(op), $"duplicate completion seed={seed} i={i}");
                }

                var trace = $"seed={seed} event={i}";
                Assert.LessOrEqual(m.Operations.Count(o => o.Kind == Loading), 1, trace);
                foreach (string key in new[] { "A", "B" })
                {
                    if (m.State(key) is Starting or Active or Stopping)
                        Assert.AreEqual(Active, m.State("Terrain"), trace);
                    if (m.State(key) is Loading or Held or Unloading)
                        Assert.That(m.State("Terrain"), Is.Not.EqualTo(Absent).And.Not.EqualTo(Unloading), trace);
                }
                foreach (var t in requests.Where(t => t.Result == Outcome.Granted && t.Mode == Run))
                    Assert.NotNull(m.Resolve(t), trace);
            }
            m.Close(owner);
            m.Drain();
            Assert.That(requests.All(t => t.Result is Outcome.Cancelled or Outcome.Released), Is.True, $"seed={seed}");
            foreach (var key in new[] { "A", "B", "Terrain" })
            {
                Assert.AreEqual(Absent, m.State(key), $"seed={seed}");
                Assert.AreEqual(m.Loads(key), m.Begun.Count(o => o.Key == key && o.Kind == Unloading), $"seed={seed}");
            }
        }
    }
}
