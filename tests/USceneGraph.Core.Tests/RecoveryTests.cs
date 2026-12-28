using static USceneGraph.SceneMode;
using static USceneGraph.ScenePhase;

namespace USceneGraph.Core.Tests;

public sealed class RecoveryTests
{
    private static T Fault<T>(Task task) where T : Exception =>
        Assert.ThrowsAsync<T>(async () => await task.WaitAsync(TimeSpan.FromSeconds(5)))!;

    [Test]
    public async Task DependencyLoadFailureReturnsThePathAndReleasesReservations()
    {
        var loader = new TestLoader
        {
            Loading = (request, _) => request.InstanceId.Key == "Terrain"
                ? throw new IOException("missing file") : Task.CompletedTask
        };
        await using var runtime = loader.Create();
        var failure = Fault<SceneOperationException>(runtime.Root.AcquireAsync("Game", Run, "start"));
        Assert.IsInstanceOf<IOException>(failure.InnerException);
        Assert.That(failure.Path, Is.EqualTo(new SceneKey[] { "Game", "A", "Terrain" }));
        Assert.AreEqual(Loading, failure.Phase);
        await runtime.WhenIdleAsync();
        foreach (var key in TestLoader.Towns.LoadOrder)
        {
            Assert.IsEmpty(runtime.Explain(key).Pending);
            Assert.AreEqual(Absent, runtime.Explain(key).Phase);
        }
        loader.Loading = null;
        var retry = await runtime.Root.AcquireAsync("Game", Run, "retry");
        Assert.True(retry.IsValid);
        Assert.AreEqual(2, loader.Count("Terrain"));
    }

    [Test]
    public async Task ValidationFailureReleasesTheAcquiredInstanceEvenForHold()
    {
        var loader = new TestLoader { Validate = _ => throw new FormatException("missing entry") };
        await using var runtime = loader.Create();
        var exception = Fault<SceneOperationException>(runtime.Root.AcquireAsync("Audio", Hold, "preload"));
        Assert.IsInstanceOf<FormatException>(exception.InnerException);
        await runtime.WhenIdleAsync();
        Assert.AreEqual(1, loader.Count("Audio", Unloading));
        Assert.AreEqual(0, loader.Count("Audio", Starting));
    }

    [Test]
    public async Task FailedStartRollsBackToAnExistingHoldAndCancelsTheActivation()
    {
        CancellationToken started = default;
        var loader = new TestLoader
        {
            Starting = (ctx, token) =>
            {
                started = token;
                throw new InvalidOperationException("partial init");
            }
        };
        await using var runtime = loader.Create();
        var hold = await runtime.Root.AcquireAsync("A", Hold, "preload");
        var error = Fault<SceneOperationException>(runtime.Root.AcquireAsync("A", Run, "play"));
        Assert.That(error.Path, Is.EqualTo(new SceneKey[] { "A", "Terrain" }));
        await runtime.WhenIdleAsync();
        Assert.True(started.IsCancellationRequested);
        Assert.True(hold.IsValid);
        Assert.AreEqual(1, loader.Count("Terrain", Stopping));
        Assert.AreEqual(Held, runtime.Explain("Terrain").Phase);
        Assert.AreEqual(Held, runtime.Explain("A").Phase);
        loader.Starting = null;
        Assert.True((await runtime.Root.AcquireAsync("A", Run, "retry")).IsValid);
        Assert.AreEqual(1, loader.Count("Terrain"));
    }

    [TestCase(Stopping, Active)]
    [TestCase(Unloading, Held)]
    public async Task QuarantineHoldsDependenciesAndPreventsReentryDuringRetry(ScenePhase failure, ScenePhase floor)
    {
        using var gate = new Gate();
        var loader = new TestLoader();
        var runtime = loader.Create();
        var lease = await runtime.Root.AcquireAsync("A", Run, "nearby");
        static Task Fail(SceneInstanceId id, CancellationToken _) =>
            id.Key == "A" ? throw new IOException("cleanup") : Task.CompletedTask;
        if (failure == Stopping) loader.Stopping = Fail;
        else loader.Unloading = Fail;
        var release = lease.DisposeAsync().AsTask();
        var error = Fault<SceneCleanupException>(release);
        Assert.AreEqual(failure, error.Failures.Single().Phase);
        Assert.AreSame(release, lease.DisposeAsync().AsTask());
        Assert.False(lease.IsValid);
        Assert.AreEqual(Quarantined, runtime.Explain("A").Phase);
        Assert.AreEqual(floor, runtime.Explain("Terrain").Phase);
        Assert.AreEqual(1, runtime.Explain("Terrain").Owners.Count);
        Fault<SceneUnavailableException>(runtime.Root.AcquireAsync("Game", Run, "blocked"));
        loader.Stopping = null;
        loader.Unloading = (id, _) => id.Key == "A" ? gate.Wait() : Task.CompletedTask;
        var retry = runtime.RetryCleanupAsync(lease.InstanceId);
        await gate.Entered;
        Assert.True(runtime.Explain("A").IsIsolated);
        Fault<SceneUnavailableException>(runtime.Root.AcquireAsync("A", Run, "still blocked"));
        Fault<InvalidOperationException>(runtime.RetryCleanupAsync(lease.InstanceId));
        gate.Open();
        await retry;
        Assert.AreEqual(Absent, runtime.Explain("A").Phase);
        Assert.AreEqual(Absent, runtime.Explain("Terrain").Phase);
        Assert.False(runtime.Explain("A").IsIsolated);
        var next = await runtime.Root.AcquireAsync("A", Run, "fresh");
        Assert.AreNotEqual(lease.InstanceId, next.InstanceId);
        await runtime.DisposeAsync();
    }

