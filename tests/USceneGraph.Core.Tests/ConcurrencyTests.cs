using System.Collections.Concurrent;
using static USceneGraph.SceneMode;
using static USceneGraph.ScenePhase;

namespace USceneGraph.Core.Tests;

public sealed class ConcurrencyTests
{
    [Test]
    public async Task ConcurrentCallers()
    {
        const int size = 128;
        using var gate = new Gate();
        var loader = new TestLoader { Loading = (_, _) => gate.Wait() };
        var runtime = loader.Create();
        var tokens = Enumerable.Range(0, size).Select(_ => new CancellationTokenSource()).ToArray();
        var requests = new Task<SceneLease>[size];
        await Task.WhenAll(Enumerable.Range(0, size).Select(i => Task.Run(() =>
        {
            requests[i] = runtime.Root.AcquireAsync("Audio", Run, $"listener {i}", tokens[i].Token);
        })));
        await gate.Entered;
        Assert.AreEqual(size, runtime.Explain("Audio").Pending.Count);
        await Task.WhenAll(tokens.Where((_, i) => i % 2 == 0).Select(t => Task.Run(t.Cancel)));
        Assert.AreEqual(size / 2, runtime.Explain("Audio").Pending.Count);
        gate.Open();
        await runtime.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
        var granted = requests.Where(r => r.IsCompletedSuccessfully).Select(r => r.Result).ToArray();
        Assert.AreEqual(size / 2, granted.Length);
        Assert.AreEqual(size / 2, granted.Select(l => l.LeaseId).Distinct().Count());
        Assert.AreEqual(size / 2, requests.Count(r => r.IsCanceled));
        Assert.AreEqual(1, loader.Count("Audio"));
        Assert.AreEqual(1, loader.Count("Audio", Starting));
        await Task.WhenAll(granted.Concat(granted).Select(lease => Task.Run(async () => await lease.DisposeAsync())));
        await runtime.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(1, loader.Count("Audio", Stopping));
        Assert.AreEqual(1, loader.Count("Audio", Unloading));
        Assert.AreEqual(Absent, runtime.Explain("Audio").Phase);
        foreach (var token in tokens) token.Dispose();
        await runtime.DisposeAsync();
    }

    [Test]
    public async Task ParallelSlotLimitOnlyAppliesToPhysicalLoads()
    {
        using var loading = new Gate();
        using var starting = new Gate();
        var loader = new TestLoader
        {
            Loading = (_, _) => loading.Wait(),
            Starting = (ctx, _) => ctx.InstanceId.Key == "Audio" ? starting.Wait() : Task.CompletedTask
        };
        var runtime = loader.Create(new SceneRuntimeOptions { MaxConcurrentLoads = 2 });
        var a = runtime.Root.AcquireAsync("A", Run, "area");
        var b = runtime.Root.AcquireAsync("B", Run, "area");
        var audio = runtime.Root.AcquireAsync("Audio", Run, "music");
        Assert.AreEqual(2, loader.Calls.Count);
        Assert.AreEqual(1, loader.Count("Audio"));
        Assert.AreEqual(1, loader.Count("Terrain"));
        loading.Open();
        await starting.Entered;
        await Task.WhenAll(a, b).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(audio.IsCompleted);
        Assert.AreEqual(Active, runtime.Explain("A").Phase);
        starting.Open();
        await audio;
        await runtime.DisposeAsync();
    }

    [Test]
    public async Task WorkerCommandsAndLoaderContinuationsAreMarshalledToHost()
    {
        using var context = new HostContext();
        var threads = new ConcurrentBag<int>();
        void Note() => threads.Add(Environment.CurrentManagedThreadId);
        var loader = new TestLoader
        {
            Loading = async (_, _) => { Note(); await Task.Yield(); Note(); },
            Validate = _ => Note(),
            Starting = async (activation, _) =>
            {
                Note();
                await Task.Yield();
                Note();
                activation.Publish("mixer", new object());
            },
            Stopping = (_, _) => { Note(); return Task.CompletedTask; },
            Unloading = async (_, _) => { Note(); await Task.Yield(); Note(); }
        };
        var runtime = loader.Create(new SceneRuntimeOptions { SynchronizationContext = context });
        var mixer = new SceneRef<object>("Audio", "mixer");
        var onHost = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = runtime.Root.Observe(mixer, handle =>
        {
            Note();
            onHost.SetResult(handle.TryGet(out _));
        }, Note);
        var lease = await Task.Run(() => runtime.Root.AcquireAsync("Audio", Run, "app"));
        Assert.True(await onHost.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Throws<InvalidOperationException>(() => runtime.Root.TryResolve(mixer, out _));
        await Task.Run(async () => await lease.DisposeAsync());
        await runtime.DisposeAsync();
        Assert.AreEqual(10, threads.Count);
        Assert.That(threads, Is.All.EqualTo(context.ThreadId));
    }

    private sealed class HostContext : SynchronizationContext, IDisposable
    {
        private readonly BlockingCollection<(SendOrPostCallback Action, object? State)> _work = new();
        private readonly Thread _thread;
        public int ThreadId => _thread.ManagedThreadId;

        internal HostContext()
        {
            _thread = new Thread(() =>
            {
                SetSynchronizationContext(this);
                foreach (var (action, state) in _work.GetConsumingEnumerable()) action(state);
            }) { IsBackground = true };
            _thread.Start();
        }

        public override void Post(SendOrPostCallback d, object? state) => _work.Add((d, state));

        public void Dispose()
        {
            _work.CompleteAdding();
            if (!_thread.Join(TimeSpan.FromSeconds(5))) throw new TimeoutException("Host thread did not exit.");
            _work.Dispose();
        }
    }
}
