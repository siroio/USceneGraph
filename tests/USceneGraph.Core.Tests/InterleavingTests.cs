using static USceneGraph.SceneMode;
using static USceneGraph.ScenePhase;

namespace USceneGraph.Core.Tests;

/// <summary>Complete a single native operation at a time, including failures and external loss.</summary>
public sealed class InterleavingTests
{
    // Multiple paths of different lengths to a shared service and an independent scene.
    private static readonly SceneCatalog Harbor = new([
        new("Ground"), new("Light", "Ground"), new("Sky", "Ground", "Light"),
        new("Water", "Light", "Sky"), new("Dock", "Water", "Light", "Ground"),
        new("Ships", "Light", "Water", "Sky", "Ground"), new("Harbor", "Dock", "Ships", "Water"),
        new("Map", "Harbor", "Sky", "Dock", "Light", "Ground"), new("Audio")]);

    private sealed record Work(SceneInstanceId Id, ScenePhase Phase, TaskCompletionSource Completion);
    private sealed record Interest(Task<SceneLease> Request, CancellationTokenSource Cancellation);

    // This context also gives await continuations a deterministic home. The test never blocks
    // that thread or relies on timing and always restores NUnit's context on exit.
    private sealed class ManualContext : SynchronizationContext
    {
        private readonly Queue<Action> _queue = new();
        public override void Post(SendOrPostCallback d, object? state) => _queue.Enqueue(() => d(state));

