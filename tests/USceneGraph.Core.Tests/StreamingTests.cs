using USceneGraph.Streaming;

namespace USceneGraph.Core.Tests;

[TestFixture]
public sealed class StreamingTests
{
    private static readonly WorldPoint East = new(-40, 0), West = new(40, 0), Outside = new(500, 0);
    private static readonly WorldIndex Areas = new(new[]
    {
        new WorldArea("A", -100, -50, 0, 50),
        new WorldArea("B", 0, -50, 100, 50)
    }, 25);

    private static WorldOptions Options(double grace = 0, double warm = 0) => new()
        { EnterRadius = 5, ExitRadius = 12, ExitGraceSeconds = grace, PreloadRadius = warm };

    [Test]
    public async Task DebuggerReadsNeverCallGameCodeAndTheFloorIsCheckedAgainAfterRemoteApproval()
    {
        var loader = new TestLoader();
        await using var runtime = loader.Create();
        var options = Options();
        bool floor = true;
        int calls = 0;
        options.Ready = (a, _) => { calls++; return a.Key == "A" || floor; };
        await using var world = new WorldStream(runtime, Areas, options);
        await world.UpdateAsync([East], 0);
        var before = calls;
        for (int i = 0; i < 10; ++i)
            Assert.That(world.Inspect().Areas.Single().State, Is.EqualTo(AreaState.Active));
        Assert.That(calls, Is.EqualTo(before));
        var result = await world.TransferAsync(0, West, 1, _ => throw new Exception("unsafe commit"),
            async (_, _) => { await Task.Yield(); floor = false; return true; });
        Assert.That(result.Status, Is.EqualTo(TransferStatus.NotReady));
        Assert.That(world.IsAreaReady(East));
        floor = true;
        Assert.That((await world.TransferAsync(0, West, 1, p => world.IsAreaReady(p) && world.IsAreaReady(East))).Arrived);
    }

    [Test]
    public async Task IdleIncludesTransferValidationAndReclamationAndAValidatorCannotWaitOnItself()
    {
        var loader = new TestLoader();
        await using var runtime = loader.Create();
        await using var world = new WorldStream(runtime, Areas, Options());
        await world.UpdateAsync([East], 0);
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Exception? rejected = null;
        var request = world.TransferAsync(0, West, 0, _ => true, async (_, _) =>
        {
            await Task.Yield();
            try { _ = world.WhenIdleAsync(); }
            catch (InvalidOperationException ex) { rejected = ex; }
            started.TrySetResult(true);
            return await answer.Task;
        });
        await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var idle = world.WhenIdleAsync();
        bool waited = !idle.IsCompleted;
        answer.SetResult(false);
        await idle.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.That(waited, Is.True);
        Assert.That(rejected, Is.Not.Null);
        Assert.That(runtime.Explain("B").Owners, Is.Empty);
        Assert.That((await request).Status, Is.EqualTo(TransferStatus.NotReady));
    }

    [Test]
    public async Task CancelledValidatorCannotKeepDestinationAliveOrMoveLater()
    {
        var loader = new TestLoader();
        await using var runtime = loader.Create();
        await using var world = new WorldStream(runtime, Areas, Options());
        await world.UpdateAsync([East], 0);
        using var cancel = new CancellationTokenSource();
        var signal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var late = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int moves = 0;
        var first = world.TransferAsync(0, West, 1, _ => ++moves > 0,
            (_, _) => { signal.SetResult(true); return late.Task; }, cancel.Token);
        await signal.Task.WaitAsync(TimeSpan.FromSeconds(2));
        cancel.Cancel();
        Assert.That((await first.WaitAsync(TimeSpan.FromSeconds(2))).Status, Is.EqualTo(TransferStatus.Cancelled));
        Assert.That(runtime.Explain("B").Phase, Is.EqualTo(ScenePhase.Absent));
        late.SetResult(true);
        Assert.That(moves, Is.Zero);
        Assert.That(world.IsAreaReady(East));
    }

