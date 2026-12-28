namespace USceneGraph.Specs;

public sealed class CatalogTests
{
    [Test]
    public void DiamondLoadsSharedDependencyOnlyOnce()
    {
        var graph = Catalog.Parse("""
            version 1
            scene Game
            scene A
            scene B
            scene Terrain
            requires Game B
            requires Game A
            requires B Terrain
            requires A Terrain
            observe Terrain Game
            route A B
            route B A
            """);
        Assert.That(graph.Problems, Is.Empty);
        Assert.That(graph.DependencyFirst(), Is.EqualTo(new[] { "Terrain", "A", "B", "Game" }));
    }

    [Test]
    public void OneActualCyclePerGroupWithEveryEdgeLocationAndNoUpstreamNodes()
    {
        var graph = Catalog.Parse("""
            version 1
            scene Viewer
            scene A
            scene B
            scene C
            scene X
            scene Y
            requires Viewer A
            requires A C
            requires C B
            requires B A
            requires X Y
            requires Y X
            """);
        var problems = graph.Problems;
        Assert.That(problems.Select(p => p.Code), Is.EqualTo(new[] { "USG001", "USG001" }));
        Assert.That(problems[0].Path, Is.EqualTo(new[] { "A", "C", "B", "A" }));
        Assert.That(problems[0].Lines, Is.EqualTo(new[] { 9, 10, 11 }));
        Assert.That(problems[1].Path, Is.EqualTo(new[] { "X", "Y", "X" }));
        Assert.Throws<InvalidOperationException>(() => graph.DependencyFirst());
    }

    [TestCase("requires A A", "USG002")]
    [TestCase("requires A Typo", "USG003")]
    [TestCase("observe Typo A", "USG003")]
    [TestCase("scene A", "USG009")]
    [TestCase("requires A B\nrequires A B", "USG009")]
    [TestCase("require A B", "USG009")]
    public void RejectsMalformedDefinitionsBeforeLoading(string extra, string code)
    {
        var graph = Catalog.Parse($"version 1\nscene A\nscene B\n{extra}");
        Assert.That(graph.Problems.Select(p => p.Code), Does.Contain(code));
        Assert.Throws<InvalidOperationException>(() => graph.DependencyFirst());
    }

    [TestCase("")]
    [TestCase("version 2\nscene A")]
    [TestCase("version 1")]
    public void MissingOrIncompatibleCatalogCannotBeAccepted(string data)
    {
        Assert.That(Catalog.Parse(data).Problems.Select(p => p.Code), Does.Contain("USG009"));
    }

    [Test]
    public void ExhaustiveFourSceneGraphsMatchIndependentTransitiveClosure()
    {
        var pairs = (from i in Enumerable.Range(0, 4)
                     from j in Enumerable.Range(0, 4)
                     where i != j select (i, j)).ToArray();
        for (int mask = 0; mask < 4096; ++mask)
        {
            var lines = new List<string> { "version 1", "scene 0", "scene 1", "scene 2", "scene 3" };
            var reach = new bool[4, 4];
            for (int bit = 0; bit < pairs.Length; ++bit)
            {
                if ((mask & (1 << bit)) == 0) continue;
                var (i, j) = pairs[bit];
                reach[i, j] = true;
                lines.Add($"requires {i} {j}");
            }
            for (int k = 0; k < 4; ++k)
            for (int i = 0; i < 4; ++i)
            for (int j = 0; j < 4; ++j)
                reach[i, j] |= reach[i, k] && reach[k, j];

            var graph = Catalog.Parse(string.Join("\n", lines));
            var cyclicGroups = Enumerable.Range(0, 4)
                .Where(i => reach[i, i] && !Enumerable.Range(0, i).Any(j => reach[i,j] && reach[j,i])).ToArray();
            var witnesses = graph.Problems.Where(p => p.Code == "USG001").ToArray();
            Assert.That(witnesses.Select(p => int.Parse(p.Path[0])), Is.EqualTo(cyclicGroups), $"mask={mask}");
            foreach (var w in witnesses)
            {
                Assert.That(w.Path[^1], Is.EqualTo(w.Path[0]));
                Assert.That(w.Lines.Length, Is.EqualTo(w.Path.Length - 1));
                for (int i = 0; i < w.Lines.Length; ++i)
                    Assert.That(lines[w.Lines[i] - 1], Is.EqualTo($"requires {w.Path[i]} {w.Path[i + 1]}"));
            }
            if (witnesses.Length != 0) continue;
            var order = graph.DependencyFirst();
            Assert.That(order.Distinct().Count(), Is.EqualTo(4));
            foreach (var (i, j) in pairs)
                if (reach[i, j]) Assert.Less(Array.IndexOf(order, j.ToString()), Array.IndexOf(order, i.ToString()));
        }
    }
}
