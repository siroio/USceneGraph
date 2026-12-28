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
