using static USceneGraph.SceneMode;
using static USceneGraph.ScenePhase;

namespace USceneGraph.Core.Tests;

public sealed class TimeoutTests
{
    private static SceneRuntimeOptions Options => new()
    {
        OperationTimeout = TimeSpan.FromMilliseconds(120),
        CancellationGracePeriod = TimeSpan.FromMilliseconds(80)
    };

    private static T Fault<T>(Task action) where T : Exception =>
        Assert.ThrowsAsync<T>(async () => await action.WaitAsync(TimeSpan.FromSeconds(5)))!;

    [Test]
    public async Task CooperativeTimeoutRollsBackAnActivationWithoutQuarantine()
    {
        var options = Options;
        options.CancellationGracePeriod = TimeSpan.FromSeconds(2);
        var loader = new TestLoader { Starting = (_, token) => Task.Delay(Timeout.Infinite, token) };
        await using var runtime = loader.Create(options);
        var hold = await runtime.Root.AcquireAsync("Audio", Hold, "warm");
        var error = Fault<SceneOperationException>(runtime.Root.AcquireAsync("Audio", Run, "start"));
        Assert.IsInstanceOf<TimeoutException>(error.InnerException);
        await runtime.WhenIdleAsync();
        Assert.True(hold.IsValid);
        Assert.AreEqual(Held, runtime.Explain("Audio").Phase);
        Assert.AreEqual(1, loader.Count("Audio", Stopping));
    }

    [Test]
    public async Task AnUnresponsiveActivationMustSettleBeforeRetry()
    {
        using var gate = new Gate();
        CancellationToken received = default;
        var loader = new TestLoader
        {
            Starting = (activation, token) =>
            {
                if (activation.InstanceId.Key != "A") return Task.CompletedTask;
                received = token;
                return gate.Wait();
            }
        };
        var runtime = loader.Create(Options);
        var acquire = runtime.Root.AcquireAsync("A", Run, "enter");
        await gate.Entered;
        var id = runtime.Explain("A").InstanceId;
        var error = Fault<SceneOperationException>(acquire);
        Assert.IsInstanceOf<TimeoutException>(error.InnerException);
        Assert.True(received.IsCancellationRequested);
        Assert.AreEqual(Quarantined, runtime.Explain("A").Phase);
        Assert.AreEqual(Active, runtime.Explain("Terrain").Phase);
        Assert.False(runtime.Explain("A").CanRetryCleanup);
        Assert.AreEqual(Stopping, runtime.Explain("A").RetryPhase);
        Fault<InvalidOperationException>(runtime.RetryCleanupAsync(id));
        Assert.AreEqual(0, loader.Count("A", Unloading));
        gate.Open();
        await runtime.WhenIdleAsync();
        Assert.AreEqual(Quarantined, runtime.Explain("A").Phase);
        await runtime.RetryCleanupAsync(id);
        Assert.AreEqual(1, loader.Count("A", Stopping));
        Assert.AreEqual(Absent, runtime.Explain("Terrain").Phase);
        await runtime.DisposeAsync();
    }

    [Test]
    public async Task HungLoadDoesNotOversubscribeOrSilentlyBlockTheOnlySlot()
    {
        using var gate = new Gate();
        var loader = new TestLoader { Loading = (_, _) => gate.Wait() };
        var runtime = loader.Create(Options);
        var first = runtime.Root.AcquireAsync("Audio", Hold, "hang");
        await gate.Entered;
        var second = runtime.Root.AcquireAsync("A", Run, "behind stalled load");
        var id = runtime.Explain("Audio").InstanceId;
        Fault<SceneOperationException>(first);
        Fault<SceneOperationException>(second);
        Assert.AreEqual(0, loader.Count("Terrain"));
        Assert.AreEqual(Quarantined, runtime.Explain("Audio").Phase);
        Fault<SceneCleanupException>(runtime.DisposeAsync().AsTask());
        gate.Open();
        await runtime.WhenIdleAsync();
        await runtime.RetryCleanupAsync(id);
        Assert.AreEqual(1, loader.Count("Audio", Unloading));
    }

    [TestCase(Stopping)]
    [TestCase(Unloading)]
    public async Task LateSuccessDoesNotRepeatTheConfirmedStep(ScenePhase phase)
    {
        using var gate = new Gate();
        var loader = new TestLoader();
        if (phase == Stopping) loader.Stopping = (_, _) => gate.Wait();
        else loader.Unloading = (_, _) => gate.Wait();
        var runtime = loader.Create(Options);
        var lease = await runtime.Root.AcquireAsync("Audio", Run, "play");
        var release = lease.DisposeAsync().AsTask();
        await gate.Entered;
        var error = Fault<SceneCleanupException>(release);
        Assert.IsInstanceOf<TimeoutException>(error.Failures.Single().InnerException);
        Assert.AreEqual(Quarantined, runtime.Explain("Audio").Phase);
        gate.Open();
        await runtime.WhenIdleAsync();
        if (phase == Stopping)
        {
            var snapshot = runtime.Explain("Audio");
            Assert.AreEqual(Unloading, snapshot.RetryPhase);
            Assert.True(snapshot.CanRetryCleanup);
            await runtime.RetryCleanupAsync(lease.InstanceId);
        }
        Assert.IsNull(runtime.Explain("Audio").RetryPhase);
        Assert.False(runtime.Explain("Audio").CanRetryCleanup);
        var quarantine = runtime.History().Single(e => e.Kind == SceneEventKind.Quarantined);
        var deadline = runtime.History().Single(e => e.Kind == SceneEventKind.Deadline);
        Assert.AreEqual(deadline.OperationId, quarantine.OperationId);
        Assert.AreEqual(Absent, runtime.Explain("Audio").Phase);
        Assert.AreEqual(1, loader.Count("Audio", Stopping));
        Assert.AreEqual(1, loader.Count("Audio", Unloading));
        await runtime.DisposeAsync();
    }
}
