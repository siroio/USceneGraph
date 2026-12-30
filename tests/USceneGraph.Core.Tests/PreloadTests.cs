namespace USceneGraph.Core.Tests;

public sealed class PreloadTests
{
    private static SceneDefinition Area(string key, int cost, params SceneKey[] next) =>
        new SceneDefinition(key).WithPreload(cost, 0, next);

    private static SceneCatalog Branches(int depth = 1) => new([
        Area("A", 4, "B", "C"), Area("D", 4, "B"), Area("B", 8, "A", "C"),
        Area("C", 4, "End"), Area("End", 5)
    ], new ScenePreloadLimits(depth, 3, 20));

    [Test]
    public void PreloadEdgesAreValidatedButNeverBecomeHardDependencies()
    {
        SceneKey[] next = ["B"];
        var catalog = new SceneCatalog([Area("A", 4, next), Area("B", 8, "A")]);
        next[0] = "Missing";
        Assert.That(catalog["A"].PreloadTargets.Single().Value, Is.EqualTo("B"));
        Assert.That(catalog["A"].Requires, Is.Empty);
        Assert.That(catalog.PlanPreloads(["A"]), Is.Empty, "existing catalogs stay off by default");
        Assert.Throws<ArgumentOutOfRangeException>(() => new ScenePreloadLimits(-1, 1, 4));
        Assert.Throws<ArgumentOutOfRangeException>(() => Area("A", -1));
        foreach (var targets in new SceneKey[][] { ["A"], ["B", "B"], ["Missing"] })
            Assert.Throws<SceneCatalogException>(() => new SceneCatalog([Area("A", 4, targets), Area("B", 8)]));
    }

    [Test]
    public async Task FirstDirectRunOfAnActiveDependencyStartsPreloadingUntilTheLastDirectReturn()
    {
        var catalog = new SceneCatalog([new SceneDefinition("Game", "A"), Area("A", 1, "B"), Area("B", 1)],
            new ScenePreloadLimits(1, 1, 2));
        await using var runtime = new SceneRuntime(catalog, new TestLoader());
        await using var game = await runtime.Root.AcquireAsync("Game", SceneMode.Run, "play");
        Assert.That(runtime.Explain("B").Phase, Is.EqualTo(ScenePhase.Absent));

        var first = await runtime.Root.AcquireAsync("A", SceneMode.Run, "first");
        await runtime.WhenIdleAsync();
        var held = runtime.Explain("B");
        Assert.That(held.Phase, Is.EqualTo(ScenePhase.Held));
        var second = await runtime.Root.AcquireAsync("A", SceneMode.Run, "second");
        await first.DisposeAsync();
        Assert.That(runtime.Explain("B").InstanceId, Is.EqualTo(held.InstanceId));
        Assert.That(runtime.Explain("B").Owners.Count, Is.EqualTo(1));

        await second.DisposeAsync();
        await runtime.WhenIdleAsync();
        Assert.That(runtime.Explain("B").Phase, Is.EqualTo(ScenePhase.Absent));
        Assert.That(runtime.Explain("A").Phase, Is.EqualTo(ScenePhase.Active));
    }

    [Test]
    public void ALongCyclicWorldIsTraversedOnceAndStillRespectsTheSceneLimit()
    {
        const int count = 10000;
        var ring = Enumerable.Range(0, count).Select(i => Area($"Cell{i}", 1, $"Cell{(i + 1) % count}"));
        var catalog = new SceneCatalog(ring, new ScenePreloadLimits(int.MaxValue, 3, 3));
        var plan = catalog.PlanPreloads(["Cell0", "Cell5000"]);
        Assert.That(plan.Count, Is.EqualTo(count - 2));
        Assert.That(plan.Select(x => x.Key).Distinct().Count(), Is.EqualTo(plan.Count));
        Assert.That(plan.Max(x => x.Distance), Is.EqualTo(count / 2 - 1));
        Assert.That(plan.Where(x => x.State == ScenePreloadState.Selected).Select(x => x.Key.Value),
            Is.EqualTo(new[] { "Cell1", "Cell5001", "Cell2" }));
        Assert.That(plan.Skip(3).All(x => x.State == ScenePreloadState.Limit), Is.True);
    }