    [Test]
    public async Task InspectionReflectsReadinessAndGraceWithoutAReplan()
    {
        var loader = new TestLoader();
        await using var runtime = loader.Create();
        var options = Options(3);
        bool ready = true;
        options.Ready = (_, _) => ready;
        await using var world = new WorldStream(runtime, Areas, options);
        await world.UpdateAsync(East, 0);
        var active = world.Inspect();
        Assert.That(active.Areas.Single().Visible, Is.True);
        Assert.That(world.Inspect(), Is.SameAs(active));
        ready = false;
        Assert.That(world.IsAreaReady(East), Is.False);
        var waiting = world.Inspect();
        Assert.That(waiting.Revision, Is.EqualTo(active.Revision));
        Assert.That(waiting.Areas.Single().State, Is.EqualTo(AreaState.NotReady));
        Assert.That(active.Areas.Single().Visible, Is.True);

        await world.UpdateAsync(Outside, 1);
        var first = world.Inspect();
        await world.UpdateAsync(Outside, 2);
        var second = world.Inspect();
        Assert.That(second.Revision, Is.EqualTo(first.Revision));
        Assert.That(first.Areas.Single().RemainingSeconds, Is.EqualTo(3));
        Assert.That(second.Areas.Single().RemainingSeconds, Is.EqualTo(2));
        await world.UpdateAsync(Outside, 4);
        Assert.That(world.Inspect().Areas, Is.Empty);
        Assert.That(world.Inspect().Observers, Is.EqualTo(1));
        await world.DisposeAsync();
        Assert.That(world.Inspect().Observers, Is.Zero);
    }

    [Test]
    public async Task SingleObserverReplacesTheGroupAndTransfersUseIndexZero()
    {
        var loader = new TestLoader();
        await using var runtime = loader.Create();
        await using var world = new WorldStream(runtime, Areas, Options());
        await world.UpdateAsync([East, West], 0);
        await world.UpdateAsync(East, 1);
        Assert.That(world.Inspect().Areas.Single().Observers, Is.EqualTo(1));
        Assert.That(runtime.Explain("B").Phase, Is.EqualTo(ScenePhase.Absent));
        Assert.That((await world.TransferAsync(0, West, 0, _ => true)).Arrived);
        Assert.That(world.IsAreaReady(West));
        await world.UpdateAsync([West, West], 2);
        Assert.That(world.Inspect().Areas.Single().Observers, Is.EqualTo(2));
        await world.UpdateAsync([], 3);
        Assert.That(world.Inspect().Areas, Is.Empty);
        Assert.That(runtime.Explain("Terrain").Phase, Is.EqualTo(ScenePhase.Absent));
    }

    [Test]
    public async Task RemovingAllObserversDropsGraceImmediatelyButLeavesAnIndependentPin()
    {
        var loader = new TestLoader();
        await using var runtime = loader.Create();
        await using var world = new WorldStream(runtime, Areas, Options(60));
        await world.UpdateAsync([East], 0);
        await using var quest = await world.PinAsync(runtime.Root, "A", SceneMode.Hold, "quest");
        await world.UpdateAsync([West], 1);
        Assert.That(world.Inspect().Areas.Any(a => a.State == AreaState.Grace));
        await world.UpdateAsync([], 2);
        Assert.That(world.Inspect().Areas, Is.Empty);
        Assert.That(runtime.Explain("A").Phase, Is.EqualTo(ScenePhase.Held));
        Assert.That(runtime.Explain("B").Phase, Is.EqualTo(ScenePhase.Absent));
        Assert.That(quest.IsValid);
    }

    [Test]
    public async Task MultiplePointsShareOneLeaseAndReturnOnlyAfterExitingForTheFullGracePeriod()
    {
        var loader = new TestLoader();
        await using var runtime = loader.Create();
        await using var world = new WorldStream(runtime, Areas, Options(3));
        await world.UpdateAsync([East, East], 0);
        Assert.That(world.Inspect().Areas.Single().Observers, Is.EqualTo(2));
        Assert.That(runtime.Explain("A").Owners.Count, Is.EqualTo(1));
        await world.UpdateAsync([new WorldPoint(8, 0)], 1);
        Assert.That(world.IsVisible("A"), Is.False, "a retained scene is not a visible marker");
        Assert.That(world.IsAreaReady(West));
        await world.UpdateAsync([West], 2);
        Assert.That(world.Inspect().Areas.Single(a => a.Key == "A").State, Is.EqualTo(AreaState.Grace));
        await world.UpdateAsync([East, West], 4);
        await world.UpdateAsync([West], 5);
        await world.UpdateAsync([West], 7.99);
        Assert.That(runtime.Explain("A").Phase, Is.EqualTo(ScenePhase.Active));
        await world.UpdateAsync([West], 8);
        Assert.That(runtime.Explain("A").Phase, Is.EqualTo(ScenePhase.Absent));
        Assert.That(loader.Count("A"), Is.EqualTo(1));
        Assert.That(loader.Count("Terrain"), Is.EqualTo(1));
        Assert.That(runtime.Explain("Terrain").Owners.Count, Is.EqualTo(1));
        Assert.That(world.IsAreaReady(Outside), Is.False);
    }