    [Test]
    public async Task NestedCleanupFailure()
    {
        var loader = new TestLoader
        {
            Unloading = (id, _) => id.Key == "Terrain" ? throw new IOException() : Task.CompletedTask
        };
        await using var runtime = loader.Create();
        var a = await runtime.Root.AcquireAsync("A", Run, "area");
        var failure = Fault<SceneCleanupException>(a.DisposeAsync().AsTask()).Failures.Single();
        Assert.AreEqual(Absent, runtime.Explain("A").Phase);
        Assert.AreEqual(Quarantined, runtime.Explain("Terrain").Phase);
        Assert.That(failure.Path, Is.EqualTo(new SceneKey[] { "A", "Terrain" }));
        Assert.AreEqual(runtime.Explain("Terrain").InstanceId, failure.InstanceId);
        Fault<SceneUnavailableException>(runtime.Root.AcquireAsync("B", Run, "blocked"));
        loader.Unloading = null;
        await runtime.RetryCleanupAsync(failure.InstanceId);
    }

    [Test]
    public async Task OwnerClosureCollectsAllFailuresAndStillClosesOtherChildren()
    {
        var loader = new TestLoader
        {
            Unloading = (id, _) => id.Key == "Terrain" ? Task.CompletedTask : throw new IOException()
        };
        var runtime = loader.Create();
        await runtime.Root.CreateChild("World").AcquireAsync("A", Run, "play");
        await runtime.Root.CreateChild("Music").AcquireAsync("Audio", Run, "music");
        var error = Fault<SceneCleanupException>(runtime.DisposeAsync().AsTask());
        Assert.That(error.Failures.Select(f => f.InstanceId.Key),
            Is.EquivalentTo(new SceneKey[] { "A", "Audio" }));
        Assert.AreEqual(1, loader.Count("Audio", Unloading));
        Assert.AreEqual(1, loader.Count("A", Unloading));
        Assert.False(runtime.Root.IsOpen);
        loader.Unloading = null;
        foreach (var failed in error.Failures) await runtime.RetryCleanupAsync(failed.InstanceId);
        Assert.AreEqual(Absent, runtime.Explain("Terrain").Phase);
    }

    [Test]
    public async Task LostDependencyInvalidatesParentsBeforeNotificationAndCannotRevive()
    {
        var loader = new TestLoader();
        await using var runtime = loader.Create();
        var game = await runtime.Root.AcquireAsync("Game", Run, "play");
        var b = await runtime.Root.AcquireAsync("B", Hold, "debug");
        var audio = await runtime.Root.AcquireAsync("Audio", Run, "keep");
        var previous = runtime.Explain("Terrain").InstanceId;
        bool? invalidated = null;
        using var callback = game.Lifetime.Register(() => invalidated = !b.IsValid);
        Assert.True(await runtime.ReportUnloadedAsync(previous));
        await runtime.WhenIdleAsync();
        Assert.AreEqual(true, invalidated);
        Assert.False(game.IsValid);
        Assert.That(game.Loss!.Path, Is.EqualTo(new SceneKey[] { "Game", "A", "Terrain" }));
        Assert.False(b.IsValid);
        Assert.True(audio.IsValid);
        Assert.AreEqual(0, loader.Count("Terrain", Unloading));
        Assert.AreEqual(Absent, runtime.Explain("Game").Phase);
        var replacement = await runtime.Root.AcquireAsync("Game", Run, "new");
        Assert.False(await runtime.ReportUnloadedAsync(previous));
        Assert.True(replacement.IsValid);
        Assert.False(game.IsValid);
        Assert.AreEqual(2, loader.Count("Terrain"));
    }