    [Test]
    public void MultipleRootsUseShortestDistanceThenPriorityThenStableIdAndCostOfTheUnion()
    {
        var catalog = new SceneCatalog([
            Area("Home", 1, "Z", "Y", "X", "NoEstimate", "Expensive"),
            Area("Other", 1, "Y"), Area("Ground", 10), Area("NoEstimate", 0),
            new SceneDefinition("Z", "Ground").WithPreload(2, 3, "Home"),
            new SceneDefinition("X", "Ground").WithPreload(3, 0, "Other", "Y"),
            new SceneDefinition("Y", "Ground").WithPreload(3, 0, "X", "Next"),
            Area("Expensive", 19), Area("Next", 1)
        ], new ScenePreloadLimits(3, 3, 18));
        var plan = catalog.PlanPreloads(["Other", "Home", "Home"]);
        Assert.That(plan.Where(x => x.State == ScenePreloadState.Selected).Select(x => x.Key.Value),
            Is.EqualTo(new[] { "Z", "X", "Y" }));
        Assert.That(plan.Where(x => x.State == ScenePreloadState.Selected).Sum(x => x.AdditionalMiB), Is.EqualTo(18));
        Assert.AreEqual(ScenePreloadState.MissingEstimate, plan.Single(x => x.Key == "NoEstimate").State);
        Assert.AreEqual(ScenePreloadState.OverBudget, plan.Single(x => x.Key == "Expensive").State);
        Assert.AreEqual(ScenePreloadState.Limit, plan.Single(x => x.Key == "Next").State);
        Assert.AreEqual(2, plan.Single(x => x.Key == "Next").Distance);
        Assert.AreEqual(1, plan.Single(x => x.Key == "Y").Distance);
        Assert.That(plan.Any(x => x.Key == "Home" || x.Key == "Other"), Is.False);
    }

    [Test]
    public void RunningDependenciesAreAlreadyPaidAndUnknownAdditionalDependenciesPreventPreload()
    {
        var catalog = new SceneCatalog([
            new SceneDefinition("Home", "Ground").WithPreload(50, 0, "Good", "Bad"),
            new SceneDefinition("Good", "Ground").WithPreload(5),
            new SceneDefinition("Bad", "Unknown").WithPreload(1),
            Area("Ground", 40), Area("Unknown", 0)
        ], new ScenePreloadLimits(1, 2, 5));
        var plan = catalog.PlanPreloads(["Home"]);
        Assert.AreEqual(ScenePreloadState.MissingEstimate, plan.Single(x => x.Key == "Bad").State);
        Assert.AreEqual(5, plan.Single(x => x.Key == "Good").AdditionalMiB);
        Assert.AreEqual(ScenePreloadState.Selected, plan.Single(x => x.Key == "Good").State);
    }

    [Test]
    public async Task OnlyGrantedDirectRunsStartPreloadsAndOwnersShareOneIndependentClaim()
    {
        var loader = new TestLoader();
        await using var runtime = new SceneRuntime(Branches(), loader);
        var hold = await runtime.Root.AcquireAsync("A", SceneMode.Hold, "cache");
        Assert.Zero(loader.Count("B"));
        var a = await runtime.Root.AcquireAsync("A", SceneMode.Run, "world");
        var d = await runtime.Root.AcquireAsync("D", SceneMode.Run, "map");
        await runtime.WhenIdleAsync();
        var loaded = runtime.Explain("B");
        Assert.AreEqual(ScenePhase.Held, loaded.Phase);
        Assert.AreEqual(ScenePreloadState.Held, loaded.Preload!.State);
        Assert.AreEqual("App/AutoPreload", loaded.Owners.Single().OwnerPath);
        Assert.AreEqual(new SceneKey("A"), loaded.Preload.Source);
        Assert.Zero(loader.Count("B", ScenePhase.Starting));
        Assert.Zero(loader.Count("End"));
        await a.DisposeAsync();
        await runtime.WhenIdleAsync();
        var b = runtime.Explain("B");
        Assert.AreEqual(new SceneKey("D"), b.Preload!.Source);
        Assert.AreEqual(loaded.Owners.Single().LeaseId, b.Owners.Single().LeaseId);
        Assert.AreEqual(new SceneKey("D"), b.Owners.Single().Preload!.Source);
        Assert.AreEqual(ScenePhase.Absent, runtime.Explain("C").Phase);
        var manual = await runtime.Root.AcquireAsync("B", SceneMode.Hold, "quest");
        await d.DisposeAsync();
        await runtime.WhenIdleAsync();
        Assert.AreEqual("quest", runtime.Explain("B").Owners.Single().Reason);
        Assert.IsNull(runtime.Explain("B").Preload);
        await manual.DisposeAsync();
        await hold.DisposeAsync();
        Assert.AreEqual(1, loader.Count("B"));
        Assert.AreEqual(1, loader.Count("B", ScenePhase.Unloading));
    }