    [Test]
    public async Task QuestHoldSurvivesExitAndTheNextRunReusesTheSameGeneration()
    {
        var loader = new TestLoader();
        await using var runtime = loader.Create();
        await using var quest = runtime.Root.CreateChild("Quest");
        await using var world = new WorldStream(runtime, Areas, Options());
        await world.UpdateAsync([East], 0);
        var before = runtime.Explain("A");
        var pin = await world.PinAsync(quest, "A", SceneMode.Hold, "return after battle");
        await world.UpdateAsync([West], 1);
        Assert.That(world.IsVisible("A"), Is.False);
        Assert.That(runtime.Explain("A").Phase, Is.EqualTo(ScenePhase.Held));
        await world.UpdateAsync([East], 2);
        Assert.That(runtime.Explain("A").InstanceId, Is.EqualTo(before.InstanceId));
        Assert.That(runtime.Explain("A").ActivationId, Is.Not.EqualTo(before.ActivationId));
        Assert.That(loader.Count("A"), Is.EqualTo(1));
        await world.DisposeAsync();
        Assert.That(pin.IsValid);
        Assert.That(runtime.Explain("A").Phase, Is.EqualTo(ScenePhase.Held));
    }

    [Test]
    public async Task AHoldIsUpgradedThenDowngradedWithoutAnUnloadGap()
    {
        var loader = new TestLoader();
        await using var runtime = loader.Create();
        await using var world = new WorldStream(runtime, Areas, Options(warm: 50));
        await world.UpdateAsync([East], 0);
        Assert.That(runtime.Explain("B").Phase, Is.EqualTo(ScenePhase.Held));
        await world.UpdateAsync([West], 1);
        await world.UpdateAsync([East], 2);
        Assert.That(runtime.Explain("B").Phase, Is.EqualTo(ScenePhase.Held));
        Assert.That(loader.Count("A"), Is.EqualTo(1));
        Assert.That(loader.Count("B"), Is.EqualTo(1));
        Assert.That(loader.Count("Terrain"), Is.EqualTo(1));
    }

    [Test]
    public async Task BadGroundAndARejectedMoveNeverReleaseTheOldPosition()
    {
        var loader = new TestLoader();
        await using var runtime = loader.Create();
        var options = Options();
        var stable = false;
        options.Ready = (a, _) => a.Key == "A" || stable;
        await using var world = new WorldStream(runtime, Areas, options);
        await world.UpdateAsync([East], 0);
        var bad = await world.TransferAsync(0, West, 12, _ => throw new AssertionException("invalid ground"));
        Assert.That(bad.Status, Is.EqualTo(TransferStatus.NotReady));
        stable = true;
        var refused = await world.TransferAsync(0, West, 12, _ => false);
        Assert.That(refused.Status, Is.EqualTo(TransferStatus.NotReady));
        var missing = await world.TransferAsync(0, Outside, 1, _ => true);
        Assert.That(missing.Status, Is.EqualTo(TransferStatus.NotReady));
        Assert.That(world.IsAreaReady(East));
        Assert.That(runtime.Explain("B").Phase, Is.EqualTo(ScenePhase.Absent));
        var order = loader.Calls.Where(c => c.Id.Key == "B").Select(c => c.Phase);
        Assert.That(order.Take(2), Is.EqualTo(new[] { ScenePhase.Loading, ScenePhase.Starting }));
    }

