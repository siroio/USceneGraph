using USceneGraph.Multiplayer;

namespace USceneGraph.Core.Tests;

public sealed class SceneTimelineTests
{
    [Test]
    public async Task ResimulationCannotRunOrReleaseUntilTheServerConfirms()
    {
        var loader = new TestLoader();
        await using var runtime = loader.Create();
        await using var timeline = new SceneTimeline(runtime.Root);
        timeline.Set(100, "A");
        timeline.Set(102, "B");
        timeline.Release(108);
        Assert.That(loader.Calls, Is.Empty);
        Assert.That(timeline.RollbackFrom(102), Is.EqualTo(2));
        timeline.Set(102, "Audio");
        timeline.Set(102, "A");
        await timeline.ConfirmThroughAsync(100);
        var first = timeline.Current;
        Assert.That(first?.Key, Is.EqualTo((SceneKey)"A"));
        await timeline.ConfirmThroughAsync(102);
        await timeline.ConfirmThroughAsync(102);
        await timeline.ConfirmThroughAsync(98);
        Assert.That(timeline.ConfirmedThrough, Is.EqualTo(102));
        Assert.That(timeline.Current, Is.EqualTo(first));
        Assert.That(loader.Count("A", ScenePhase.Starting), Is.EqualTo(1));
        Assert.That(loader.Count("B") + loader.Count("Audio"), Is.Zero);
        Assert.That(timeline.PendingCount, Is.Zero);

        timeline.Release(110);
        await timeline.ConfirmThroughAsync(109);
        Assert.That(timeline.Current, Is.EqualTo(first));
        await timeline.ConfirmThroughAsync(110);
        await timeline.ConfirmThroughAsync(110);
        Assert.That(timeline.Current, Is.Null);
        Assert.That(loader.Count("A", ScenePhase.Unloading), Is.EqualTo(1));
        Assert.That(loader.Count("Terrain", ScenePhase.Unloading), Is.EqualTo(1));
    }

    [Test]
    public async Task AConfirmedHandoffReusesTheHeldInstanceAndTheSharedTerrain()
    {
        var loader = new TestLoader();
        await using var runtime = loader.Create();
        await using var timeline = new SceneTimeline(runtime.Root);
        timeline.Set(1, "A", SceneMode.Hold);
        timeline.Set(2, "A");
        timeline.Set(3, "B");
        await timeline.ConfirmThroughAsync(1);
        Assert.That(timeline.Mode, Is.EqualTo(SceneMode.Hold));
        Assert.That(runtime.Explain("A").Phase, Is.EqualTo(ScenePhase.Held));
        var generation = timeline.Current;
        await timeline.ConfirmThroughAsync(2);
        Assert.That(timeline.Mode, Is.EqualTo(SceneMode.Run));
        Assert.That(timeline.Current, Is.EqualTo(generation));
        await timeline.ConfirmThroughAsync(3);
        Assert.That(timeline.Current?.Key, Is.EqualTo((SceneKey)"B"));
        Assert.That(loader.Count("Terrain"), Is.EqualTo(1));
        Assert.That(loader.Count("Terrain", ScenePhase.Unloading), Is.Zero);
        Assert.That(runtime.Explain("A").Phase, Is.EqualTo(ScenePhase.Absent));
        await timeline.DisposeAsync();
        Assert.That(runtime.Explain("Terrain").Phase, Is.EqualTo(ScenePhase.Absent));
    }