    [Test]
    public async Task PromotionReusesTheHeldInstanceAndEvictingWhileInUseCannotStopIt()
    {
        var loader = new TestLoader();
        await using var runtime = new SceneRuntime(Branches(2), loader);
        var home = await runtime.Root.AcquireAsync("A", SceneMode.Run, "screen");
        await runtime.WhenIdleAsync();
        var cached = runtime.Explain("B").InstanceId;
        var quest = await runtime.Root.AcquireAsync("B", SceneMode.Run, "open");
        await home.DisposeAsync();
        Assert.AreEqual(cached, quest.InstanceId);
        Assert.AreEqual(ScenePreloadState.Consumed, runtime.Explain("B").Preload!.State);
        Assert.AreEqual("open", runtime.Explain("B").Owners.Single().Reason);
        await runtime.SetPreloadLimitsAsync(new ScenePreloadLimits(0, 0, 0));
        await runtime.WhenIdleAsync();
        Assert.Zero(loader.Count("B", ScenePhase.Stopping));
        Assert.IsTrue(quest.IsValid);
        Assert.AreEqual(ScenePhase.Absent, runtime.Explain("C").Phase);
        await quest.DisposeAsync();
        Assert.AreEqual(1, loader.Count("B", ScenePhase.Unloading));
        Assert.IsNull(runtime.Explain("B").Preload);
    }

    [Test]
    public async Task ANewRunCanAdoptAStillLoadingPreloadWhenTheOriginLeaves()
    {
        using var gate = new Gate();
        var loader = new TestLoader { Loading = (r, _) => r.InstanceId.Key == "B" ? gate.Wait() : Task.CompletedTask };
        await using var runtime = new SceneRuntime(Branches(), loader);
        var home = await runtime.Root.AcquireAsync("A", SceneMode.Run, "screen");
        await gate.Entered;
        var opening = runtime.Root.AcquireAsync("B", SceneMode.Run, "next");
        await home.DisposeAsync();
        gate.Open();
        var next = await opening;
        Assert.AreEqual(ScenePreloadState.Consumed, runtime.Explain("B").Preload!.State);
        Assert.IsNull(runtime.Explain("B").Owners.Single().Preload);
        Assert.AreEqual(1, loader.Count("B"));
        Assert.Zero(loader.Count("B", ScenePhase.Unloading));
        await next.DisposeAsync();
        await runtime.WhenIdleAsync();
        Assert.AreEqual(1, loader.Count("B", ScenePhase.Unloading));
    }

    [Test]
    public async Task LateResultsAreReturnedAndForegroundRunsPassQueuedSpeculation()
    {
        using var gate = new Gate();
        var loader = new TestLoader { Loading = (r, _) => r.InstanceId.Key == "B" ? gate.Wait() : Task.CompletedTask };
        await using var runtime = new SceneRuntime(Branches(), loader);
        var home = await runtime.Root.AcquireAsync("A", SceneMode.Run, "screen");
        await gate.Entered;
        var urgent = runtime.Root.AcquireAsync("End", SceneMode.Run, "urgent");
        gate.Open();
        await urgent;
        await runtime.WhenIdleAsync();
        Assert.That(loader.Calls.Where(x => x.Phase == ScenePhase.Loading).Select(x => x.Id.Key.Value),
            Is.EqualTo(new[] { "A", "B", "End", "C" }));
        await home.DisposeAsync();
        await runtime.WhenIdleAsync();
        Assert.Zero(loader.Count("B", ScenePhase.Starting));
        Assert.AreEqual(1, loader.Count("B", ScenePhase.Unloading));
    }

    [Test]
    public async Task EvictionDuringNativeLoadDoesNotStartAnActivationOrRaceItsUnload()
    {
        using var gate = new Gate();
        var loader = new TestLoader { Loading = (r, _) => r.InstanceId.Key == "B" ? gate.Wait() : Task.CompletedTask };
        await using var runtime = new SceneRuntime(Branches(), loader);
        var home = await runtime.Root.AcquireAsync("A", SceneMode.Run, "screen");
        await gate.Entered;
        await runtime.SetPreloadLimitsAsync(ScenePreloadLimits.Disabled);
        Assert.AreEqual(SceneMode.None, runtime.Explain("B").Target);
        Assert.AreEqual(0, runtime.CaptureDiagnostics().PreloadLimits.Depth);
        Assert.Zero(loader.Count("B", ScenePhase.Unloading));
        gate.Open();
        await runtime.WhenIdleAsync();
        Assert.Zero(loader.Count("B", ScenePhase.Starting));
        Assert.Zero(loader.Count("C"));
        Assert.AreEqual(1, loader.Count("B", ScenePhase.Unloading));
        Assert.IsTrue(home.IsValid);
    }