    [Test]
    public async Task ASecondTransferWinsEvenWhenTheEarlierProbeIgnoresCancellation()
    {
        using var gate = new Gate();
        var loader = new TestLoader();
        await using var runtime = loader.Create();
        await using var world = new WorldStream(runtime, Areas, Options(3));
        await world.UpdateAsync([East], 0);
        int moved = 0;
        var first = world.TransferAsync(0, West, 5, _ => { moved += 10; return true; }, async (_, _) =>
        {
            await gate.Wait();
            return true;
        });
        await gate.Entered;
        var second = await world.TransferAsync(0, new WorldPoint(55, 0), 5, _ =>
        {
            if (world.IsAreaReady(East) && runtime.Explain("B").Phase == ScenePhase.Active) moved++;
            return true;
        });
        gate.Open();
        Assert.That(second.Arrived, Is.True);
        Assert.That((await first).Status, Is.EqualTo(TransferStatus.Superseded));
        Assert.That(moved, Is.EqualTo(1));
        Assert.That(world.IsAreaReady(West));
        Assert.That(loader.Count("B"), Is.EqualTo(1));
        Assert.That(runtime.Explain("B").Owners.Count, Is.EqualTo(1));
        Assert.That(runtime.Explain("A").Phase, Is.EqualTo(ScenePhase.Absent));
    }

    [Test]
    public async Task TransferCancellationDoesNotMoveOrLeaveSpeculativeHolds()
    {
        var loader = new TestLoader();
        await using var runtime = loader.Create();
        await using var world = new WorldStream(runtime, Areas, Options());
        using var stop = new CancellationTokenSource();
        await world.UpdateAsync([East], 0);
        var result = await world.TransferAsync(0, West, 0, _ => throw new AssertionException("unexpected move"),
            (_, _) => { stop.Cancel(); return Task.FromResult(true); }, stop.Token);
        Assert.That(result.Status, Is.EqualTo(TransferStatus.Cancelled));
        Assert.That(world.IsAreaReady(East));
        Assert.That(runtime.Explain("B").Phase, Is.EqualTo(ScenePhase.Absent));
    }

    [Test]
    public async Task ASlowLoadIsDiscardedWhenTheObserverRacesPastIt()
    {
        using var gate = new Gate();
        var loader = new TestLoader { Loading = (r, _) => r.InstanceId.Key == "A" ? gate.Wait() : Task.CompletedTask };
        await using var runtime = loader.Create(new SceneRuntimeOptions { MaxConcurrentLoads = 2 });
        await using var world = new WorldStream(runtime, Areas, Options());
        var old = world.UpdateAsync([East], 0);
        await gate.Entered;
        var latest = world.UpdateAsync([West], 1);
        gate.Open();
        await Task.WhenAll(old, latest).WaitAsync(TimeSpan.FromSeconds(4));
        await runtime.WhenIdleAsync();
        Assert.That(runtime.Explain("A").Owners, Is.Empty);
        Assert.That(world.IsAreaReady(East), Is.False);
        Assert.That(world.IsAreaReady(West));
    }

    [Test]
    public async Task FailuresRetryWithBackoffAndExpiredGenerationsNeverCountAsReady()
    {
        var loader = new TestLoader();
        int attempt = 0;
        loader.Loading = (r, _) => r.InstanceId.Key == "A" && ++attempt == 1
            ? Task.FromException(new IOException()) : Task.CompletedTask;
        await using var runtime = loader.Create();
        await using var world = new WorldStream(runtime, Areas, Options());
        await world.UpdateAsync([East], 0);
        Assert.That(world.IsAreaReady(East), Is.False);
        Assert.That(world.Inspect().Areas.Single().State, Is.EqualTo(AreaState.Failed));
        await world.UpdateAsync([East], .9);
        Assert.That(attempt, Is.EqualTo(1));
        await world.UpdateAsync([East], 1);
        Assert.That(world.IsAreaReady(East));
        var old = runtime.Explain("A").InstanceId;
        await runtime.ReportUnloadedAsync(old);
        Assert.That(world.IsAreaReady(East), Is.False);
        await world.UpdateAsync([East], 2);
        Assert.That(world.IsAreaReady(East));
        Assert.That(runtime.Explain("A").InstanceId, Is.Not.EqualTo(old));
    }

