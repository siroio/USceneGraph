namespace USceneGraph.Core.Tests;

[TestFixture]
public sealed class SceneServiceTests
{
    private static SceneService Audio(params SceneKey[] consumers) =>
        new("Sound", "Audio", "Mixer", typeof(string).FullName!, consumers);

    [Test]
    public void DeliveryKeysSurvivePreloadAndServiceMergesAndCannotAliasAnInstance()
    {
        var a = SceneDefinition.ForLocation("A", "Assets/A.unity", "bundle-a").WithPreload(5, 2, "B");
        var b = SceneDefinition.ForAsset("B", "Assets/B.unity");
        var catalog = new SceneCatalog([a, b, new SceneDefinition("Audio")], ScenePreloadLimits.Disabled,
            [Audio("A")]);
        Assert.That(catalog["A"].LocationKey, Is.EqualTo("bundle-a"));
        Assert.That(catalog["B"].LocationKey, Is.Null);
        Assert.That(catalog["A"].Requires, Is.EqualTo(new SceneKey[] { "Audio" }));
        Assert.That(catalog["A"].PreloadTargets, Is.EqualTo(new SceneKey[] { "B" }));
        Assert.Throws<ArgumentException>(() => SceneDefinition.ForLocation("K", "Assets/K.unity", " "));
        var duplicate = Assert.Throws<SceneCatalogException>(() => new SceneCatalog([a,
            SceneDefinition.ForLocation("B", "Assets/B.unity", "bundle-a")]));
        Assert.That(duplicate!.Issues.Any(i => i.Code == "USG009"));
    }

    [Test]
    public async Task MergedDeclarationsKeepTheProviderUntilAllConsumersHaveStopped()
    {
        var catalog = new SceneCatalog([new("Audio"), new("A", "Audio"), new("B")], ScenePreloadLimits.Disabled,
            [Audio("A", "B")]);
        var mixer = catalog.Service("Sound").Reference<string>();
        Assert.Throws<ArgumentException>(() => catalog.Service("Sound").Reference<object>());
        SceneHandle<string> fromB = default;
        var loader = new TestLoader
        {
            Starting = (activation, _) =>
            {
                if (activation.InstanceId.Key == "Audio") activation.Publish("Mixer", "alive", required: true);
                else if (activation.InstanceId.Key == "B") fromB = activation.Require(mixer);
                return Task.CompletedTask;
            }
        };
        await using var runtime = new SceneRuntime(catalog, loader);
        var a = await runtime.Root.AcquireAsync("A", SceneMode.Run, "one");
        var b = await runtime.Root.AcquireAsync("B", SceneMode.Run, "two");
        Assert.That(runtime.Explain("Audio").Owners.Count, Is.EqualTo(2));
        Assert.That(loader.Count("Audio"), Is.EqualTo(1));
        Assert.Throws<ArgumentException>(() => b.Require(mixer));
        await a.DisposeAsync();
        Assert.That(fromB.TryGet(out _));
        await b.DisposeAsync();
        Assert.That(fromB.TryGet(out _), Is.False);
    }

    [TestCase("missing")]
    [TestCase("optional")]
    [TestCase("wrong")]
    public async Task MissingOptionalOrMistypedProvidersCannotPublish(string problem)
    {
        var catalog = new SceneCatalog([new("Audio"), new("A")], ScenePreloadLimits.Disabled, [Audio("A")]);
        var loader = new TestLoader
        {
            Starting = (activation, _) =>
            {
                if (problem == "wrong") activation.Publish("Mixer", new object(), required: true);
                if (problem == "optional") activation.Publish("Mixer", "optional");
                return Task.CompletedTask;
            }
        };
        await using var runtime = new SceneRuntime(catalog, loader);
        var error = Assert.ThrowsAsync<SceneOperationException>(async () =>
            await runtime.Root.AcquireAsync("A", SceneMode.Run, "consumer"));
        Assert.That(error!.ToString(), Does.Contain("USG007"));
        await runtime.WhenIdleAsync();
        Assert.That(runtime.Explain("Audio").Phase, Is.EqualTo(ScenePhase.Absent));
        Assert.That(loader.Count("A", ScenePhase.Starting), Is.Zero);
    }

    [Test]
    public void AmbiguousProvidersAndCyclesFailBeforeLoading()
    {
        SceneDefinition[] rows = [new("Audio", "A"), new("A")];
        Assert.Throws<ArgumentException>(() => new SceneCatalog(rows, ScenePreloadLimits.Disabled, [Audio(), Audio()]));
        Assert.Throws<ArgumentException>(() => new SceneCatalog(rows, ScenePreloadLimits.Disabled, [Audio("missing")]));
        var cycle = Assert.Throws<SceneCatalogException>(() => new SceneCatalog(rows, ScenePreloadLimits.Disabled, [Audio("A")]));
        Assert.That(cycle!.Issues.Single().Code, Is.EqualTo("USG001"));
    }
}
