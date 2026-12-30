using static USceneGraph.SceneMode;

namespace USceneGraph.Core.Tests;

public sealed class DiagnosticSnapshotTests
{
    [Test]
    public async Task SnapshotKeepsIndirectHoldersAndObservedReadsSeparateEvenWithoutHistory()
    {
        int probes = 0;
        var loader = new TestLoader
        {
            Starting = (activation, _) =>
            {
                if (activation.InstanceId.Key == "Terrain")
                    activation.Publish("Floor", "ground", required: true, isAlive: _ => { probes++; return true; });
                else
                    for (var i = 0; i < 2; i++) activation.Require<string>("Terrain", "Floor");
                return Task.CompletedTask;
            }
        };
        await using var runtime = loader.Create(new SceneRuntimeOptions { HistoryCapacity = 0, TrackDependencyReads = true });
        var empty = runtime.CaptureDiagnostics();
        var map = runtime.Root.CreateChild("Map");
        var quest = runtime.Root.CreateChild("Quest");
        using var observer = map.Observe(new SceneRef<string>("Terrain", "Floor"), _ => { }, () => { });
        var observing = runtime.CaptureDiagnostics(empty);
        Assert.That(observing, Is.Not.SameAs(empty));
        Assert.That(observing.References.Single().ScopeId, Is.EqualTo(map.ScopeId));
        Assert.That(observing.Scenes["Terrain"].Owners, Is.Empty);
        var pin = await quest.AcquireAsync("A", Hold, "quest 42");
        var run = await map.AcquireAsync("B", Run, "map view");
        int before = probes;
        var live = runtime.CaptureDiagnostics(observing);
        Assert.That(runtime.CaptureDiagnostics(live), Is.SameAs(live));
        Assert.That(probes, Is.EqualTo(before), "Reading diagnostics must never call user liveness code");
        Assert.That(live.Catalog["A"].Requires.Single(), Is.EqualTo(new SceneKey("Terrain")));
        Assert.That(live.Scenes["A"].Owners.Single().LeaseId, Is.EqualTo(pin.LeaseId));
        Assert.That(live.Scenes["Terrain"].Owners.Select(o => o.Parent),
            Is.EquivalentTo(new[] { pin.InstanceId, run.InstanceId }));
        Assert.That(live.References.Count, Is.EqualTo(2));
        Assert.That(live.References.Single(r => r.Source != null).Source, Is.EqualTo(run.InstanceId));
        Assert.That(live.Exports.Single().Contract, Is.EqualTo(typeof(string)));
        Assert.That(live.Exports.Single().Required, Is.True);
        await map.DisposeAsync();
        var held = runtime.CaptureDiagnostics(live);
        Assert.That(held.Scenes["Terrain"].Phase, Is.EqualTo(ScenePhase.Held));
        Assert.That(held.Exports, Is.Empty);
        Assert.That(held.References, Is.Empty);
        Assert.That(live.Scenes["Terrain"].Owners.Count, Is.EqualTo(2));
        Assert.That(held.History, Is.Empty);
        await runtime.DisposeAsync();
        Assert.That(runtime.IsRetired, Is.True);
    }

    [Test]
    public async Task PendingReservationsNeverBecomeLeasesInAnOlderSnapshot()
    {
        using var gate = new Gate();
        var loader = new TestLoader { Loading = (_, _) => gate.Wait() };
        await using var runtime = loader.Create();
        var pending = runtime.Root.AcquireAsync("A", Run, "teleport");
        await gate.Entered;
        var busy = runtime.CaptureDiagnostics();
        gate.Open();
        var lease = await pending;
        Assert.That(busy.Scenes["A"].Pending.Single().Reason, Is.EqualTo("teleport"));
        Assert.That(busy.Scenes["A"].Owners, Is.Empty);
        Assert.That(busy.Scenes["Terrain"].OperationElapsed, Is.Not.Null);
        var now = runtime.CaptureDiagnostics(busy);
        Assert.That(now.Scenes["A"].Owners.Single().LeaseId, Is.EqualTo(lease.LeaseId));
        Assert.That(now.History.Last().Kind, Is.EqualTo(SceneEventKind.Granted));
        await using var another = new TestLoader().Create();
        Assert.That(another.CaptureDiagnostics(busy).RuntimeId, Is.EqualTo(another.RuntimeId));
    }

    [Test]
    public async Task StableDescriptionsRefreshAfterAcquisitionObservationAndClosureWithoutHistory()
    {
        await using var runtime = new TestLoader().Create(new SceneRuntimeOptions { HistoryCapacity = 0 });
        var first = runtime.CaptureDiagnostics();
        var audio = await runtime.Root.AcquireAsync("Audio", Run, "music");
        var owner = runtime.Explain("Audio");
        var next = runtime.CaptureDiagnostics(first);
        Assert.That(next.Scenes["A"], Is.SameAs(first.Scenes["A"]));
        Assert.That(owner.Owners.Single().LeaseId, Is.EqualTo(audio.LeaseId));
        Assert.That(runtime.Explain("Audio"), Is.SameAs(owner));

        var borrowed = runtime.Root.CreateChild("Map");
        var shared = await borrowed.AcquireAsync("Audio", Hold, "return");
        using var subscription = borrowed.Observe(new SceneRef<string>("A", "bell"), _ => { }, () => { });
        var observing = runtime.CaptureDiagnostics(next);
        Assert.That(observing.Scenes["A"].ObserverCount, Is.EqualTo(1));
        Assert.That(next.Scenes["A"].ObserverCount, Is.Zero);
        Assert.That(runtime.Explain("Audio").Owners.Count, Is.EqualTo(2));

        await borrowed.DisposeAsync();
        Assert.That(shared.IsValid, Is.False);
        Assert.That(runtime.Explain("Audio").Owners.Count, Is.EqualTo(1));
        Assert.That(runtime.CaptureDiagnostics(observing).Scenes["A"].ObserverCount, Is.Zero);
        Assert.That(observing.Scenes["Audio"].Owners.Count, Is.EqualTo(2));
    }

    [Test]
    public async Task AFailedShutdownRemainsInspectableUntilCleanupFinishes()
    {
        var loader = new TestLoader { Unloading = (_, _) => throw new IOException("busy") };
        var runtime = loader.Create();
        var lease = await runtime.Root.AcquireAsync("Audio", Hold, "session");
        Assert.ThrowsAsync<SceneCleanupException>(() => runtime.DisposeAsync().AsTask());
        Assert.That(runtime.IsRetired, Is.False);
        Assert.That(runtime.CaptureDiagnostics().Scenes["Audio"].CanRetryCleanup, Is.True);
        loader.Unloading = null;
        await runtime.RetryCleanupAsync(lease.InstanceId);
        Assert.That(runtime.IsRetired, Is.True);
    }
}
