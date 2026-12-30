using static USceneGraph.SceneMode;

namespace USceneGraph.Core.Tests;

public sealed class ExportTests
{
    private interface IDoor { }
    private sealed class Door : IDoor { public bool Alive = true; }
    private static readonly SceneRef<IDoor> North = new("A", "north");

    private static TestLoader WithDoor() => new()
    {
        Starting = (activation, _) =>
        {
            if (activation.InstanceId.Key == "A")
                activation.Publish<IDoor>("north", new Door(), isAlive: value => ((Door)value).Alive);
            return Task.CompletedTask;
        }
    };

    [Test]
    public async Task LivenessProbeFailureWithdrawsTheOptionalExport()
    {
        bool fail = false;
        var loader = new TestLoader
        {
            Starting = (activation, _) =>
            {
                activation.Publish("object", new object(), isAlive: value =>
                    fail ? throw new InvalidOperationException("faulty check") : true);
                return Task.CompletedTask;
            }
        };
        await using var runtime = loader.Create();
        var lease = await runtime.Root.AcquireAsync("Audio", Run, "active");
        var handle = lease.Require<object>("object");
        fail = true;
        Assert.False(handle.TryGet(out _));
        fail = false;
        Assert.False(handle.TryGet(out _), "A withdrawn export cannot become live again.");
        Assert.True(lease.IsValid);
        Assert.AreEqual(1, runtime.History().Count(e => e.Kind == SceneEventKind.CallbackFailed));
    }

    [Test]
    public async Task ClosingTheBorrowerInsideTheLivenessProbeInvalidatesTheRead()
    {
        Action? close = null;
        var loader = new TestLoader
        {
            Starting = (activation, _) =>
            {
                activation.Publish("bell", "live", isAlive: _ => { close?.Invoke(); return true; });
                return Task.CompletedTask;
            }
        };
        await using var runtime = loader.Create();
        await using var lease = await runtime.Root.AcquireAsync("Audio", Run, "music");
        var scope = runtime.Root.CreateChild("Map");
        var bell = new SceneRef<string>("Audio", "bell");
        Assert.That(scope.TryResolve(bell, out var borrowed), Is.True);
        close = () => _ = scope.DisposeAsync();
        Assert.That(borrowed.TryGet(out var value), Is.False);
        Assert.That(value, Is.Null);
        close = null;
        await scope.DisposeAsync();
        Assert.That(lease.Require(bell).TryGet(out _), Is.True);
    }

    [Test]
    public async Task OldHandleDoesNotRevive()
    {
        var loader = WithDoor();
        await using var runtime = loader.Create();
        var hold = await runtime.Root.AcquireAsync("A", Hold, "quest");
        Assert.False(runtime.Root.TryResolve(North, out _));
        var run = await runtime.Root.AcquireAsync("A", Run, "play");
        var old = run.Require<IDoor>("north");
        Assert.True(old.TryGet(out var before));
        Assert.Throws<InvalidOperationException>(() => hold.Require<IDoor>("north"));
        Assert.Throws<KeyNotFoundException>(() => run.Require<Door>("north"));
        Assert.False(runtime.Root.TryResolve(new SceneRef<string>("A", "north"), out _));
        await run.DisposeAsync();
        Assert.False(old.TryGet(out _));
        Assert.False(runtime.Root.TryResolve(North, out _));
        var next = await runtime.Root.AcquireAsync("A", Run, "again");
        Assert.True(next.Require<IDoor>("north").TryGet(out var current));
        Assert.AreNotSame(before, current);
        Assert.False(old.TryGet(out _));
        Assert.AreEqual(1, loader.Count("A"));
    }

    [Test]
    public async Task ObservingDoesNotAcquireAndGetsExactlyOneLossPerPublication()
    {
        var loader = WithDoor();
        await using var runtime = loader.Create();
        int available = 0, lost = 0;
        var map = runtime.Root.CreateChild("Map");
        SceneHandle<IDoor> handle = default;
        using var subscription = map.Observe(North, door =>
        {
            handle = door;
            ++available;
        }, () => ++lost);
        Assert.IsEmpty(loader.Calls);
        var lease = await runtime.Root.AcquireAsync("A", Run, "area");
        Assert.AreEqual(1, available);
        Assert.True(handle.TryGet(out var target));
        Assert.AreEqual(1, runtime.Explain("A").Owners.Count);
        ((Door)target!).Alive = false;
        Assert.False(handle.TryGet(out _));
        Assert.False(handle.TryGet(out _));
        Assert.AreEqual(1, lost);
        Assert.True(lease.IsValid);
        await lease.DisposeAsync();
        Assert.AreEqual(1, lost);
        await runtime.Root.AcquireAsync("A", Run, "area");
        Assert.AreEqual(2, available);
        Assert.True(map.TryResolve(North, out var borrowed));
        await map.DisposeAsync();
        Assert.False(borrowed.TryGet(out _));
        Assert.False(handle.TryGet(out _));
        Assert.True(runtime.Root.TryResolve(North, out _));
        Assert.AreEqual(0, runtime.Explain("A").ObserverCount);
    }

