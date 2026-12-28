using static USceneGraph.SceneMode;
using static USceneGraph.ScenePhase;

namespace USceneGraph.Core.Tests;

public sealed class ScenarioTests
{
    // Keep all native steps blocked between cuts, then release every outstanding operation
    // and those it spawns. All observation uses the public async API.
    private sealed class Stepper
    {
        private TaskCompletionSource _blocked = NewGate();
        private static TaskCompletionSource NewGate() => new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Task Wait() => Volatile.Read(ref _blocked).Task;

        internal TestLoader CreateLoader() => new()
        {
            Loading = (_, _) => Wait(),
            Starting = (_, _) => Wait(),
            Stopping = (_, _) => Wait(),
            Unloading = (_, _) => Wait()
        };

        internal async Task Drain(SceneRuntime runtime)
        {
            _blocked.SetResult();
            await runtime.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Volatile.Write(ref _blocked, NewGate());
        }
    }

    private static IEnumerable<string> Orders(string prefix = "")
    {
        if (prefix.Length == 6) { yield return prefix; yield break; }
        foreach (var next in "AQBaqb")
        {
            if (prefix.Contains(next) || char.IsLower(next) && !prefix.Contains(char.ToUpperInvariant(next))) continue;
            foreach (var result in Orders(prefix + next)) yield return result;
        }
    }

    private interface IMixer { }
    private sealed class Mixer : IMixer { }

    [Test]
    public async Task SharedAudioTrace()
    {
        var catalog = new SceneCatalog([
            new("Audio"), new("Home", "Audio"), new("Battle", "Audio")]);
        var mixer = new Mixer();
        var loader = new TestLoader
        {
            Starting = (activation, _) =>
            {
                if (activation.InstanceId.Key == "Audio")
                    activation.Publish<IMixer>("Mixer", mixer, required: true);
                else
                {
                    var handle = activation.Require<IMixer>("Audio", "Mixer");
                    Assert.True(handle.TryGet(out var shared));
                    Assert.AreSame(mixer, shared);
                }
                return Task.CompletedTask;
            }
        };
        await using var runtime = new SceneRuntime(catalog, loader);
        var ui = runtime.Root.CreateChild("UI");
        var play = runtime.Root.CreateChild("Play");
        int available = 0, lost = 0;
        using var observation = ui.Observe(new SceneRef<IMixer>("Audio", "Mixer"),
            _ => available++, () => lost++);

        void Check(string step, ScenePhase phase, string expected)
        {
            var state = runtime.Explain("Audio");
            var owners = string.Join(", ", state.Owners.OrderBy(o => o.Parent!.Value.Key)
                .Select(o => $"{o.Parent!.Value.Key} {o.Mode}"));
            TestContext.Out.WriteLine($"{step} | Audio {state.Phase} | {owners}");
            Assert.AreEqual(phase, state.Phase);
            Assert.AreEqual(expected, owners);
            Assert.IsEmpty(state.Pending);
        }

        Check("observe", Absent, "");
        var home = await ui.AcquireAsync("Home", Run, "visible");
        var keep = await ui.AcquireAsync("Home", Hold, "return");
        Check("home", Active, "Home Run");
        var battle = await play.AcquireAsync("Battle", Run, "playing");
        Check("both", Active, "Battle Run, Home Run");
        await home.DisposeAsync();
        Check("hide home", Active, "Battle Run, Home Hold");
        await battle.DisposeAsync();
        Check("exit battle", Held, "Home Hold");
        Assert.AreEqual(1, lost);
        await keep.DisposeAsync();
        Check("release home", Absent, "");
        Assert.AreEqual(1, available);
        Assert.AreEqual(1, lost);
        foreach (var phase in new[] { Loading, Starting, Stopping, Unloading })
            Assert.AreEqual(1, loader.Count("Audio", phase));
    }