    [Test]
    public async Task ShutdownWaitsForPendingPreloadsAndNestedDependenciesCannotStartOtherPlans()
    {
        using var gate = new Gate();
        var catalog = new SceneCatalog([
            new SceneDefinition("World", "Ground").WithPreload(1, 0, "Next"),
            Area("Ground", 1, "ShouldNotLoad"), Area("Next", 1), Area("ShouldNotLoad", 1)
        ], new ScenePreloadLimits(1, 4, 5));
        var loader = new TestLoader { Loading = (r, _) => r.InstanceId.Key == "Next" ? gate.Wait() : Task.CompletedTask };
        var runtime = new SceneRuntime(catalog, loader);
        await runtime.Root.AcquireAsync("World", SceneMode.Run, "world");
        await gate.Entered;
        var close = runtime.DisposeAsync().AsTask();
        Assert.IsFalse(close.IsCompleted);
        gate.Open();
        await close.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Zero(loader.Count("ShouldNotLoad"));
        Assert.AreEqual(1, loader.Count("Next", ScenePhase.Unloading));
        Assert.IsTrue(runtime.IsRetired);
        Assert.That(runtime.CaptureDiagnostics().Scenes.Values.All(s => s.Phase == ScenePhase.Absent), Is.True);
    }

    [Test]
    public async Task ARejectedActivationAndAnUnrelatedManualScopeWithTheSameNameCannotTriggerPreload()
    {
        var loader = new TestLoader
        {
            Starting = (r, _) => r.InstanceId.Key == "A"
                ? Task.FromException(new InvalidOperationException("rejected")) : Task.CompletedTask
        };
        await using var runtime = new SceneRuntime(Branches(), loader);
        var user = runtime.Root.CreateChild("AutoPreload");
        var manual = await user.AcquireAsync("End", SceneMode.Hold, "personal");
        Assert.ThrowsAsync<SceneOperationException>(async () => await user.AcquireAsync("A", SceneMode.Run, "start"));
        await runtime.WhenIdleAsync();
        Assert.Zero(loader.Count("B"));
        Assert.Zero(loader.Count("C"));
        await runtime.SetPreloadLimitsAsync(ScenePreloadLimits.Disabled);
        Assert.IsTrue(manual.IsValid);
    }

    [Test]
    public async Task ChangingDepthAndCountKeepsTheSharedPrefixAndRearmsFailedCandidatesAfterExit()
    {
        var loader = new TestLoader();
        await using var runtime = new SceneRuntime(Branches(0), loader);
        var a = await runtime.Root.AcquireAsync("A", SceneMode.Run, "first");
        var second = await runtime.Root.AcquireAsync("A", SceneMode.Run, "second");
        Assert.Zero(loader.Count("B"));
        await runtime.SetPreloadLimitsAsync(new ScenePreloadLimits(2, 3, 20));
        await runtime.WhenIdleAsync();
        Assert.AreEqual(1, loader.Count("End"));
        await a.DisposeAsync();
        await runtime.SetPreloadLimitsAsync(new ScenePreloadLimits(2, 1, 20));
        await runtime.WhenIdleAsync();
        Assert.AreEqual(1, loader.Count("B"));
        Assert.AreEqual(ScenePreloadState.Limit, runtime.Explain("C").Preload!.State);
        Assert.AreEqual(ScenePhase.Absent, runtime.Explain("End").Phase);
        Assert.IsTrue(await runtime.ReportUnloadedAsync(runtime.Explain("B").InstanceId));
        await runtime.WhenIdleAsync();
        Assert.AreEqual(ScenePreloadState.Failed, runtime.Explain("B").Preload!.State);
        await second.DisposeAsync();
        await runtime.Root.AcquireAsync("A", SceneMode.Run, "third");
        await runtime.WhenIdleAsync();
        Assert.AreEqual(2, loader.Count("B"));
    }

    [Test]
    public async Task PreloadFailureDoesNotRetryOrBreakTheActiveSceneOrFutureManualRequests()
    {
        int failures = 0;
        var loader = new TestLoader
        {
            Loading = (r, _) => r.InstanceId.Key == "B" && failures++ == 0
                ? Task.FromException(new IOException("unavailable")) : Task.CompletedTask
        };
        await using var runtime = new SceneRuntime(Branches(), loader);
        var home = await runtime.Root.AcquireAsync("A", SceneMode.Run, "screen");
        await runtime.WhenIdleAsync();
        Assert.IsTrue(home.IsValid);
        Assert.AreEqual(1, loader.Count("B"));
        Assert.AreEqual(ScenePreloadState.Failed, runtime.Explain("B").Preload!.State);
        var manual = await runtime.Root.AcquireAsync("B", SceneMode.Run, "retry");
        Assert.IsTrue(manual.IsValid);
        Assert.AreEqual(2, loader.Count("B"));
        await home.DisposeAsync();
    }
}