    [Test]
    public async Task ReturningOneLeaseInvalidatesJustItsOwnReference()
    {
        await using var runtime = WithDoor().Create();
        var first = await runtime.Root.AcquireAsync("A", Run, "first");
        var second = await runtime.Root.AcquireAsync("A", Run, "second");
        var handle = first.Require<IDoor>("north");
        var other = second.Require<IDoor>("north");
        Assert.True(runtime.Root.TryResolve(North, out var borrowed));
        await first.DisposeAsync();
        Assert.False(handle.TryGet(out _));
        Assert.True(other.TryGet(out _));
        Assert.True(borrowed.TryGet(out _));
        Assert.Throws<InvalidOperationException>(() => first.Require<IDoor>("north"));
    }

    [Test]
    public async Task ObserversCanReenterAndExceptionsAreIsolated()
    {
        await using var runtime = WithDoor().Create();
        var outer = await runtime.Root.AcquireAsync("A", Run, "outer");
        int observed = 0, lost = 0;
        using var broken = runtime.Root.Observe(North,
            _ => throw new ArgumentException(), () => throw new InvalidOperationException());
        Task<SceneLease>? requested = null;
        using var subscription = runtime.Root.Observe(North, _ =>
        {
            ++observed;
            requested = runtime.Root.AcquireAsync("Audio", Run, "play sound");
        }, () => ++lost);
        Assert.AreEqual(1, observed, "Publish immediately to a late subscriber");
        Assert.True((await requested!).IsValid);
        await outer.DisposeAsync();
        Assert.AreEqual(1, lost);
        Assert.AreEqual(2, runtime.History().Count(e => e.Kind == SceneEventKind.CallbackFailed));
        subscription.Dispose();
        await runtime.Root.AcquireAsync("A", Run, "again");
        Assert.AreEqual(1, observed);
    }