    [Test]
    public async Task TownSchedules()
    {
        int count = 0;
        foreach (var order in Orders())
        for (int mask = 0; mask < 32; ++mask)
        {
            var steps = new Stepper();
            var loader = steps.CreateLoader();
            var runtime = loader.Create();
            var world = runtime.Root.CreateChild("World");
            var quest = runtime.Root.CreateChild("Quest");
            var claims = new Dictionary<char, (Task<SceneLease> Task, CancellationTokenSource Cancel)>();
            var releases = new List<Task>();
            for (int i = 0; i < order.Length; ++i)
            {
                char id = char.ToUpperInvariant(order[i]);
                if (order[i] == id)
                {
                    var token = new CancellationTokenSource();
                    var owner = id == 'Q' ? quest : world;
                    claims.Add(id, (owner.AcquireAsync(id == 'B' ? "B" : "A",
                        id == 'Q' ? Hold : Run, id.ToString(), token.Token), token));
                }
                else
                {
                    var (request, token) = claims[id];
                    claims.Remove(id);
                    if (request.IsCompletedSuccessfully)
                        releases.Add((await request).DisposeAsync().AsTask());
                    else
                    {
                        token.Cancel();
                        Assert.True(request.IsCanceled);
                    }
                    token.Dispose();
                }
                if (i != 5 && (mask & (1 << i)) == 0) continue;
                await steps.Drain(runtime);
                string trace = $"order={order}, mask={mask}, after={i}";
                bool a = claims.ContainsKey('A'), b = claims.ContainsKey('B'), q = claims.ContainsKey('Q');
                Assert.AreEqual(a ? Active : q ? Held : Absent, runtime.Explain("A").Phase, trace);
                Assert.AreEqual(b ? Active : Absent, runtime.Explain("B").Phase, trace);
                var terrain = runtime.Explain("Terrain");
                Assert.AreEqual(a || b ? Active : q ? Held : Absent, terrain.Phase, trace);
                Assert.AreEqual((a || q ? 1 : 0) + (b ? 1 : 0), terrain.Owners.Count, trace);
                Assert.IsEmpty(terrain.Pending, trace);
                Assert.True(claims.Values.All(t => t.Task.IsCompletedSuccessfully && t.Task.Result.IsValid), trace);
                Assert.True(releases.All(t => t.IsCompletedSuccessfully), trace);
            }
            await runtime.DisposeAsync();
            foreach (var key in new[] { "A", "B", "Terrain" })
                Assert.AreEqual(loader.Count(key), loader.Count(key, Unloading));
            ++count;
        }
        Assert.AreEqual(2880, count);
    }

    [Test]
    public async Task TenThousandSynchronousLoadsAndReleasesDoNotRecurse()
    {
        var catalog = new SceneCatalog(Enumerable.Range(0, 10000).Select(i =>
            i == 9999 ? new SceneDefinition("9999") : new SceneDefinition(i.ToString(), (i + 1).ToString())));
        var loader = new TestLoader();
        await using var runtime = new SceneRuntime(catalog, loader, new SceneRuntimeOptions { HistoryCapacity = 0 });
        var root = await runtime.Root.AcquireAsync("0", Run, "deep");
        Assert.AreEqual(Active, runtime.Explain("9999").Phase);
        await root.DisposeAsync();
        Assert.AreEqual(Absent, runtime.Explain("9999").Phase);
        Assert.AreEqual(40000, loader.Calls.Count);
        Assert.IsEmpty(runtime.History());
    }

    [Test]
    public async Task TownWithMusicAndQuestAcrossOneHundredPlaySessions()
    {
        var loader = new TestLoader
        {
            Starting = (activation, _) =>
            {
                activation.Publish("service", new object(), required: true);
                return Task.CompletedTask;
            }
        };
        await using var runtime = loader.Create();
        var music = await runtime.Root.AcquireAsync("Audio", Run, "music");
        var mixer = music.Require<object>("service");
        var chest = new SceneRef<object>("A", "service");
        for (int turn = 0; turn < 100; turn++)
        {
            var play = runtime.Root.CreateChild("Play");
            var world = play.CreateChild("World");
            var quest = play.CreateChild("Quest");
            var debug = play.CreateChild("Debug");
            int visible = 0;
            play.Observe(chest, _ => ++visible, () => --visible);
            await world.AcquireAsync("A", Run, "player");
            var request = await quest.AcquireAsync("A", Run, "event");
            await debug.AcquireAsync("A", Hold, "inspect");
            await world.AcquireAsync("B", Run, "neighbor");
            var handle = request.Require<object>("service");
            await debug.DisposeAsync();
            await world.DisposeAsync();
            Assert.AreEqual(1, visible);
            Assert.True(handle.TryGet(out _));
            if (turn % 2 == 0)
            {
                await runtime.ReportUnloadedAsync(runtime.Explain("Terrain").InstanceId);
                await runtime.WhenIdleAsync();
                Assert.False(handle.TryGet(out _));
                Assert.Zero(visible);
                await quest.AcquireAsync("A", Run, "recover");
                Assert.AreEqual(1, visible);
                Assert.False(handle.TryGet(out _));
            }
            await play.DisposeAsync();
            Assert.True(mixer.TryGet(out _));
            foreach (var key in new[] { "A", "B", "Terrain" })
            {
                var snapshot = runtime.Explain(key);
                Assert.AreEqual(Absent, snapshot.Phase);
                Assert.AreEqual(0, snapshot.ObserverCount);
                Assert.IsEmpty(snapshot.Owners);
                Assert.IsEmpty(snapshot.Pending);
            }
        }
        Assert.AreEqual(1, loader.Count("Audio"));
        Assert.AreEqual(0, loader.Count("Audio", Stopping));
    }
}