        public void Flush()
        {
            while (_queue.TryDequeue(out var action)) action();
        }
    }

    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public void ReproducibleStepsFinishEveryClaim(bool faults, bool harbor)
    {
        var previous = SynchronizationContext.Current;
        var host = new ManualContext();
        SynchronizationContext.SetSynchronizationContext(host);
        try
        {
            int count = int.TryParse(Environment.GetEnvironmentVariable("USG_STRESS_SEEDS"), out int requested)
                ? Math.Max(requested, 64) : 64;
            var catalog = harbor ? Harbor : TestLoader.Towns;
            for (int seed = 0; seed < count; ++seed) RunScenario(seed, host, faults, catalog);
            TestContext.Out.WriteLine($"{count} seeds x 128 choices with faults={faults}, harbor={harbor}");
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    private static void RunScenario(int seed, ManualContext host, bool faults, SceneCatalog catalog)
    {
        var random = new Random(seed);
        var keys = catalog.LoadOrder;
        var work = new List<Work>();
        var active = new List<Interest>();
        var submitted = new List<Task>();
        var trace = new Queue<string>();
        int eventIndex = 0;
        void Record(string action)
        {
            trace.Enqueue($"{eventIndex}: {action}");
            if (trace.Count > 32) trace.Dequeue();
        }

        string Message() => $"seed={seed}, event={eventIndex}, faults={faults}, harbor={catalog == Harbor}\n" + string.Join("\n", trace);

        Task Defer(SceneInstanceId id, ScenePhase phase)
        {
            var completion = new TaskCompletionSource();
            work.Add(new Work(id, phase, completion));
            Record($"begin {id.Key}@{id.Generation} {phase}");
            return completion.Task;
        }

        var loader = new TestLoader
        {
            Loading = (request, _) => Defer(request.InstanceId, Loading),
            Starting = (ctx, _) => Defer(ctx.InstanceId, Starting),
            Stopping = (id, _) => Defer(id, Stopping),
            Unloading = (id, _) => Defer(id, Unloading)
        };
        var runtime = new SceneRuntime(catalog, loader, new SceneRuntimeOptions {
            MaxConcurrentLoads = 2, OperationTimeout = Timeout.InfiniteTimeSpan, SynchronizationContext = host });
        var scope = runtime.Root.CreateChild("Play");

        void Complete(bool fail)
        {
            int i = random.Next(work.Count);
            var step = work[i];
            work.RemoveAt(i);
            Record($"{(fail ? "fail" : "finish")} {step.Id.Key} {step.Phase}");
            if (fail) step.Completion.SetException(new IOException("injected"));
            else step.Completion.SetResult();
            host.Flush();
        }

        void Inspect()
        {
            if (work.Count(w => w.Phase == Loading) > 2 || work.Select(w => w.Id.Key).Distinct().Count() != work.Count)
                Assert.Fail("Native load bound or single flight violation. " + Message());
            if (work.Count == 0 && submitted.Any(task => !task.IsCompleted))
                Assert.Fail("Unfinished call with no work capable of completing it. " + Message());
            foreach (var key in keys)
            {
                var snapshot = runtime.Explain(key);
                var strongest = snapshot.Owners.Concat(snapshot.Pending).Select(o => o.Mode).DefaultIfEmpty(None).Max();
                if (strongest != snapshot.Target)
                    Assert.Fail($"Incorrect demand for {key}: {snapshot.Target} vs {strongest}. " + Message());
                if (!snapshot.IsRecovering && snapshot.Phase is Active or Starting or Stopping)
                    foreach (var child in catalog[key].Requires)
                        if (runtime.Explain(child).Phase != Active)
                            Assert.Fail($"Running {key} lost required {child}. " + Message());
            }
            foreach (var interest in active)
            {
                if (!interest.Request.IsCompletedSuccessfully) continue;
                var lease = interest.Request.Result;
                if (!lease.IsValid) continue;
                var now = runtime.Explain(lease.InstanceId.Key);
                if (now.InstanceId != lease.InstanceId || now.IsRecovering ||
                    now.Phase is Absent or Loading or Unloading or Quarantined)
                    Assert.Fail("Claim outlived its physical scene. " + Message());
                if (lease.Mode == Run && (now.Phase != Active || now.ActivationId != lease.ActivationId))
                    Assert.Fail("Stale Run became valid. " + Message());
            }
        }

        for (; eventIndex < 128; ++eventIndex)
        {
            int choice = random.Next(10);
            if (choice < 4 || (active.Count == 0 && work.Count == 0))
            {
                var key = keys[random.Next(keys.Count)];
                var mode = random.Next(2) == 0 ? Run : Hold;
                Record($"acquire {key} {mode}");
                var cancel = new CancellationTokenSource();
                var task = scope.AcquireAsync(key, mode, "test", cancel.Token);
                submitted.Add(task);
                active.Add(new Interest(task, cancel));
            }
            else if (choice < 7 && active.Count != 0)
            {
                int i = random.Next(active.Count);
                var entry = active[i];
                active.RemoveAt(i);
                if (entry.Request.IsCompletedSuccessfully)
                {
                    Record("release " + entry.Request.Result.InstanceId.Key);
                    submitted.Add(entry.Request.Result.DisposeAsync().AsTask());
                }
                else
                {
                    Record("cancel");
                    entry.Cancellation.Cancel();
                }
                entry.Cancellation.Dispose();
            }
            else if (faults && choice == 9)
            {
                var key = keys[random.Next(keys.Count)];
                var state = runtime.Explain(key);
                if (state.CanRetryCleanup)
                {
                    Record($"retry {key}");
                    submitted.Add(runtime.RetryCleanupAsync(state.InstanceId));
                }
                else if (state.Phase != Absent)
                {
                    Record($"lose {key}");
                    submitted.Add(runtime.ReportUnloadedAsync(state.InstanceId));
                }
            }
            else if (work.Count != 0) Complete(faults && random.Next(5) == 0);
            host.Flush();
            Inspect();
        }

        var close = scope.DisposeAsync().AsTask();
        submitted.Add(close);
        for (int limit = 0; limit < 100; ++limit)
        {
            host.Flush();
            if (work.Count > 0) { Complete(false); continue; }
            var quarantined = keys.Select(runtime.Explain).FirstOrDefault(s => s.CanRetryCleanup);
            if (quarantined == null) break;
            Record("cleanup " + quarantined.InstanceId.Key);
            submitted.Add(runtime.RetryCleanupAsync(quarantined.InstanceId));
        }
        foreach (var interest in active) interest.Cancellation.Dispose();
        foreach (var task in submitted)
        {
            if (!task.IsCompleted) Assert.Fail("Stranded request or cleanup. " + Message());
            if (!task.IsFaulted) continue;
            var failure = task.Exception!.InnerException;
            if (!faults || failure is not (SceneOperationException or SceneCleanupException or SceneUnavailableException))
                Assert.Fail($"Unexpected error {failure}. " + Message());
        }
        foreach (var key in keys)
        {
            var state = runtime.Explain(key);
            if (state.Phase != Absent || state.IsRecovering || state.Pending.Count != 0 || state.Owners.Count != 0)
                Assert.Fail($"Leaked {key} {state.Phase}, target={state.Target}. " + Message());
        }
        Assert.True(runtime.DisposeAsync().IsCompletedSuccessfully, Message());
    }
}
