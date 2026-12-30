using static USceneGraph.SceneMode;
using static USceneGraph.ScenePhase;

namespace USceneGraph.Core.Tests;

public sealed class OwnershipTests
{
    [Test]
    public async Task RejectsInvalidRequestsBeforeTheyCanTriggerALoad()
    {
        var loader = new TestLoader();
        await using var runtime = loader.Create();
        Assert.ThrowsAsync<ArgumentException>(async () => await runtime.Root.AcquireAsync("Typo", Run, "unknown"));
        Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await runtime.Root.AcquireAsync("A", None, "none"));
        Assert.ThrowsAsync<ArgumentException>(async () => await runtime.Root.AcquireAsync("A", Run, " "));
        Assert.CatchAsync<OperationCanceledException>(async () =>
            await runtime.Root.AcquireAsync("A", Hold, "cancelled", new CancellationToken(true)));
        Assert.IsEmpty(loader.Calls);
    }

    [Test]
    public async Task FailedLoadCompletesTheWaiterAndFreesTheSlot()
    {
        var loader = new TestLoader { Loading = (_, _) => throw new InvalidOperationException("IO") };
        await using var runtime = loader.Create();
        Assert.CatchAsync<Exception>(async () => await runtime.Root.AcquireAsync("Audio", Run, "first"));
        Assert.AreEqual(Absent, runtime.Explain("Audio").Phase);
        loader.Loading = null;
        var retry = await runtime.Root.AcquireAsync("Audio", Run, "retry");
        Assert.AreEqual(2, retry.InstanceId.Generation);
    }

    [Test]
    public async Task SharedTerrain()
    {
        var loader = new TestLoader();
        await using var runtime = loader.Create();
        var world = runtime.Root.CreateChild("World");
        var quest = runtime.Root.CreateChild("Quest");
        var a = await world.AcquireAsync("A", Run, "nearby");
        var q = await quest.AcquireAsync("A", Hold, "pinned");
        var b = await world.AcquireAsync("B", Run, "nearby");
        var initial = runtime.Explain("Terrain");
        Assert.AreEqual(2, initial.Owners.Count);
        Assert.That(initial.Owners.Select(o => o.Parent!.Value.Key),
            Is.EquivalentTo(new SceneKey[] { "A", "B" }));
        Assert.AreEqual(1, loader.Count("Terrain"));
        Assert.AreEqual(2, runtime.Explain("A").Owners.Count);
        await a.DisposeAsync();
        Assert.AreEqual(Held, runtime.Explain("A").Phase);
        var remaining = runtime.Explain("A").Owners.Single();
        Assert.AreEqual("App/Quest", remaining.OwnerPath);
        Assert.AreEqual("pinned", remaining.Reason);
        Assert.AreEqual(q.LeaseId, remaining.LeaseId);
        Assert.AreEqual(Active, runtime.Explain("Terrain").Phase);
        await b.DisposeAsync();
        Assert.AreEqual(Absent, runtime.Explain("B").Phase);
        Assert.AreEqual(Held, runtime.Explain("Terrain").Phase);
        Assert.AreEqual(Hold, runtime.Explain("Terrain").Owners.Single().Mode);
        Assert.IsTrue(q.IsValid);
        await q.DisposeAsync();
        Assert.AreEqual(Absent, runtime.Explain("Terrain").Phase);
        Assert.AreEqual(2, initial.Owners.Count, "Snapshot must not change during retirement");
        Assert.AreEqual(1, loader.Count("Terrain", Unloading));
    }

    [Test]
    public async Task DiamondAndSingleNativeSlot()
    {
        var loader = new TestLoader();
        await using var runtime = loader.Create();
        var game = await runtime.Root.AcquireAsync("Game", Run, "start");
        var loads = loader.Calls.Where(c => c.Phase == Loading).Select(c => c.Id.Key).ToArray();
        Assert.That(loads, Is.EqualTo(new SceneKey[] { "Terrain", "A", "B", "Game" }));
        await game.DisposeAsync();
        var unloads = loader.Calls.Where(c => c.Phase == Unloading).Select(c => c.Id.Key).ToArray();
        Assert.AreEqual(new SceneKey("Game"), unloads.First());
        Assert.AreEqual(new SceneKey("Terrain"), unloads.Last());
        Assert.That(unloads, Is.EquivalentTo(loads));
    }

    [Test]
    public async Task TwoLeasesFromTheSameScopeAreIndependent()
    {
        var loader = new TestLoader();
        await using var runtime = loader.Create();
        var a = await runtime.Root.AcquireAsync("Audio", Run, "first");
        var b = await runtime.Root.AcquireAsync("Audio", Run, "second");
        Assert.AreNotEqual(a.LeaseId, b.LeaseId);
        Assert.AreEqual(a.InstanceId, b.InstanceId);
        var first = a.DisposeAsync().AsTask();
        var second = a.DisposeAsync().AsTask();
        Assert.AreSame(first, second);
        await first;
        Assert.False(a.IsValid);
        Assert.True(a.Lifetime.IsCancellationRequested);
        Assert.True(b.IsValid);
        Assert.AreEqual(1, runtime.Explain("Audio").Owners.Count);
        Assert.AreEqual(0, loader.Count("Audio", Stopping));
    }

    [Test]
    public async Task ReentrantSharedReturnWaitsForLifetimeCallbacks()
    {
        await using var runtime = new TestLoader().Create();
        await using var anchor = await runtime.Root.AcquireAsync("Audio", Run, "anchor");
        var lease = await runtime.Root.AcquireAsync("Audio", Run, "temporary");
        var token = lease.Lifetime;
        Task? nested = null;
        bool pending = false;
        using var subscription = token.Register(() =>
        {
            nested = lease.DisposeAsync().AsTask();
            pending = !nested.IsCompleted && lease.Lifetime.IsCancellationRequested;
        });

        var returned = lease.DisposeAsync().AsTask();
        await returned;
        Assert.That(pending);
        Assert.AreSame(nested, returned);
        Assert.AreEqual(token, lease.Lifetime);
        Assert.False(anchor.Lifetime.IsCancellationRequested);
    }

    [Test]
    public async Task FirstLifetimeReadAfterReleaseReturnsACancelledTokenForThatLease()
    {
        await using var runtime = new TestLoader().Create();
        var first = await runtime.Root.AcquireAsync("Audio", Run, "first");
        var second = await runtime.Root.AcquireAsync("Audio", Run, "second");
        await first.DisposeAsync();
        await second.DisposeAsync();

        var late = first.Lifetime;
        Assert.True(late.IsCancellationRequested);
        Assert.AreEqual(late, first.Lifetime);
        Assert.True(second.Lifetime.IsCancellationRequested);
        Assert.AreNotEqual(late, second.Lifetime);
    }

    [Test]
    public async Task CancelAndRejoin()
    {
        using var entered = new Gate();
        var loader = new TestLoader { Loading = (_, _) => entered.Wait() };
        var runtime = loader.Create();
        using var first = new CancellationTokenSource();
        using var second = new CancellationTokenSource();
        var before = runtime.Root.AcquireAsync("Audio", Run, "first", first.Token);
        await entered.Entered;
        var shared = runtime.Root.AcquireAsync("Audio", Run, "second", second.Token);
        Assert.AreEqual(2, runtime.Explain("Audio").Pending.Count);
        Assert.IsEmpty(runtime.Explain("Audio").Owners);
        first.Cancel();
        Assert.CatchAsync<OperationCanceledException>(async () => await before);
        Assert.False(shared.IsCompleted);
        entered.Open();
        var lease = await shared;
        second.Cancel();
        Assert.True(lease.IsValid);
        Assert.AreEqual(1, loader.Count("Audio"));
        await runtime.DisposeAsync();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task LastCancellationDuringLoad(bool rejoin)
    {
        using var gate = new Gate();
        var loader = new TestLoader { Loading = (_, _) => gate.Wait() };
        var runtime = loader.Create();
        using var cancel = new CancellationTokenSource();
        var abandoned = runtime.Root.AcquireAsync("Audio", Run, "cancel", cancel.Token);
        await gate.Entered;
        cancel.Cancel();
        Assert.CatchAsync<OperationCanceledException>(async () => await abandoned);
        var next = rejoin ? runtime.Root.AcquireAsync("Audio", Run, "rejoin") : null;
        gate.Open();
        await runtime.WhenIdleAsync();
        if (next != null) Assert.True((await next).IsValid);
        Assert.AreEqual(rejoin ? Active : Absent, runtime.Explain("Audio").Phase);
        Assert.AreEqual(1, loader.Count("Audio"));
        Assert.AreEqual(rejoin ? 1 : 0, loader.Count("Audio", Starting));
        await runtime.DisposeAsync();
    }

    [Test]
    public async Task ReacquireDuringUnload()
    {
        using var gate = new Gate();
        var loader = new TestLoader { Unloading = (_, _) => gate.Wait() };
        var runtime = loader.Create();
        var first = await runtime.Root.AcquireAsync("Audio", Run, "first");
        var retirement = first.DisposeAsync().AsTask();
        await gate.Entered;
        Assert.False(first.IsValid);
        var next = runtime.Root.AcquireAsync("Audio", Run, "again");
        Assert.AreEqual(1, loader.Count("Audio"));
        Assert.False(retirement.IsCompleted);
        Assert.False(next.IsCompleted);
        gate.Open();
        await retirement.WaitAsync(TimeSpan.FromSeconds(5));
        var second = await next;
        Assert.AreNotEqual(first.InstanceId.Generation, second.InstanceId.Generation);
        Assert.AreEqual(2, loader.Count("Audio"));
        await runtime.DisposeAsync();
    }

    [Test]
    public async Task ReacquireDuringStopReusesPhysicalSceneAndRestarts()
    {
        using var gate = new Gate();
        var loader = new TestLoader { Stopping = (_, _) => gate.Wait() };
        var runtime = loader.Create();
        var first = await runtime.Root.AcquireAsync("Audio", Run, "first");
        var release = first.DisposeAsync().AsTask();
        await gate.Entered;
        var next = runtime.Root.AcquireAsync("Audio", Run, "again");
        Assert.False(next.IsCompleted);
        gate.Open();
        await release;
        var second = await next;
        Assert.AreEqual(first.InstanceId, second.InstanceId);
        Assert.AreNotEqual(first.ActivationId, second.ActivationId);
        Assert.AreEqual(1, loader.Count("Audio"));
        await runtime.DisposeAsync();
    }

    [Test]
    public async Task ClosingScopeWaitsForOrphansAndLeavesPeersAlive()
    {
        using var gate = new Gate();
        var loader = new TestLoader();
        var runtime = loader.Create();
        var play = runtime.Root.CreateChild("Play");
        var nested = play.CreateChild("Area");
        var debug = runtime.Root.CreateChild("Area");
        var peer = await debug.AcquireAsync("A", Hold, "editor");
        var current = await nested.AcquireAsync("A", Run, "player");
        loader.Loading = (_, _) => gate.Wait();
        var pending = nested.AcquireAsync("B", Run, "next");
        await gate.Entered;
        var close = play.DisposeAsync().AsTask();
        Assert.AreSame(close, play.DisposeAsync().AsTask());
        Assert.False(close.IsCompleted);
        Assert.False(current.IsValid);
        Assert.CatchAsync<OperationCanceledException>(async () => await pending);
        Assert.ThrowsAsync<ObjectDisposedException>(async () => await nested.AcquireAsync("Audio", Run, "late"));
        Assert.Throws<ObjectDisposedException>(() => nested.CreateChild("late"));
        gate.Open();
        await close;
        Assert.AreEqual(Absent, runtime.Explain("B").Phase);
        Assert.AreEqual(Held, runtime.Explain("A").Phase);
        Assert.True(peer.IsValid);
        await runtime.DisposeAsync();
        Assert.False(peer.IsValid);
    }

    [Test]
    public async Task AQueuedLoadCanDisappearWithoutTouchingTheLoader()
    {
        using var gate = new Gate();
        var loader = new TestLoader { Loading = (_, _) => gate.Wait() };
        var runtime = loader.Create();
        var first = runtime.Root.AcquireAsync("Audio", Run, "other");
        await gate.Entered;
        using var cancel = new CancellationTokenSource();
        var queued = runtime.Root.AcquireAsync("Game", Run, "abandoned", cancel.Token);
        cancel.Cancel();
        Assert.CatchAsync<OperationCanceledException>(async () => await queued);
        gate.Open();
        await first;
        await runtime.WhenIdleAsync();
        Assert.That(loader.Calls.All(call => call.Id.Key == "Audio"));
        Assert.AreEqual(SceneMode.None, runtime.Explain("Terrain").Target);
        await runtime.DisposeAsync();
    }

    [Test]
    public async Task TheLastReturnWaitsForItsDependencyButNotAnUnrelatedScene()
    {
        using var gates = new Gate();
        using var other = new Gate();
        var loader = new TestLoader { Unloading = (id, _) => id.Key.Value switch
        {
            "Terrain" => gates.Wait(), "Audio" => other.Wait(), _ => Task.CompletedTask
        }};
        var runtime = loader.Create();
        var a = await runtime.Root.AcquireAsync("A", Run, "area");
        var audio = await runtime.Root.AcquireAsync("Audio", Run, "sound");
        var independent = audio.DisposeAsync().AsTask();
        await other.Entered;
        var chain = a.DisposeAsync().AsTask();
        await gates.Entered;
        Assert.False(chain.IsCompleted);
        Assert.AreEqual(Absent, runtime.Explain("A").Phase);
        gates.Open();
        await chain.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(independent.IsCompleted);
        other.Open();
        await runtime.DisposeAsync();
    }

    [Test]
    public async Task SharedLeaseCancellationRunsBeforeScopeCompletion()
    {
        var loader = new TestLoader();
        await using var runtime = loader.Create();
        var peer = await runtime.Root.AcquireAsync("Audio", Run, "shared");
        var owner = runtime.Root.CreateChild("Quest");
        var lease = await owner.AcquireAsync("Audio", Run, "scene action");
        bool? closedAlready = null;
        using var callback = lease.Lifetime.Register(() => closedAlready = owner.DisposeAsync().IsCompleted);
        await owner.DisposeAsync();
        Assert.AreEqual(false, closedAlready);
        Assert.True(peer.IsValid);
    }

    [Test]
    public async Task ClosingAScopeWaitsUntilLeaseCancellationHasBeenDelivered()
    {
        using var stop = new Gate();
        var loader = new TestLoader { Unloading = (_, _) => stop.Wait() };
        var runtime = loader.Create();
        var app = runtime.Root;
        var child = app.CreateChild("Child");
        var area = await child.AcquireAsync("A", Run, "map");
        var constant = await app.AcquireAsync("Audio", Run, "music");
        var close = runtime.DisposeAsync().AsTask();
        await stop.Entered;
        Assert.True(area.Lifetime.IsCancellationRequested);
        Assert.False(constant.Lifetime.IsCancellationRequested);
        stop.Open();
        await close;
        Assert.True(constant.Lifetime.IsCancellationRequested);
        Assert.AreEqual(new SceneKey("Audio"), loader.Calls.Last().Id.Key);
    }

    [Test]
    public async Task PendingReservationsDoNotCountAsPhysicalOwners()
    {
        using var gate = new Gate();
        var loader = new TestLoader { Loading = (_, _) => gate.Wait() };
        var runtime = loader.Create();
        var request = runtime.Root.AcquireAsync("Game", Run, "diamond");
        await gate.Entered;
        Assert.AreEqual(2, runtime.Explain("Terrain").Pending.Count);
        Assert.IsEmpty(runtime.Explain("Terrain").Owners);
        Assert.AreEqual(0, loader.Count("Game"));
        gate.Open();
        await request;
        await runtime.DisposeAsync();
    }
}
