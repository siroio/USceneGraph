using System.Diagnostics;
using USceneGraph.Streaming;

namespace USceneGraph.Core.Tests;

[TestFixture, NonParallelizable]
public sealed class WorldScaleTests
{
    // Moving observers in a 10 km × 10 km catalog. No simulated I/O delays.
    [Test]
    public async Task WalkTwoObserversAcrossTheMapAndReleaseEverythingExceptAnIndependentPin()
    {
        const int width = 100;
        var areas = (from z in Enumerable.Range(-50, width)
                     from x in Enumerable.Range(-50, width)
                     select new WorldArea($"Tile_{x}_{z}", x * 100, z * 100, x * 100 + 100, z * 100 + 100)).ToArray();
        var index = new WorldIndex(areas);
        var loader = new TestLoader();
        var definitions = areas.Select(a => new SceneDefinition(a.Key, "Terrain").WithPreload(2))
            .Append(new SceneDefinition("Terrain").WithPreload(16));
        await using var runtime = new SceneRuntime(new SceneCatalog(definitions), loader);
        await using var world = new WorldStream(runtime, index, new WorldOptions
        {
            EnterRadius = 14, ExitRadius = 24, ExitGraceSeconds = .25, PreloadRadius = 110,
            MaxResidentMiB = 80, ConcurrentRequests = 4
        });
        var pin = await world.PinAsync(runtime.Root, "Tile_-49_0", SceneMode.Hold, "Quest");
        WorldPoint[] points = [new(-4850, 50), new(4850, 50)];
        await world.UpdateAsync(points, 0);
        Assert.That(world.IsAreaReady(points[0]) && world.IsAreaReady(points[1]));
        var before = world.Inspect();
        for (int i = 0; i < 64; i++) await world.UpdateAsync(points, 0);
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
            if (!world.UpdateAsync(points, i * .001).IsCompletedSuccessfully)
                Assert.Fail("Stationary observers scheduled new work.");
        long idleBytes = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.That(world.Inspect().Revision, Is.EqualTo(before.Revision));

        // Prime the second planning buffer once after the initial load.
        points[0] = new WorldPoint(-4850.01, 50);
        await world.UpdateAsync(points, 1);
        Assert.That(world.IsAreaReady(points[0]));
        const int samples = 1000;
        start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < samples; i++)
        {
            points[0] = new WorldPoint(-4850 + i * .001, 50);
            if (!world.UpdateAsync(points, i * .001 + 1).IsCompletedSuccessfully || !world.IsAreaReady(points[0]))
                Assert.Fail("Nearby movement changed residency.");
        }
        long nearBytes = GC.GetAllocatedBytesForCurrentThread() - start;
        TestContext.WriteLine($"USG-TEST steady observers bytes/{samples} steps idle={idleBytes} nearby+ready={nearBytes}");

        Assert.That(idleBytes, Is.LessThan(1024), "stationary update should not allocate per frame");
        Assert.That(nearBytes, Is.LessThan(1024), "movement inside a stable neighborhood should reuse buffers");

        const int frames = 388;
        int mostVisited = 0, peak = 0;
        var watch = Stopwatch.StartNew();
        for (int step = 1; step <= frames; step++)
        {
            double x = -4850 + step * 25;
            points[0] = new WorldPoint(x, 50);
            points[1] = new WorldPoint(-x, 50);
            await world.UpdateAsync(points, 2 + step * .125);
            var snapshot = world.Inspect();
            mostVisited = Math.Max(mostVisited, snapshot.Inspected);
            peak = Math.Max(peak, snapshot.Areas.Count);
            if (!world.IsAreaReady(points[0]) || !world.IsAreaReady(points[1]) ||
                snapshot.LastError != null || snapshot.Areas.Any(a => a.State is AreaState.Failed
                    or AreaState.BudgetExceeded or AreaState.Waiting))
                Assert.Fail($"Invalid state on step {step}: {snapshot.LastError}");
            if (x == 0)
                Assert.That(snapshot.Areas.Single(a => a.Key.Value == "Tile_0_0").Observers, Is.EqualTo(2));
        }
        watch.Stop();
        Assert.That(mostVisited, Is.LessThanOrEqualTo(50));
        Assert.That(peak, Is.LessThanOrEqualTo(30));
        Assert.That(loader.Count("Tile_-49_0"), Is.EqualTo(1));
        Assert.That(loader.Count("Terrain"), Is.EqualTo(1));
        await world.UpdateAsync(Array.Empty<WorldPoint>(), 60);
        Assert.That(world.Inspect().Areas, Is.Empty);
        Assert.That(pin.IsValid);
        Assert.That(runtime.Explain("Terrain").Phase, Is.EqualTo(ScenePhase.Held));
        await pin.DisposeAsync();
        await runtime.WhenIdleAsync();
        var loaded = loader.Calls.Where(c => c.Phase == ScenePhase.Loading).Select(c => c.Id).ToArray();
        var unloaded = loader.Calls.Where(c => c.Phase == ScenePhase.Unloading).Select(c => c.Id);
        Assert.That(unloaded, Is.EquivalentTo(loaded));
        TestContext.WriteLine($"USG-TEST grid={areas.Length} observers=2 steps={frames} " +
            $"visited<={mostVisited} desired<={peak} generations={loaded.Length} elapsed={watch.ElapsedMilliseconds}ms");
    }
}