    [Test]
    public async Task CandidatesAreInvisibleUntilActivationFinishes()
    {
        using var gate = new Gate();
        var loader = new TestLoader
        {
            Starting = (activation, _) =>
            {
                if (activation.InstanceId.Key != "A") return Task.CompletedTask;
                activation.Publish<IDoor>("north", new Door());
                return gate.Wait();
            }
        };
        var runtime = loader.Create();
        int seen = 0;
        using var subscription = runtime.Root.Observe(North, _ => seen++, () => { });
        var pending = runtime.Root.AcquireAsync("A", Run, "open");
        await gate.Entered;
        Assert.False(runtime.Root.TryResolve(North, out _));
        Assert.Zero(seen);
        gate.Open();
        await pending;
        Assert.True(runtime.Root.TryResolve(North, out _));
        Assert.AreEqual(1, seen);
        await runtime.DisposeAsync();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task WithdrawingAStagedObjectCannotPublishItLater(bool required)
    {
        using var gate = new Gate();
        SceneActivation? staging = null;
        CancellationToken lifetime = default;
        var loader = new TestLoader
        {
            Starting = (activation, token) =>
            {
                if (activation.InstanceId.Key != "A") return Task.CompletedTask;
                staging = activation;
                lifetime = token;
                activation.Publish<IDoor>("north", new Door(), required);
                return gate.Wait();
            }
        };

        await using var runtime = loader.Create();
        var retained = await runtime.Root.AcquireAsync("A", Hold, "keep");
        int notices = 0;
        using var subscription = runtime.Root.Observe(North, _ => notices++, () => notices++);
        var pending = runtime.Root.AcquireAsync("A", Run, "open");
        await gate.Entered;
        bool accepted = await staging!.WithdrawAsync("north");
        bool cancelled = lifetime.IsCancellationRequested;
        gate.Open();
        await runtime.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(accepted);
        Assert.False(await staging.WithdrawAsync("north"));
        Assert.AreEqual(required, cancelled);
        Assert.Zero(notices);
        Assert.False(runtime.Root.TryResolve(North, out _));
        Assert.True(retained.IsValid);
        if (required)
        {
            var error = Assert.ThrowsAsync<SceneOperationException>(async () => await pending);
            StringAssert.Contains("north", error!.InnerException!.Message);
            Assert.AreEqual(ScenePhase.Held, runtime.Explain("A").Phase);
            Assert.AreEqual(1, loader.Count("A", ScenePhase.Stopping));
        }
        else Assert.True((await pending).IsValid);
    }

    [Test]
    public async Task RequiredWithdrawalQueuedDuringFinalValidationPreventsCommit()
    {
        Task<bool>? withdrawal = null;
        var loader = new TestLoader
        {
            Starting = (activation, _) =>
            {
                activation.Publish("service", new object(), required: true, isAlive: service =>
                {
                    withdrawal ??= activation.WithdrawAsync("service");
                    return true;
                });
                return Task.CompletedTask;
            }
        };
        await using var runtime = loader.Create();
        var acquire = runtime.Root.AcquireAsync("Audio", Run, "test");
        Assert.True(await withdrawal!);
        Assert.ThrowsAsync<SceneOperationException>(async () => await acquire);
        await runtime.WhenIdleAsync();
        Assert.AreEqual(ScenePhase.Absent, runtime.Explain("Audio").Phase);
    }

    [Test]
    public async Task DuplicateExportsRollBackWithoutPublishing()
    {
        var loader = new TestLoader
        {
            Starting = (activation, _) =>
            {
                if (activation.InstanceId.Key == "A")
                {
                    activation.Publish<IDoor>("north", new Door());
                    activation.Publish("north", "bad");
                }
                return Task.CompletedTask;
            }
        };
        await using var runtime = loader.Create();
        int seen = 0;
        using var sub = runtime.Root.Observe(North, _ => seen++, () => { });
        Assert.ThrowsAsync<SceneOperationException>(async () => await runtime.Root.AcquireAsync("A", Run, "try"));
        await runtime.WhenIdleAsync();
        Assert.Zero(seen);
        Assert.AreEqual(1, loader.Count("A", ScenePhase.Stopping));
        Assert.AreEqual(ScenePhase.Absent, runtime.Explain("A").Phase);
    }

    [Test]
    public async Task RequiredServiceLossPropagatesAndStaleWithdrawalCannotAffectItsReplacement()
    {
        SceneActivation? terrain = null;
        var loader = new TestLoader
        {
            Starting = (activation, _) =>
            {
                if (activation.InstanceId.Key == "Terrain")
                {
                    terrain = activation;
                    activation.Publish("service", new object(), required: true);
                }
                return Task.CompletedTask;
            }
        };
        await using var runtime = loader.Create();
        var a = await runtime.Root.AcquireAsync("A", Run, "first");
        var previous = terrain!;
        Assert.Throws<InvalidOperationException>(() => previous.Publish("late", new object()));
        Assert.True(await previous.WithdrawAsync("service"));
        await runtime.WhenIdleAsync();
        Assert.False(a.IsValid);
        Assert.NotNull(a.Loss);
        Assert.AreEqual(1, loader.Count("Terrain", ScenePhase.Unloading));
        var next = await runtime.Root.AcquireAsync("A", Run, "new");
        Assert.False(await previous.WithdrawAsync("service"));
        Assert.True(next.IsValid);
    }

    [Test]
    public async Task DirectDependenciesRemainUsableThroughStopOnly()
    {
        SceneActivation? child = null;
        SceneHandle<object> service = default;
        bool usableDuringStop = false;
        var loader = new TestLoader
        {
            Starting = (ctx, _) =>
            {
                if (ctx.InstanceId.Key == "A")
                {
                    child = ctx;
                    service = ctx.Require<object>("Terrain", "service");
                }
                else ctx.Publish("service", new object(), required: true);
                return Task.CompletedTask;
            },
            Stopping = (id, token) =>
            {
                if (id.Key == "A") usableDuringStop = service.TryGet(out _);
                return Task.CompletedTask;
            }
        };
        await using var runtime = loader.Create();
        await runtime.Root.AcquireAsync("Audio", Run, "music");
        await runtime.Root.AcquireAsync("Terrain", Run, "peer");
        var a = await runtime.Root.AcquireAsync("A", Run, "play");
        Assert.True(service.TryGet(out _));
        Assert.Throws<InvalidOperationException>(() => child!.Require<object>("Audio", "service"));
        await a.DisposeAsync();
        Assert.True(usableDuringStop);
        Assert.False(service.TryGet(out _));
        Assert.Throws<InvalidOperationException>(() => child!.Require<object>("Terrain", "service"));
    }
}
