namespace USceneGraph.Core.Tests;

public sealed class LifecycleTests
{
    [Test]
    public async Task StoppingHookCanUseTheCancelledLifetimeUntilItReturns()
    {
        CancellationToken lifetime = default;
        bool sawCancellation = false;
        var loader = new TestLoader
        {
            Starting = (_, token) =>
            {
                lifetime = token;
                return Task.CompletedTask;
            },
            Stopping = (_, cleanup) =>
            {
                sawCancellation = lifetime.WaitHandle.WaitOne(0);
                Assert.False(cleanup.IsCancellationRequested);
                return Task.CompletedTask;
            }
        };
        await using var runtime = loader.Create();
        var lease = await runtime.Root.AcquireAsync("Audio", SceneMode.Run, "use");
        await lease.DisposeAsync();
        Assert.True(sawCancellation);
        Assert.Throws<ObjectDisposedException>(() => _ = lifetime.WaitHandle);
    }

    [Test]
    public async Task HookCannotStartClosingItsOwnScopeOrWaitForIdle()
    {
        SceneRuntime runtime = null!;
        bool closeRejected = false, idleRejected = false;
        var loader = new TestLoader
        {
            Starting = (_, _) =>
            {
                try { runtime.Root.DisposeAsync(); }
                catch (InvalidOperationException) { closeRejected = true; }
                try { runtime.WhenIdleAsync(); }
                catch (InvalidOperationException) { idleRejected = true; }
                return Task.CompletedTask;
            }
        };
        runtime = loader.Create();
        await runtime.Root.AcquireAsync("Audio", SceneMode.Run, "use");
        Assert.True(closeRejected && idleRejected && runtime.Root.IsOpen);
        await runtime.DisposeAsync();
    }

    [Test]
    public async Task HookCannotAcquireEvenAcrossAwaitButAnotherCallerCan()
    {
        using var gate = new Gate();
        SceneRuntime runtime = null!;
        Exception? rejected = null;
        var loader = new TestLoader
        {
            Starting = async (ctx, token) =>
            {
                if (ctx.InstanceId.Key != "A") return;
                await gate.Wait();
                try { await runtime.Root.AcquireAsync("Audio", SceneMode.Run, "forbidden"); }
                catch (Exception error) { rejected = error; }
            }
        };
        runtime = loader.Create();
        var area = runtime.Root.AcquireAsync("A", SceneMode.Run, "world");
        await gate.Entered;
        var music = await runtime.Root.AcquireAsync("Audio", SceneMode.Run, "app");
        Assert.True(music.IsValid);
        gate.Open();
        await area;
        Assert.IsInstanceOf<InvalidOperationException>(rejected);
        StringAssert.Contains("USG004", rejected!.Message);
        Assert.AreEqual(1, runtime.Explain("Audio").Owners.Count);
        await runtime.DisposeAsync();
    }
}
