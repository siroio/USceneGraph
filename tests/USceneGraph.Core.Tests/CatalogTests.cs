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