    [Test]
    public async Task LowBudgetRejectsPeakAndShortensOnlyUnneededGrace()
    {
        var loader = new TestLoader();
        var catalog = new SceneCatalog(new[]
        {
            new SceneDefinition("Terrain").WithPreload(4), new SceneDefinition("A", "Terrain").WithPreload(5),
            new SceneDefinition("B", "Terrain").WithPreload(5)
        });
        await using var runtime = new SceneRuntime(catalog, loader);
        var options = Options(9);
        options.MaxResidentMiB = 9;
        await using var world = new WorldStream(runtime, Areas, options);
        await world.UpdateAsync([East], 0);
        var result = await world.TransferAsync(0, West, 0, _ => true);
        Assert.That(result.Status, Is.EqualTo(TransferStatus.BudgetExceeded));
        Assert.That(world.IsAreaReady(East));
        await world.UpdateAsync([West], 1);
        Assert.That(world.IsAreaReady(West), Is.True);
        Assert.That(runtime.Explain("A").Phase, Is.EqualTo(ScenePhase.Absent));
    }

    [Test]
    public async Task StationaryObserversYieldOptionalHoldsWhenAnExternalOwnerUsesTheBudget()
    {
        var loader = new TestLoader();
        var catalog = new SceneCatalog(new[]
        {
            new SceneDefinition("A").WithPreload(2), new SceneDefinition("B").WithPreload(2),
            new SceneDefinition("UI").WithPreload(2)
        });
        await using var runtime = new SceneRuntime(catalog, loader);
        var options = Options(warm: 50);
        options.MaxResidentMiB = 4;
        await using var world = new WorldStream(runtime, Areas, options);
        await world.UpdateAsync([East], 0);
        Assert.That(runtime.Explain("B").Phase, Is.EqualTo(ScenePhase.Held));

        var other = await runtime.Root.AcquireAsync("UI", SceneMode.Run, "Overlay");
        await world.UpdateAsync([East], .1);
        Assert.That(other.IsValid && world.IsAreaReady(East));
        Assert.That(runtime.Explain("B").Phase, Is.EqualTo(ScenePhase.Absent));
        Assert.That(world.Inspect().Areas.Single(a => a.Key == "B").State, Is.EqualTo(AreaState.BudgetExceeded));
        await other.DisposeAsync();

        await world.UpdateAsync([East], .8);
        Assert.That(runtime.Explain("B").Phase, Is.EqualTo(ScenePhase.Absent), "keep retry backoff");
        await world.UpdateAsync([East], 1.2);
        Assert.That(runtime.Explain("B").Phase, Is.EqualTo(ScenePhase.Held));
    }

    [Test]
    public async Task FixedGridDoesNotScanTenThousandDistantScenesForEachMovement()
    {
        var areas = Enumerable.Range(-5000, 10000)
            .Select(i => new WorldArea("Cell" + i, i * 100, -50, i * 100 + 100, 50)).ToArray();
        var index = new WorldIndex(areas, 50);
        var loader = new TestLoader();
        await using var runtime = new SceneRuntime(new SceneCatalog(areas.Select(a => new SceneDefinition(a.Key))), loader);
        await using var world = new WorldStream(runtime, index, Options());
        await world.UpdateAsync([East], 0);
        var sample = world.Inspect();
        Assert.That(sample.Inspected, Is.LessThan(5));
        Assert.That(sample.Areas.Single().Key.Value, Is.EqualTo("Cell-1"));
        await world.UpdateAsync([West], 1);
        Assert.That(world.Inspect().Areas.Single().Key.Value, Is.EqualTo("Cell0"));
        Assert.That(world.IsAreaReady(Outside), Is.False);
        TestContext.WriteLine($"USG-TEST visited {sample.Inspected} candidates out of {areas.Length}");
    }

    [Test]
    public async Task ForegroundLoadsCanBypassAQueuedHoldOnlyABoundedNumberOfTimes()
    {
        using var gate = new Gate();
        var keys = Enumerable.Range(0, 18).Select(i => new SceneDefinition("Cell" + i)).ToArray();
        var loader = new TestLoader { Loading = (request, _) =>
            request.InstanceId.Key == "Cell0" ? gate.Wait() : Task.CompletedTask };
        await using var runtime = new SceneRuntime(new SceneCatalog(keys), loader);
        var work = keys.Select((d, i) => runtime.Root.AcquireAsync(d.Key, i == 1 ? SceneMode.Hold : SceneMode.Run, "test")).ToArray();
        await gate.Entered;
        gate.Open();
        await Task.WhenAll(work);
        var order = loader.Calls.Where(c => c.Phase == ScenePhase.Loading).Select(c => c.Id.Key).ToList();
        Assert.That(order[1].Value, Is.EqualTo("Cell2"));
        Assert.That(order.IndexOf("Cell1"), Is.InRange(2, 9));
    }
}
