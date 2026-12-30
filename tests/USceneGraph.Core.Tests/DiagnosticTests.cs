using static USceneGraph.SceneMode;

namespace USceneGraph.Core.Tests;

public sealed class DiagnosticTests
{
    [Test]
    public async Task RecordOnlyOneBeginAndEndPerOperationAndTraceSharedClaims()
    {
        var loader = new TestLoader();
        await using var runtime = loader.Create();
        var request = await runtime.Root.CreateChild("Town").AcquireAsync("A", Run, "arrival");
        await request.DisposeAsync();
        var history = runtime.History();
        var operations = history.Where(e => e.Kind == SceneEventKind.Begin).ToList();
        Assert.AreEqual(loader.Calls.Count, operations.Count);
        Assert.AreEqual(loader.Calls.Count, history.Count(e => e.Kind == SceneEventKind.End));
        foreach (var begin in operations)
        {
            var end = history.Single(e => e.Kind == SceneEventKind.End && e.OperationId == begin.OperationId);
            Assert.Greater(end.Sequence, begin.Sequence);
            Assert.AreEqual(begin.Phase, end.Phase);
            Assert.AreEqual(begin.InstanceId, end.InstanceId);
        }
        var issued = history.Single(e => e.Kind == SceneEventKind.Granted);
        Assert.AreEqual(request.RequestId, issued.RequestId);
        Assert.AreEqual(request.LeaseId, issued.LeaseId);
        Assert.AreEqual(request.InstanceId, issued.InstanceId);
        Assert.AreEqual("App/Town", issued.OwnerPath);
        Assert.AreEqual("arrival", issued.Reason);
        Assert.AreEqual(request.LeaseId, history.Single(e => e.Kind == SceneEventKind.Released).LeaseId);
    }

    [Test]
    public async Task TraceDistinguishesRestartFromReloadAndRecordsOperationDurations()
    {
        await using var runtime = new TestLoader().Create();
        var retained = await runtime.Root.AcquireAsync("Audio", Hold, "retained");
        var first = await runtime.Root.AcquireAsync("Audio", Run, "first");
        await first.DisposeAsync();
        var second = await runtime.Root.AcquireAsync("Audio", Run, "second");
        await second.DisposeAsync();
        await retained.DisposeAsync();

        var events = runtime.History();
        foreach (var lease in new[] { retained, first, second })
        {
            var requested = events.Single(e => e.Kind == SceneEventKind.Requested && e.RequestId == lease.RequestId);
            Assert.AreEqual(lease.Mode, requested.Mode);
            foreach (var entry in events.Where(e => e.LeaseId == lease.LeaseId))
            {
                Assert.AreEqual(lease.InstanceId, entry.InstanceId);
                Assert.AreEqual(lease.Mode, entry.Mode);
                Assert.AreEqual(lease.Mode == Run ? lease.ActivationId : (long?)null, entry.ActivationId);
            }
        }
        var ends = events.Where(e => e.Kind == SceneEventKind.End).ToArray();
        Assert.True(ends.All(e => e.Elapsed >= TimeSpan.Zero));
        Assert.That(ends.Select(e => e.ActivationId), Is.EqualTo(new long?[]
            { null, first.ActivationId, first.ActivationId, second.ActivationId, second.ActivationId, null }));
    }

    [Test]
    public async Task HistoryIsBoundedAndDoesNotChangeAfterCapture()
    {
        var loader = new TestLoader();
        await using var runtime = loader.Create(new SceneRuntimeOptions { HistoryCapacity = 3 });
        var lease = await runtime.Root.AcquireAsync("Audio", Run, "start");
        var before = runtime.History();
        var first = before[0].Sequence;
        await lease.DisposeAsync();
        var after = runtime.History();
        Assert.AreEqual(3, after.Count);
        Assert.Greater(after[0].Sequence, first);
        Assert.AreEqual(first, before[0].Sequence);
        Assert.That(after.Select(e => e.Sequence), Is.Ordered);
        Assert.Throws<ArgumentOutOfRangeException>(() => loader.Create(new SceneRuntimeOptions { HistoryCapacity = -1 }));
    }

    [Test]
    public async Task HistoryEvictsMaterializedAndUnreadEventsInSequenceWithoutMutatingSnapshots()
    {
        await using var runtime = new TestLoader().Create(new SceneRuntimeOptions { HistoryCapacity = 4 });
        await using var anchor = await runtime.Root.AcquireAsync("Audio", Run, "anchor");
        var first = runtime.History();
        var last = first[^1];
        var shared = await runtime.Root.AcquireAsync("Audio", Run, "map");
        var second = runtime.History();
        Assert.That(second[1], Is.SameAs(last));
        Assert.That(second[2].Kind, Is.EqualTo(SceneEventKind.Requested));
        Assert.That(second[2].RequestId, Is.EqualTo(shared.RequestId));
        Assert.That(second[2].LeaseId, Is.Null);
        Assert.That(second[3].LeaseId, Is.EqualTo(shared.LeaseId));

        await shared.DisposeAsync();
        for (int i = 0; i < 3; i++)
            await (await runtime.Root.AcquireAsync("Audio", Run, "extra")).DisposeAsync();
        var final = runtime.History();
        Assert.That(final.Select(item => item.Sequence),
            Is.EqualTo(Enumerable.Range(9, 4).Select(offset => last.Sequence + offset)));
        Assert.That(last.LeaseId, Is.EqualTo(anchor.LeaseId));
        Assert.That(first[^1].Reason, Is.EqualTo("anchor"));
    }

    [Test]
    public async Task UserCancellationExceptionsCannotBlockCleanup()
    {
        var loader = new TestLoader();
        await using var runtime = loader.Create();
        var lease = await runtime.Root.AcquireAsync("Audio", Run, "start");
        using var registration = lease.Lifetime.Register(() => throw new InvalidOperationException("private body"));
        await lease.DisposeAsync();
        Assert.AreEqual(ScenePhase.Absent, runtime.Explain("Audio").Phase);
        var logged = runtime.History().Single(e => e.Kind == SceneEventKind.CallbackFailed);
        Assert.AreEqual(lease.InstanceId, logged.InstanceId);
        Assert.AreEqual(nameof(AggregateException), logged.ErrorType);
    }
}