    [Test]
    public async Task LossDuringLoadBlocksNewAttemptsAndRetiresTheLateInstance()
    {
        using var gate = new Gate();
        var loader = new TestLoader
        {
            Loading = (request, _) => request.InstanceId.Key == "A" ? gate.Wait() : Task.CompletedTask
        };
        var runtime = loader.Create();
        var pending = runtime.Root.AcquireAsync("A", Run, "enter");
        await gate.Entered;
        Assert.True(await runtime.ReportUnloadedAsync(runtime.Explain("Terrain").InstanceId));
        Fault<SceneOperationException>(pending);
        Fault<SceneUnavailableException>(runtime.Root.AcquireAsync("A", Run, "blocked"));
        gate.Open();
        await runtime.WhenIdleAsync();
        Assert.AreEqual(0, loader.Count("A", Starting));
        Assert.AreEqual(1, loader.Count("A", Unloading));
        Assert.AreEqual(0, loader.Count("Terrain", Unloading));
        Assert.True((await runtime.Root.AcquireAsync("A", Run, "fresh")).IsValid);
        await runtime.DisposeAsync();
    }

    [Test]
    public async Task DependencyLossCancelsEveryAffectedActivationBeforeSlowParentCleanup()
    {
        using var gate = new Gate();
        var lifetimes = new Dictionary<SceneKey, CancellationToken>();
        var loader = new TestLoader
        {
            Starting = (ctx, token) =>
            {
                lifetimes.Add(ctx.InstanceId.Key, token);
                return Task.CompletedTask;
            },
            Stopping = (id, _) => id.Key == "Game" ? gate.Wait() : Task.CompletedTask
        };
        var runtime = loader.Create();
        await runtime.Root.AcquireAsync("Game", Run, "play");
        await runtime.Root.AcquireAsync("Audio", Run, "unrelated");
        await runtime.ReportUnloadedAsync(runtime.Explain("Terrain").InstanceId);
        await gate.Entered;
        try
        {
            foreach (var key in new[] { "A", "B", "Terrain", "Game" })
                Assert.True(lifetimes[key].IsCancellationRequested, key);
            Assert.False(lifetimes["Audio"].IsCancellationRequested);
            Assert.AreEqual(0, loader.Count("A", Stopping));
            Assert.AreEqual(0, loader.Count("B", Stopping));
        }
        finally
        {
            gate.Open();
            await runtime.DisposeAsync();
        }
    }

    [Test]
    public async Task AnActivationLosingItsDependencyReceivesImmediateCancellation()
    {
        using var gate = new Gate();
        CancellationToken received = default;
        var loader = new TestLoader
        {
            Starting = (ctx, token) =>
            {
                if (ctx.InstanceId.Key != "A") return Task.CompletedTask;
                received = token;
                return gate.Wait();
            }
        };
        var runtime = loader.Create();
        var request = runtime.Root.AcquireAsync("A", Run, "start");
        await gate.Entered;
        await runtime.ReportUnloadedAsync(runtime.Explain("Terrain").InstanceId);
        Fault<SceneOperationException>(request);
        Assert.True(received.IsCancellationRequested);
        Assert.AreEqual(0, loader.Count("A", Stopping), "Wait for the activation hook to return");
        gate.Open();
        await runtime.WhenIdleAsync();
        Assert.AreEqual(1, loader.Count("A", Stopping));
        Assert.AreEqual(Absent, runtime.Explain("A").Phase);
        await runtime.DisposeAsync();
    }

    [Test]
    public async Task APhysicalObjectLostWhileLoadingIsNeverValidatedOrUnloadedAgain()
    {
        using var gate = new Gate();
        int validations = 0;
        var loader = new TestLoader { Loading = (_, _) => gate.Wait(), Validate = _ => ++validations };
        var runtime = loader.Create();
        var pending = runtime.Root.AcquireAsync("Audio", Run, "start");
        await gate.Entered;
        var id = runtime.Explain("Audio").InstanceId;
        Assert.True(await runtime.ReportUnloadedAsync(id));
        Fault<SceneOperationException>(pending);
        gate.Open();
        await runtime.WhenIdleAsync();
        Assert.AreEqual(0, validations);
        Assert.AreEqual(0, loader.Count("Audio", Unloading));
        Assert.AreEqual(Absent, runtime.Explain("Audio").Phase);
        Assert.False(runtime.Explain("Audio").IsRecovering);
        await runtime.DisposeAsync();
    }

    [Test]
    public async Task ForeignRuntimeAndDuplicateNativeNotificationsAreIgnored()
    {
        var loader = new TestLoader();
        await using var a = loader.Create();
        await using var b = loader.Create();
        var first = await a.Root.AcquireAsync("Audio", Run, "a");
        var second = await b.Root.AcquireAsync("Audio", Run, "b");
        Assert.False(await a.ReportUnloadedAsync(second.InstanceId));
        Assert.True(first.IsValid);
        Assert.True(await a.ReportUnloadedAsync(first.InstanceId));
        Assert.False(await a.ReportUnloadedAsync(first.InstanceId));
        Assert.True(second.IsValid);
    }
}
