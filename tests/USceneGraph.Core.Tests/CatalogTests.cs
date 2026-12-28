namespace USceneGraph.Core.Tests;

public sealed class CatalogTests
{
    [Test]
    public void LoadOrderIsDeterministicAndInputsCannotBeMutated()
    {
        SceneKey[] requirements = ["B", "A"];
        var graph = new SceneCatalog([
            new("Game", requirements), new("A", "Terrain"), new("B", "Terrain"),
            SceneDefinition.ForAsset("Terrain", "Island/Shared")]);
        requirements[0] = "Game";
        Assert.That(graph.LoadOrder, Is.EqualTo(new SceneKey[] { "Terrain", "A", "B", "Game" }));
        Assert.That(graph["Terrain"].AssetId, Is.EqualTo("Island/Shared"));
        Assert.That(graph["Game"].Requires, Is.EqualTo(new SceneKey[] { "A", "B" }));
        Assert.Throws<NotSupportedException>(() => ((IList<SceneKey>)graph.LoadOrder).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<SceneKey>)graph["Game"].Requires).Clear());
        Assert.AreNotEqual(new SceneKey("A"), new SceneKey("a"));
    }

    [Test]
    public void RejectsInvalidKeysAndDefinitions()
    {
        Assert.Throws<ArgumentException>(() => new SceneKey(" "));
        Assert.Throws<ArgumentException>(() => new SceneDefinition(default));
        Assert.Throws<ArgumentException>(() => new SceneDefinition("A", default(SceneKey)));

        void Reject(string code, params SceneDefinition[] definitions)
        {
            var error = Assert.Throws<SceneCatalogException>(() => new SceneCatalog(definitions));
            Assert.AreEqual(code, error!.Issues.Single().Code);
        }
        Reject("USG002", new SceneDefinition("A", "A"));
        Reject("USG003", new SceneDefinition("A", "Missing"));
        Reject("USG009", new SceneDefinition("A"), new SceneDefinition("A"));
        Reject("USG009", new SceneDefinition("A", "B", "B"), new SceneDefinition("B"));
        Reject("USG009", SceneDefinition.ForAsset("A", "Map"), SceneDefinition.ForAsset("B", "Map"));
        Reject("USG009");
    }

    [Test]
    public void Cycles()
    {
        var exception = Assert.Throws<SceneCatalogException>(() => new SceneCatalog([
            new("Viewer", "A"), new("A", "C"), new("B", "A"), new("C", "B"),
            new("Y", "X"), new("X", "Y")]));
        var issues = exception!.Issues;
        Assert.That(issues.Select(e => e.Code), Is.EqualTo(new[] { "USG001", "USG001" }));
        Assert.That(issues[0].Path, Is.EqualTo(new SceneKey[] { "A", "C", "B", "A" }));
        Assert.That(issues[1].Path, Is.EqualTo(new SceneKey[] { "X", "Y", "X" }));
        StringAssert.Contains("A -> C -> B -> A", exception.Message);
    }

    [Test]
    public void AllFourSceneGraphsMatchTransitiveClosure()
    {
        SceneKey[] keys = ["A", "B", "C", "D"];
        int acyclic = 0;
        for (int mask = 0; mask < 1 << 12; mask++)
        {
            var defs = new List<SceneDefinition>();
            var reachable = new bool[4, 4];
            int bit = 0;
            for (int from = 0; from < 4; ++from)
            {
                var requires = new List<SceneKey>();
                for (int to = 0; to < 4; ++to)
                {
                    if (from == to || (mask & (1 << bit++)) == 0) continue;
                    reachable[from, to] = true;
                    requires.Add(keys[to]);
                }
                defs.Add(new SceneDefinition(keys[from], requires.ToArray()));
            }

            // Derive cyclic components by reachability, independently of the catalog's DFS.
            for (int via = 0; via < 4; ++via)
            for (int from = 0; from < 4; ++from)
            for (int to = 0; to < 4; ++to)
                reachable[from, to] |= reachable[from, via] && reachable[via, to];

            var roots = Enumerable.Range(0, 4).Where(i => reachable[i, i] &&
                !Enumerable.Range(0, i).Any(j => reachable[i, j] && reachable[j, i]))
                .Select(i => keys[i]).ToArray();
            string trace = $"graph={mask}";
            if (roots.Length == 0)
            {
                acyclic++;
                var order = new SceneCatalog(defs).LoadOrder.ToList();
                Assert.That(order, Is.EquivalentTo(keys), trace);
                foreach (var def in defs)
                foreach (var child in def.Requires)
                    Assert.Less(order.IndexOf(child), order.IndexOf(def.Key), trace);
                continue;
            }

            var error = Assert.Throws<SceneCatalogException>(() => new SceneCatalog(defs), trace)!;
            Assert.That(error.Issues.Select(x => x.Path[0]), Is.EqualTo(roots), trace);
            foreach (var issue in error.Issues)
            {
                Assert.AreEqual("USG001", issue.Code, trace);
                Assert.AreEqual(issue.Path[0], issue.Path[^1], trace);
                Assert.GreaterOrEqual(issue.Path.Count, 3, trace);
                for (int j = 1; j < issue.Path.Count; j++)
                    Assert.Contains(issue.Path[j], defs[Array.IndexOf(keys, issue.Path[j - 1])].Requires.ToArray(), trace);
            }
        }
        Assert.AreEqual(543, acyclic);
    }

    [Test]
    public void DeepChain()
    {
        var catalog = new SceneCatalog(Enumerable.Range(0, 10000).Select(i =>
            i == 9999 ? new SceneDefinition("9999") : new SceneDefinition(i.ToString(), (i + 1).ToString())));
        Assert.AreEqual(10000, catalog.LoadOrder.Count);
        Assert.AreEqual(new SceneKey("9999"), catalog.LoadOrder[0]);
        Assert.AreEqual(new SceneKey("0"), catalog.LoadOrder[^1]);
    }

    [Test]
    public void WaitsHaveIndependentLifetimesAndRejectOnlyTheClosingEdge()
    {
        var waits = new OperationWaitGraph();
        using var first = waits.Enter("UI#1", "Area#2");
        using var second = waits.Enter("UI#1", "Area#2");
        using var last = waits.Enter("Area#2", "Dialog#3");
        first.Dispose();
        first.Dispose();
        var error = Assert.Throws<SceneWaitCycleException>(() => waits.Enter("Dialog#3", "UI#1"));
        Assert.AreEqual("USG008", error!.Code);
        Assert.That(error.Path, Is.EqualTo(new[] { "Dialog#3", "UI#1", "Area#2", "Dialog#3" }));
        Assert.Throws<SceneWaitCycleException>(() => waits.Enter("X", "X"));
        Assert.AreEqual(2, waits.Snapshot().Count);
        second.Dispose();
        using var allowed = waits.Enter("Dialog#3", "UI#1");
        Assert.AreEqual(2, waits.Snapshot().Count);
    }
}
