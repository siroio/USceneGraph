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

    [TestCase(Hold, false)]
    [TestCase(Hold, true)]
    [TestCase(Run, false)]
    [TestCase(Run, true)]
    public async Task RollbackReversesDependencyReadinessOrder(SceneMode mode, bool delayB)
    {
        using var gate = new Gate();
        var catalog = new SceneCatalog([new("Parent", "B", "C"), new("B"), new("C")]);
        var acquired = new List<SceneKey>();
        var released = new List<SceneKey>();
        var saved = new Dictionary<SceneKey, string>();
        string environment = "default";
        async Task Prepare(SceneInstanceId id)
        {
            if (delayB && id.Key == "B") await gate.Wait();
            acquired.Add(id.Key);
            saved[id.Key] = environment;
            environment = id.Key.Value;
        }
        Task Retire(SceneInstanceId id)
        {
            released.Add(id.Key);
            environment = saved[id.Key];
            return Task.CompletedTask;
        }

        var loader = new TestLoader
        {
            Loading = (request, _) => request.InstanceId.Key == "Parent" ? throw new IOException("parent")
                : mode == Hold ? Prepare(request.InstanceId) : Task.CompletedTask,
            Starting = (activation, _) => Prepare(activation.InstanceId),
            Stopping = (id, _) => Retire(id),
            Unloading = (id, _) => mode == Hold ? Retire(id) : Task.CompletedTask
        };
        await using var runtime = new SceneRuntime(catalog, loader, new SceneRuntimeOptions { MaxConcurrentLoads = 2 });
        var pending = runtime.Root.AcquireAsync("Parent", mode, "failed load");
        if (delayB) await gate.Entered;
        gate.Open();
        Fault<SceneOperationException>(pending);
        await runtime.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(acquired, Is.EqualTo(delayB ? new SceneKey[] { "C", "B" } : new SceneKey[] { "B", "C" }));
        Assert.That(released, Is.EqualTo(acquired.AsEnumerable().Reverse()));
        Assert.AreEqual("default", environment);

        acquired.Clear();
        released.Clear();
        Fault<SceneOperationException>(runtime.Root.AcquireAsync("Parent", mode, "retry"));
        await runtime.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(acquired, Is.EqualTo(new SceneKey[] { "B", "C" }));
        Assert.That(released, Is.EqualTo(new SceneKey[] { "C", "B" }));
        Assert.AreEqual("default", environment);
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

    [TestCase(Hold)]
    [TestCase(Run)]
    public async Task FaultInStillLoadedInstanceRetiresItAfterItsConsumers(SceneMode mode)
    {
        var loader = new TestLoader();
        await using var runtime = loader.Create();
        var a = await runtime.Root.AcquireAsync("A", mode, "area");
        var id = runtime.Explain("Terrain").InstanceId;
        var cause = new InvalidOperationException("Lost entry");
        Assert.IsTrue(await runtime.ReportFaultAsync(id, cause));
        await runtime.WhenIdleAsync();
        Assert.IsFalse(a.IsValid);
        Assert.That(a.Loss!.Path, Is.EqualTo(new SceneKey[] { "A", "Terrain" }));
        Assert.That(a.Loss.InnerException, Is.SameAs(cause));
        Assert.That(loader.Calls.Where(c => c.Phase == Unloading).Select(c => c.Id.Key),
            Is.EqualTo(new SceneKey[] { "A", "Terrain" }));
        Assert.AreEqual(mode == Run ? 1 : 0, loader.Count("Terrain", Stopping));

        var replacement = await runtime.Root.AcquireAsync("Terrain", mode, "replacement");
        Assert.IsFalse(await runtime.ReportFaultAsync(id, cause));
        Assert.IsTrue(replacement.IsValid);
    }

    [Test]
    public async Task FaultDuringStartupRejectsWaitersAndUnloadsExactlyOnce()
    {
        using var gate = new Gate();
        var loader = new TestLoader { Starting = (_, _) => gate.Wait() };
        await using var runtime = loader.Create();
        var starting = runtime.Root.AcquireAsync("Audio", Run, "start");
        await gate.Entered;
        var id = runtime.Explain("Audio").InstanceId;
        var fault = new InvalidOperationException("Lost controller");
        Assert.IsTrue(await runtime.ReportFaultAsync(id, fault));
        Assert.IsFalse(await runtime.ReportFaultAsync(id, fault));
        Assert.That(Fault<SceneOperationException>(starting).InnerException, Is.SameAs(fault));
        gate.Open();
        await runtime.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(1, loader.Count("Audio", Stopping));
        Assert.AreEqual(1, loader.Count("Audio", Unloading));
        Assert.AreEqual(Absent, runtime.Explain("Audio").Phase);
    }

    [Test]
    public async Task FailedPromotionNamesOnlyTheBranchThatRequestedRun()
    {
        using var gate = new Gate();
        var loader = new TestLoader
        {
            Starting = (_, _) => throw new IOException("failed promotion"),
            Unloading = (id, _) => id.Key == "A" ? gate.Wait() : Task.CompletedTask
        };
        await using var runtime = loader.Create();
        var old = await runtime.Root.AcquireAsync("A", Hold, "first");
        var release = old.DisposeAsync().AsTask();
        await gate.Entered;
        var error = Fault<SceneOperationException>(runtime.Root.AcquireAsync("Game", Run, "diamond"));
        gate.Open();
        await release;
        Assert.That(error.Path, Is.EqualTo(new SceneKey[] { "Game", "B", "Terrain" }));
    }

    [Test]
    public async Task FailedPromotionSkipsNextGenerationBehindAHoldOnlyEdge()
    {
        using var gate = new Gate();
        var attempts = 0;
        var loader = new TestLoader
        {
            Starting = (activation, _) =>
            {
                if (activation.InstanceId.Key == "Terrain" && ++attempts == 1)
                    throw new IOException("One failed promotion");
                return Task.CompletedTask;
            },
            Unloading = (id, _) => id.Key == "A" ? gate.Wait() : Task.CompletedTask
        };
        await using var runtime = loader.Create();
        var old = await runtime.Root.AcquireAsync("A", Hold, "first");
        var release = old.DisposeAsync().AsTask();
        await gate.Entered;
        var fresh = runtime.Root.AcquireAsync("A", Run, "next");
        Assert.AreEqual(Hold, runtime.Explain("Terrain").Owners.Single().Mode);

        var failed = Fault<SceneOperationException>(runtime.Root.AcquireAsync("B", Run, "other"));
        bool stillPending = !fresh.IsCompleted;
        gate.Open();
        await release;
        Assert.That(failed.Path, Is.EqualTo(new SceneKey[] { "B", "Terrain" }));
        Assert.True(stillPending, "A never joined the failed Terrain activation");
        var lease = await fresh.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(lease.IsValid);
        Assert.AreNotEqual(old.InstanceId, lease.InstanceId);
        Assert.AreEqual(2, attempts);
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
    public async Task LaterLossCannotHideTheInstanceStillNeedingCleanup()
    {
        var loader = new TestLoader
        {
            Stopping = (id, _) => id.Key == "A" ? throw new IOException("A stop") : Task.CompletedTask
        };
        var runtime = loader.Create();
        var a = await runtime.Root.AcquireAsync("A", Run, "play");
        Fault<SceneCleanupException>(a.DisposeAsync().AsTask());
        var terrain = runtime.Explain("Terrain").InstanceId;
        Assert.True(await runtime.ReportUnloadedAsync(terrain));
        var shutdown = Fault<SceneCleanupException>(runtime.DisposeAsync().AsTask());
        var failure = shutdown.Failures.Single();
        Assert.AreEqual(a.InstanceId, failure.InstanceId);
        Assert.AreEqual(Stopping, failure.Phase);
        Assert.AreEqual(a.InstanceId, runtime.Explain("A").LastFailure!.InstanceId);
        loader.Stopping = null;
        await runtime.RetryCleanupAsync(failure.InstanceId);
        Assert.AreEqual(Absent, runtime.Explain("A").Phase);
        Assert.False(runtime.Explain("Terrain").IsRecovering);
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

    [TestCase(Stopping, false)]
    [TestCase(Unloading, true)]
    public async Task ShutdownTracksOrphanCleanupAfterIntermediateLoss(ScenePhase delayed, bool fail)
    {
        using var gate = new Gate();
        var catalog = new SceneCatalog([new("A", "B"), new("B", "C"), new("C")]);
        async Task Finish(SceneInstanceId id, CancellationToken token)
        {
            if (id.Key != "C") return;
            await gate.Wait();
            if (fail) throw new IOException("C cleanup failed");
        }

        var loader = new TestLoader();
        if (delayed == Stopping) loader.Stopping = Finish;
        else loader.Unloading = Finish;
        var runtime = new SceneRuntime(catalog, loader);
        var lease = await runtime.Root.CreateChild("World").AcquireAsync("A", Run, "enter");
        Assert.True(await runtime.ReportUnloadedAsync(runtime.Explain("B").InstanceId));
        await gate.Entered;
        Assert.False(lease.IsValid);
        Assert.AreEqual(Absent, runtime.Explain("A").Phase);
        Assert.AreEqual(Absent, runtime.Explain("B").Phase);
        Assert.AreEqual(delayed, runtime.Explain("C").Phase);
        var shutdown = runtime.DisposeAsync().AsTask();
        bool completedEarly = shutdown.IsCompleted;
        gate.Open();
        await runtime.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(completedEarly, $"Shutdown returned during C.{delayed}");
        if (fail)
        {
            var error = Fault<SceneCleanupException>(shutdown);
            Assert.That(error.Failures.Single().Path, Is.EqualTo(new SceneKey[] { "B", "C" }));
            loader.Unloading = null;
            await runtime.RetryCleanupAsync(error.Failures.Single().InstanceId);
        }
        else await shutdown;
        Assert.AreEqual(Absent, runtime.Explain("C").Phase);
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
    public async Task LossIsAvailableToUnownedIntermediateActivationsBeforeCancellationAndStop()
    {
        var live = new Dictionary<SceneKey, SceneActivation>();
        var cancelled = new Dictionary<SceneKey, SceneOperationException?>();
        var stopped = new Dictionary<SceneKey, SceneOperationException?>();
        var loader = new TestLoader
        {
            Starting = (activation, token) =>
            {
                var key = activation.InstanceId.Key;
                live[key] = activation;
                token.Register(() => cancelled[key] = activation.Loss);
                return Task.CompletedTask;
            },
            Stopping = (id, _) =>
            {
                stopped[id.Key] = live[id.Key].Loss;
                return Task.CompletedTask;
            }
        };

        await using var runtime = loader.Create();
        var game = await runtime.Root.AcquireAsync("Game", Run, "game");
        var terrain = runtime.Explain("Terrain").InstanceId;
        await runtime.ReportUnloadedAsync(terrain);
        await runtime.WhenIdleAsync();
        foreach (var key in new SceneKey[] { "A", "B", "Game" })
        {
            Assert.AreEqual(terrain, cancelled[key]!.InstanceId);
            Assert.AreSame(cancelled[key], stopped[key]);
            Assert.AreEqual(terrain, runtime.Explain(key).LastFailure!.InstanceId);
        }
        Assert.AreSame(game.Loss!.InnerException, live["A"].Loss!.InnerException);
        var restarted = await runtime.Root.AcquireAsync("Game", Run, "again");
        Assert.IsNull(live["A"].Loss);
        await restarted.DisposeAsync();
        Assert.IsNull(cancelled["A"]);
        Assert.IsNull(stopped["A"]);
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