    [Test]
    public async Task LaterConfirmationDuringLoadDrainsInOrderAndPredictionsStayEditable()
    {
        using var gate = new Gate();
        var loader = new TestLoader { Loading = (r, _) => r.InstanceId.Key == "A" ? gate.Wait() : Task.CompletedTask };
        await using var runtime = loader.Create();
        await using var timeline = new SceneTimeline(runtime.Root);
        timeline.Set(10, "A");
        var first = timeline.ConfirmThroughAsync(10).AsTask();
        try
        {
            await gate.Entered;
            timeline.Set(11, "B");
            var second = timeline.ConfirmThroughAsync(11).AsTask();
            Assert.That(timeline.ConfirmThroughAsync(10).IsCompleted, Is.False);
            Assert.Throws<ArgumentOutOfRangeException>(() => timeline.RollbackFrom(11));
            Assert.Throws<ArgumentOutOfRangeException>(() => timeline.Set(11, "Audio"));
            timeline.Release(12);
            Assert.That(timeline.RollbackFrom(12), Is.EqualTo(1));
            Assert.That(second.IsCompleted, Is.False);
            gate.Open();
            await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally { gate.Open(); }
        CollectionAssert.AreEqual(new SceneKey[] { "A", "B" }, loader.Calls
            .Where(c => c.Phase == ScenePhase.Starting && c.Id.Key != "Terrain").Select(c => c.Id.Key));
        Assert.That(timeline.Current?.Key, Is.EqualTo((SceneKey)"B"));
        Assert.That(loader.Count("Terrain"), Is.EqualTo(1));
    }

    [Test]
    public async Task FailurePreservesLastGoodSceneAndSameConfirmationRetriesOnlyTheFailedChange()
    {
        var loader = new TestLoader();
        await using var runtime = loader.Create();
        await using var timeline = new SceneTimeline(runtime.Root);
        timeline.Set(1, "A");
        timeline.Set(2, "B");
        int faults = 0;
        loader.Loading = (q, _) => q.InstanceId.Key == "B" && faults++ == 0
            ? Task.FromException(new InvalidOperationException("unavailable")) : Task.CompletedTask;
        Assert.CatchAsync<SceneOperationException>(async () => await timeline.ConfirmThroughAsync(2));
        Assert.That(timeline.Current?.Key, Is.EqualTo((SceneKey)"A"));
        Assert.That(timeline.PendingCount, Is.EqualTo(1));
        Assert.That(timeline.ConfirmedThrough, Is.EqualTo(2));
        await timeline.ConfirmThroughAsync(2);
        Assert.That(timeline.Current?.Key, Is.EqualTo((SceneKey)"B"));
        Assert.That(loader.Count("A"), Is.EqualTo(1));
        Assert.That(loader.Count("B"), Is.EqualTo(2));
        Assert.That(loader.Count("Terrain", ScenePhase.Unloading), Is.Zero);
    }

    [Test]
    public async Task AFullRingNeverOverwritesAConfirmedOrPredictedChange()
    {
        await using var runtime = new TestLoader().Create();
        Assert.Throws<ArgumentOutOfRangeException>(() => new SceneTimeline(runtime.Root, 0));
        await using var timeline = new SceneTimeline(runtime.Root, 2);
        Assert.Throws<ArgumentException>(() => timeline.Set(0, default));
        Assert.Throws<ArgumentException>(() => timeline.Set(0, "Missing"));
        Assert.Throws<ArgumentOutOfRangeException>(() => timeline.Set(0, "A", (SceneMode)50));
        Assert.Throws<ArgumentOutOfRangeException>(() => timeline.Release(-1));
        timeline.Set(0, "A");
        timeline.Set(2, "B");
        Assert.Throws<ArgumentOutOfRangeException>(() => timeline.Set(1, "Audio"));
        Assert.Throws<InvalidOperationException>(() => timeline.Release(3));
        timeline.Set(2, "Audio");
        await timeline.ConfirmThroughAsync(0);
        timeline.Release(5);
        Assert.That(timeline.RollbackFrom(3), Is.EqualTo(1));
        timeline.Set(4, "B");
        await timeline.ConfirmThroughAsync(3);
        Assert.That(timeline.Current?.Key, Is.EqualTo((SceneKey)"Audio"));
        await timeline.ConfirmThroughAsync(4);
        Assert.That(timeline.Current?.Key, Is.EqualTo((SceneKey)"B"));
    }

    [Test]
    public async Task DisconnectDuringConfirmationCancelsPendingWorkAndDiscardsPredictions()
    {
        using var gate = new Gate();
        var loader = new TestLoader { Loading = (_, _) => gate.Wait() };
        await using var runtime = loader.Create();
        await using var timeline = new SceneTimeline(runtime.Root);
        timeline.Set(1, "Audio");
        timeline.Set(2, "A");
        var pending = timeline.ConfirmThroughAsync(1).AsTask();
        try
        {
            await gate.Entered;
            var closing = timeline.DisposeAsync().AsTask();
            gate.Open();
            await closing.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.CatchAsync<OperationCanceledException>(async () => await pending);
            Assert.That(timeline.Current, Is.Null);
            Assert.That(timeline.PendingCount, Is.Zero);
            Assert.Throws<ObjectDisposedException>(() => timeline.Set(3, "A"));
            Assert.That(loader.Count("A"), Is.Zero);
        }
        finally { gate.Open(); }
    }

    [Test]
    public async Task ReplayingLateInputsHasExactlyTheSameSceneEffectsAsKnowingBothPlayersInputs()
    {
        const int ticks = 2048;
        const int window = 9;
        const long origin = (long)uint.MaxValue - 128;
        var input = new Random(3417);
        var attacks = new bool[ticks];
        var blocks = new bool[ticks];
        for (int i = 0; i < ticks; i++)
        {
            attacks[i] = input.Next(3) == 0;
            blocks[i] = input.Next(2) == 0;
        }

        int Step(SceneTimeline timeline, int i, int damage, bool block)
        {
            if (i % 32 == 0)
            {
                damage = 0;
                timeline.Set(origin + i, "A");
            }
            else if (i % 32 == 31) timeline.Release(origin + i);
            else if (attacks[i] && !block)
            {
                damage++;
                if (damage == 5) timeline.Set(origin + i, "B");
            }
            return damage;
        }

        var expected = new TestLoader();
        var actual = new TestLoader();
        await using var referenceRuntime = expected.Create();
        await using var replayRuntime = actual.Create();
        await using var reference = new SceneTimeline(referenceRuntime.Root, window);
        await using var replay = new SceneTimeline(replayRuntime.Root, window);
        int known = 0, corrected = 0, discarded = 0;
        for (int i = 0; i < ticks; i++)
        {
            known = Step(reference, i, known, blocks[i]);
            await reference.ConfirmThroughAsync(origin + i);
            discarded += replay.RollbackFrom(origin + i);
            corrected = Step(replay, i, corrected, blocks[i]);
            int prediction = corrected;
            for (int j = i + 1; j < Math.Min(i + window, ticks); j++)
                prediction = Step(replay, j, prediction, blocks[i]);
            await replay.ConfirmThroughAsync(origin + i);
            if (i % 6 == 0) await replay.ConfirmThroughAsync(origin + i - 2);
            Assert.That(replay.Current?.Key, Is.EqualTo(reference.Current?.Key), "tick " + i);
        }
        Assert.That(discarded, Is.GreaterThan(800));
        TestContext.WriteLine($"USG-TEST Replay ticks={ticks} window={window} discarded={discarded} calls={actual.Calls.Count}");
        Assert.That(actual.Count("B"), Is.GreaterThan(0).And.LessThan(ticks / 32));
        Assert.That(actual.Calls.Select(c => (c.Id.Key, c.Phase)), Is.EqualTo(expected.Calls.Select(c => (c.Id.Key, c.Phase))));
        Assert.That(replay.PendingCount, Is.Zero);
    }

    [Test]
    public async Task ReassertingTheSameKeyAfterExternalUnloadAcquiresANewInstance()
    {
        var loader = new TestLoader();
        await using var runtime = loader.Create();
        await using var timeline = new SceneTimeline(runtime.Root);
        timeline.Set(0, "Audio");
        await timeline.ConfirmThroughAsync(0);
        var old = timeline.Current!.Value;
        Assert.That(await runtime.ReportUnloadedAsync(old));
        Assert.That(timeline.Current, Is.Null);
        Assert.That(timeline.Mode, Is.EqualTo(SceneMode.None));
        timeline.Set(1, "Audio");
        await timeline.ConfirmThroughAsync(1);
        Assert.That(timeline.Current, Is.Not.Null.And.Not.EqualTo(old));
        Assert.That(loader.Count("Audio"), Is.EqualTo(2));
    }

    [Test]
    public async Task PredictionAndEmptyConfirmationsAllocateNothingAfterWarmup()
    {
        var loader = new TestLoader();
        await using var runtime = loader.Create();
        await using var timeline = new SceneTimeline(runtime.Root);
        static void Simulate(SceneTimeline timeline, int tick)
        {
            timeline.Set(tick, "A");
            timeline.RollbackFrom(tick);
            timeline.ConfirmThroughAsync(tick).GetAwaiter().GetResult();
        }
        for (int i = 0; i < 1000; i++) Simulate(timeline, i);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 1000; i < 11000; i++) Simulate(timeline, i);
        var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        TestContext.WriteLine($"USG-TEST Alloc Timeline predictions=10000 bytes={bytes}");
        Assert.That(bytes, Is.Zero);
        Assert.That(loader.Calls, Is.Empty);
    }
}
