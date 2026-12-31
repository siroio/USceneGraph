using USceneGraph.Navigation;
using USceneGraph.Streaming;
using static USceneGraph.SceneMode;

namespace USceneGraph.Core.Tests;

[NonParallelizable]
public sealed class AllocationTests
{
    private static long Measure(string name, Action step, int samples = 1000, int maxAverageBytes = 0)
    {
        for (int i = 0; i < 64; i++) step();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < samples; i++) step();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        TestContext.WriteLine($"USG-TEST Alloc {name} samples={samples} bytes={bytes} avg={bytes / samples}");
#if !DEBUG
        if (maxAverageBytes > 0)
            Assert.That(bytes, Is.LessThanOrEqualTo((long)maxAverageBytes * samples), name);
#endif
        return bytes;
    }

    [Test]
    public async Task LiveReferencesAndUnchangedDiagnosticsDoNotAllocate()
    {
        SceneActivation area = null!;
        var floor = new SceneRef<string>("Terrain", "Floor");
        var missing = new SceneRef<string>("Terrain", "Absent");
        var loader = new TestLoader
        {
            Starting = (activation, _) =>
            {
                if (activation.InstanceId.Key == "Terrain") activation.Publish("Floor", "ground");
                else area = activation;
                return Task.CompletedTask;
            }
        };
        await using var runtime = loader.Create(new SceneRuntimeOptions { TrackDependencyReads = true });
        var scope = runtime.Root;
        await using var terrain = await scope.AcquireAsync("Terrain", Run, "persistent");
        await using var active = await scope.AcquireAsync("A", Run, "observer");
        var handle = terrain.Require(floor);
        area.Require(floor);
        var previous = runtime.CaptureDiagnostics();

        Assert.Multiple(() =>
        {
            Assert.That(Measure("TryGet", () => Check(handle.TryGet(out _))), Is.Zero);
            Assert.That(Measure("TryResolve", () => Check(scope.TryResolve(floor, out _))), Is.Zero);
            Assert.That(Measure("TryResolveMiss", () => Check(!scope.TryResolve(missing, out _))), Is.Zero);
            Assert.That(Measure("LeaseRequire", () => Check(terrain.Require(floor).TryGet(out _))), Is.Zero);
            Assert.That(Measure("DependencyRequire", () => Check(area.Require(floor).TryGet(out _))), Is.Zero);
            Assert.That(Measure("Explain", () => Check(runtime.Explain("Terrain").Owners.Count == 2)), Is.Zero);
            Assert.That(Measure("History", () => Check(runtime.History().Count == previous.History.Count)), Is.Zero);
            Assert.That(Measure("CachedDiagnostics", () =>
                Check(ReferenceEquals(runtime.CaptureDiagnostics(previous), previous))), Is.Zero);
        });
    }

    [Test]
    public async Task ReadingAnIdleNavigationAndWorldDoesNotAllocate()
    {
        await using var runtime = new SceneRuntime(TestLoader.Towns, new ImmediateLoader());
        var home = new Screen<int>("Home", (_, _) => new EmptyView(), root: true);
        await using var host = new NavigationHost(runtime, new NavigationMap([home]));
        await using var world = new WorldStream(runtime,
            new WorldIndex([new WorldArea("A", 0, 0, 100, 100)]));
        await world.UpdateAsync(new WorldPoint(50, 50), 0);
        Check((await host.ResetAsync(home, 1)).Succeeded);
        Assert.Multiple(() =>
        {
            Assert.That(Measure("NavigationInspect", () => Check(host.Inspect().Entries.Count == 1)), Is.Zero);
            Assert.That(Measure("WorldInspect", () => Check(world.Inspect().Areas.Count == 1)), Is.Zero);
        });
    }

    [Test]
    public void MeasureOpeningAnInactiveCatalog()
    {
        var catalog = new SceneCatalog(Enumerable.Range(0, 1000).Select(i => new SceneDefinition($"Cell-{i}")));
        var loader = new ImmediateLoader();
        Measure("Open1000", () =>
        {
            var runtime = new SceneRuntime(catalog, loader);
            Check(runtime.DisposeAsync().IsCompletedSuccessfully);
        }, 20, maxAverageBytes: 300000);
    }

    [Test]
    public async Task MeasureDiagnosticsWithMostlyInactiveScenes()
    {
        var definitions = Enumerable.Range(0, 1000).Select(i => new SceneDefinition($"Cell-{i}"));
        await using var runtime = new SceneRuntime(new SceneCatalog(definitions), new ImmediateLoader());
        var state = runtime.CaptureDiagnostics();
        await using var active = await runtime.Root.AcquireAsync("Cell-0", Run, "player");
        Measure("Snapshot1000", () =>
        {
            var acquire = runtime.Root.AcquireAsync("Cell-0", Run, "quest");
            Check(acquire.IsCompletedSuccessfully);
            state = runtime.CaptureDiagnostics(state);
            Check(state.Scenes["Cell-0"].Owners.Count == 2);
            Check(acquire.Result.DisposeAsync().IsCompletedSuccessfully);
        }, 50, maxAverageBytes: 45000);
    }

    [Test]
    public async Task MeasureScreenChangesAndIdleUpdates()
    {
        await using var runtime = new SceneRuntime(TestLoader.Towns, new ImmediateLoader());
        var home = new Screen<int>("Home", (_, _) => new EmptyView(), root: true, lifecycle: () => new Page());
        var next = new Screen<int>("Party", (_, _) => new EmptyView(), lifecycle: () => new Page());
        await using var host = new NavigationHost(runtime, new NavigationMap([home, next], new Route(home, next)));
        Check((await host.ResetAsync(home, 1)).Succeeded);
        Assert.That(Measure("Tick", () => host.Tick(.016f)), Is.Zero);
        Measure("PushBack", () =>
        {
            var push = host.PushAsync(next, 1);
            Check(push.IsCompletedSuccessfully && push.Result.Succeeded);
            var back = host.BackAsync();
            Check(back.IsCompletedSuccessfully && back.Result.Succeeded);
        }, 200, maxAverageBytes: 14000);
        Assert.That(host.Inspect().Entries.Count, Is.EqualTo(1));
    }

    private sealed class Page : NavigationNode { }

    private sealed class EmptyView : NavigationView
    {
        public override void SetVisible(bool visible) { }
        public override void SetInput(bool enabled) { }
        public override void Detach() { }
    }

    [TestCase(128)]
    [TestCase(0)]
    public async Task MeasureOwnershipChanges(int historyCapacity)
    {
        await using var runtime = new SceneRuntime(TestLoader.Towns, new ImmediateLoader(),
            new SceneRuntimeOptions { HistoryCapacity = historyCapacity });
        var scope = runtime.Root;
        await using var anchor = await scope.AcquireAsync("Audio", Run, "persistent");
        void RoundTrip(SceneKey key)
        {
            var acquire = scope.AcquireAsync(key, Run, "visit");
            Check(acquire.IsCompletedSuccessfully);
            Check(acquire.Result.DisposeAsync().IsCompletedSuccessfully);
        }

        Measure($"Shared-{historyCapacity}", () => RoundTrip("Audio"), maxAverageBytes: 232);
        Measure($"RunShared-{historyCapacity}", () =>
        {
            var acquire = scope.RunAsync("Audio", "visit");
            Check(acquire.IsCompletedSuccessfully);
            Check(acquire.Result.DisposeAsync().IsCompletedSuccessfully);
        }, maxAverageBytes: 160);
        Measure($"HoldShared-{historyCapacity}", () =>
        {
            var acquire = scope.HoldAsync("Audio", "preload");
            Check(acquire.IsCompletedSuccessfully);
            Check(acquire.Result.DisposeAsync().IsCompletedSuccessfully);
        }, maxAverageBytes: 160);
        Assert.That(Measure($"LeaseLifetime-{historyCapacity}", () =>
            Check(!anchor.Lifetime.IsCancellationRequested)), Is.Zero);

        int notifications = 0;
        Action onReleased = () => notifications++;
        Measure($"SharedWithCallback-{historyCapacity}", () =>
        {
            var acquire = scope.AcquireAsync("Audio", Run, "visit");
            Check(acquire.IsCompletedSuccessfully);
            int before = notifications;
            using var subscription = acquire.Result.Lifetime.Register(onReleased);
            Check(acquire.Result.DisposeAsync().IsCompletedSuccessfully && notifications == before + 1);
        }, maxAverageBytes: 480);

        Measure($"LoadUnload-{historyCapacity}", () => RoundTrip("A"), 200, maxAverageBytes: 8000);
        Measure($"Diamond-{historyCapacity}", () => RoundTrip("Game"), 200, maxAverageBytes: 16000);
        Check(anchor.IsValid && runtime.Explain("Terrain").Phase == ScenePhase.Absent);
    }

    [Test]
    public async Task MovingWhileTheSameLoadIsPendingDoesNotAllocate()
    {
        using var gate = new Gate();
        var loader = new TestLoader { Loading = (_, _) => gate.Wait() };
        await using var runtime = loader.Create();
        await using var world = new WorldStream(runtime,
            new WorldIndex([new WorldArea("A", 0, 0, 100, 100)]));
        var point = new[] { new WorldPoint(50, 50) };
        var pending = world.UpdateAsync(point, 0);
        try
        {
            await gate.Entered;
            int step = 0;
            Assert.That(Measure("MovingWhileLoading", () =>
            {
                point[0] = new WorldPoint(50 + ++step * .001, 50);
                Check(ReferenceEquals(world.UpdateAsync(point, step), pending));
            }), Is.Zero);
        }
        finally
        {
            gate.Open();
            await pending;
        }
        Assert.That(world.IsAreaReady(point[0]));
        Assert.That(loader.Count("A"), Is.EqualTo(1));
    }

    [Test]
    public async Task MeasureCrossingBetweenPinnedAreas()
    {
        var catalog = new SceneCatalog([new SceneDefinition("Terrain").WithPreload(2),
            new SceneDefinition("A", "Terrain").WithPreload(1), new SceneDefinition("B", "Terrain").WithPreload(1)]);
        await using var runtime = new SceneRuntime(catalog, new ImmediateLoader());
        await using var world = new WorldStream(runtime,
            new WorldIndex([new WorldArea("A", -10, 0, 0, 10), new WorldArea("B", 0, 0, 10, 10)]),
            new WorldOptions { EnterRadius = 1, ExitRadius = 2, ExitGraceSeconds = 0, MaxResidentMiB = 4 });
        await using var a = await world.PinAsync(runtime.Root, "A", Run, "quest");
        await using var b = await world.PinAsync(runtime.Root, "B", Run, "quest");
        var point = new[] { new WorldPoint(5, 5) };
        int step = 0;
        Measure("WorldCrossing", () =>
        {
            point[0] = new WorldPoint(++step % 2 == 0 ? -5 : 5, 5);
            Check(world.UpdateAsync(point, step).IsCompletedSuccessfully && world.IsAreaReady(point[0]));
        }, 200, maxAverageBytes: 1400);
        Assert.That(Measure("SingleObserver", () =>
        {
            var position = new WorldPoint(-5 + ++step * .001, 5);
            Check(world.UpdateAsync(position, step).IsCompletedSuccessfully && world.IsAreaReady(position));
        }), Is.Zero);
        Measure("Transfer", () =>
        {
            var target = new WorldPoint(++step % 2 == 0 ? -5 : 5, 5);
            var task = world.TransferAsync(0, target, 0, static _ => true);
            Check(task.IsCompletedSuccessfully && task.Result.Status == TransferStatus.Arrived &&
                world.IsAreaReady(target));
        }, 200, maxAverageBytes: 3500);
        Assert.That(world.Inspect().Areas.Count, Is.EqualTo(1));
    }

    private static void Check(bool valid)
    {
        if (!valid) throw new InvalidOperationException("Expected a successful synchronous operation.");
    }

    private sealed class ImmediateLoader : ISceneLoader, ISceneInstance
    {
        private readonly Task<ISceneInstance> _loaded;
        public ImmediateLoader() => _loaded = Task.FromResult<ISceneInstance>(this);
        public Task<ISceneInstance> LoadAsync(SceneLoadRequest request, CancellationToken token) => _loaded;
        public void Validate() { }
        public Task ActivateAsync(SceneActivation activation, CancellationToken lifetime) => Task.CompletedTask;
        public Task DeactivateAsync(CancellationToken cleanup) => Task.CompletedTask;
        public Task UnloadAsync(CancellationToken cleanup) => Task.CompletedTask;
    }
}
