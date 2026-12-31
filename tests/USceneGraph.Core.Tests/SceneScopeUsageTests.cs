namespace USceneGraph.Core.Tests;

public sealed class SceneScopeUsageTests
{
    [Test]
    public async Task IndependentScopesReleaseTheLastSharedDependency()
    {
        var loader = new TestLoader();
        await using var runtime = loader.Create();
        var world = runtime.Root.CreateChild("World");
        var map = runtime.Root.CreateChild("Map");

        var east = await world.RunAsync("A", "current area");
        var west = await map.RunAsync("B", "map");
        Assert.That(east.Owner, Is.SameAs(world));
        Assert.That(east.Reason, Is.EqualTo("current area"));
        Assert.That(east.Mode, Is.EqualTo(SceneMode.Run));
        Assert.That(runtime.Explain("Terrain").Owners.Count, Is.EqualTo(2));
        Assert.That(loader.Count("Terrain"), Is.EqualTo(1));

        await map.DisposeAsync();
        Assert.That(west.IsValid, Is.False);
        Assert.That(runtime.Explain("Terrain").Owners.Count, Is.EqualTo(1));
        await east.DisposeAsync();
        Assert.That(runtime.Explain("Terrain").Phase, Is.EqualTo(ScenePhase.Absent));
        Assert.That(loader.Count("Terrain", ScenePhase.Unloading), Is.EqualTo(1));
    }

    [Test]
    public async Task HoldRunAndLegacyAcquireShareOneInstanceAndKeepSeparateLeases()
    {
        var loader = new TestLoader();
        await using var runtime = loader.Create();
        var scope = runtime.Root;
        var hold = await scope.HoldAsync("Audio");
        Assert.That(hold.Mode, Is.EqualTo(SceneMode.Hold));
        Assert.That(hold.Reason, Is.EqualTo(nameof(HoldRunAndLegacyAcquireShareOneInstanceAndKeepSeparateLeases)));
        Assert.That(runtime.Explain("Audio").Phase, Is.EqualTo(ScenePhase.Held));
        var run = await scope.RunAsync("Audio", "playing");
        var other = await scope.AcquireAsync("Audio", SceneMode.Run, "legacy");
        Assert.That(other.InstanceId, Is.EqualTo(hold.InstanceId));
        Assert.That(run.LeaseId, Is.Not.EqualTo(other.LeaseId));
        await run.DisposeAsync();
        await run.DisposeAsync();
        Assert.That(other.IsValid, Is.True);
        await other.DisposeAsync();
        Assert.That(runtime.Explain("Audio").Phase, Is.EqualTo(ScenePhase.Held));
        await hold.DisposeAsync();
        Assert.That(loader.Count("Audio"), Is.EqualTo(1));
        Assert.That(loader.Count("Audio", ScenePhase.Unloading), Is.EqualTo(1));
    }

    [Test]
    public async Task CancellationAndValidationDoNotCreateAnOwner()
    {
        using var gate = new Gate();
        using var cancel = new CancellationTokenSource();
        var loader = new TestLoader { Loading = (_, _) => gate.Wait() };
        await using var runtime = loader.Create();
        var scope = runtime.Root;
        var first = scope.RunAsync("Audio", token: cancel.Token);
        var second = scope.HoldAsync("Audio", "preload");
        try
        {
            await gate.Entered;
            cancel.Cancel();
            Assert.That(first.AsTask().IsCanceled, Is.True);
            Assert.That(runtime.Explain("Audio").Pending.Count, Is.EqualTo(1));
        }
        finally { gate.Open(); }

        await using var hold = await second;
        Assert.That(scope.HoldAsync("Audio", token: cancel.Token).IsCanceled, Is.True);
        Assert.Throws<ArgumentException>(() => _ = scope.RunAsync("Audio", " "));
        Assert.Throws<ArgumentException>(() => _ = scope.HoldAsync("Missing"));
        Assert.That(runtime.Explain("Audio").Owners.Count, Is.EqualTo(1));
        Assert.That(loader.Count("Audio", ScenePhase.Starting), Is.Zero);
    }
}
