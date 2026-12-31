#if DEVELOPMENT_BUILD && !UNITY_EDITOR
using System;
using System.Threading.Tasks;
using Unity.Profiling;
using UnityEngine;
using USceneGraph.Multiplayer;
using USceneGraph.Navigation;
using USceneGraph.Streaming;
using USceneGraph.Unity;

namespace USceneGraph.Fixtures
{
    internal static class PlayerAllocations
    {
        internal sealed class HomePage : NavigationNode
        {
            internal static int Updates { get; private set; }
            public override void Update(float deltaTime) => Updates++;
        }

        private const int Samples = 1000;
        private const ProfilerRecorderOptions Options =
            ProfilerRecorderOptions.CollectOnlyOnCurrentThread | ProfilerRecorderOptions.SumAllSamplesInFrame;

        internal static void CheckReferences(UnitySceneHost host, SceneLease area, SceneActivation activation)
        {
            long control = Measure("Control", () =>
            {
                GC.KeepAlive(new byte[128]);
                return true;
            }, maxPerCall: 1);
            if (control != Samples) throw new InvalidOperationException("GC.Alloc did not detect the control allocations.");

            var scope = host.Runtime.Root;
            var door = new SceneRef<GameObject>("A", "Door");
            var missing = new SceneRef<GameObject>("A", "Missing");
            var terrain = new SceneRef<ITerrain>("Terrain", "Service");
            var handle = area.Require(door);

            Measure("LeaseLifetime", () => !area.Lifetime.IsCancellationRequested);
            Measure("TryGet", () => handle.TryGet(out _));
            Measure("TryResolve", () => scope.TryResolve(door, out _));
            Measure("TryResolveMiss", () => !scope.TryResolve(missing, out _));
            Measure("LeaseRequire", () => area.Require(door).TryGet(out _));
            Measure("DependencyRequire", () => activation.Require(terrain).TryGet(out _));
            Measure("TryGetScene", () => host.TryGetScene(area.InstanceId, out _));
            Measure("Explain", () => host.Runtime.Explain(door.Key).Owners.Count > 0);
            Measure("History", () => host.Runtime.History().Count > 0);
            Measure("Shared", () =>
            {
                var task = scope.AcquireAsync(area.InstanceId.Key, SceneMode.Run, "shared");
                return task.IsCompletedSuccessfully && task.Result.DisposeAsync().IsCompletedSuccessfully;
            }, maxPerCall: 3);
            Measure("RunShared", () =>
            {
                var result = scope.RunAsync(area.InstanceId.Key, "shared");
                return result.IsCompletedSuccessfully && result.Result.DisposeAsync().IsCompletedSuccessfully;
            }, maxPerCall: 1);
            Measure("HoldShared", () =>
            {
                var result = scope.HoldAsync(area.InstanceId.Key, "preload");
                return result.IsCompletedSuccessfully && result.Result.DisposeAsync().IsCompletedSuccessfully;
            }, maxPerCall: 1);

            int notifications = 0;
            Action onReleased = () => notifications++;
            Measure("SharedWithCallback", () =>
            {
                var task = scope.AcquireAsync(area.InstanceId.Key, SceneMode.Run, "shared");
                if (!task.IsCompletedSuccessfully) return false;
                int before = notifications;
                using var subscription = task.Result.Lifetime.Register(onReleased);
                return task.Result.DisposeAsync().IsCompletedSuccessfully && notifications == before + 1;
            }, maxPerCall: 14);
        }

        /// <summary>同じ参加者の照合と、物理ロードを発生させない予測の修正を計測する。</summary>
        internal static async Task CheckPredictionsAsync(UnitySceneHost host)
        {
            await using var match = new SceneSession<ulong>(host.Root);
            var peers = match.CreateSource<ulong>(id => id);
            var player = peers.Join(42);
            match.BeginRound(1);
            player.TryMarkReady(1);
            Measure("PeerLookup", () => peers.TryGet(42, out var current) && current.IsReady);

            await using var timeline = new SceneTimeline(player.Scope);
            long tick = 0;
            Measure("Timeline", () =>
            {
                tick++;
                timeline.Set(tick, "B");
                timeline.Release(tick + 1);
                return timeline.RollbackFrom(tick) == 2 && timeline.ConfirmThroughAsync(tick).IsCompletedSuccessfully;
            });
        }

        internal static async Task CheckPendingAsync(UnitySceneHost host, SceneLease area, WorldPoint[] points)
        {
            if (!host.TryGetScene(area.InstanceId, out var scene)) throw new InvalidOperationException("Missing area.");
            var controller = scene.GetRootGameObjects()[0].GetComponent<FixtureController>();
            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            controller.WaitAtStart = gate.Task;
            var pending = host.World.UpdateAsync(points, 0);
            var start = points[0];
            try
            {
                int step = 0;
                Measure("MovingWhileLoading", () =>
                {
                    points[0] = new WorldPoint(start.X + ++step * .001, start.Z);
                    return !pending.IsCompleted && ReferenceEquals(pending, host.World.UpdateAsync(points, 0));
                });
            }
            finally
            {
                points[0] = start;
                controller.WaitAtStart = Task.CompletedTask;
                gate.TrySetResult(true);
                await pending;
            }
        }

        internal static void CheckFrame(UnitySceneHost host, WorldPoint[] points)
        {
            var previous = host.Runtime.CaptureDiagnostics();
            Measure("CachedDiagnostics", () => ReferenceEquals(previous, host.Runtime.CaptureDiagnostics(previous)));
            Measure("NavigationInspect", () => host.Navigation.Inspect().Entries.Count == 1);
            Measure("WorldInspect", () => host.World.Inspect().Areas.Count == 1);
            Measure("Tick", () =>
            {
                int before = HomePage.Updates;
                host.Navigation.Tick(1f / 60);
                return HomePage.Updates == before + 1;
            });
            Measure("WorldUpdate", () => host.World.UpdateAsync(points, 0).IsCompletedSuccessfully &&
                host.World.IsAreaReady(points[0]));
            int step = 0;
            var start = points[0];
            Measure("WorldMove", () =>
            {
                points[0] = new WorldPoint(start.X + ++step * .001, start.Z);
                return host.World.UpdateAsync(points, 0).IsCompletedSuccessfully && host.World.IsAreaReady(points[0]);
            });
            points[0] = start;
            Measure("SingleObserver", () =>
            {
                var next = new WorldPoint(start.X - ++step * .001, start.Z);
                return host.World.UpdateAsync(next, 0).IsCompletedSuccessfully && host.World.IsAreaReady(next);
            });
        }

        internal static async Awaitable CheckIdleAsync()
        {
            const int frames = 60;
            for (int i = 0; i < 16; i++) await Awaitable.NextFrameAsync();
            int before = HomePage.Updates;
            using var recorder = ProfilerRecorder.StartNew(ProfilerCategory.Internal, "GC.Alloc", frames + 1, Options);
            for (int i = 0; i < frames; i++) await Awaitable.NextFrameAsync();
            recorder.Stop();
            long count = 0;
            for (int i = 0; i < recorder.Count; i++) count += recorder.GetSample(i).Count;
            int updates = HomePage.Updates - before;
            if (updates < frames - 1 || updates > frames + 1)
                throw new InvalidOperationException($"Unexpected navigation updates over {frames} frames: {updates}.");
            Debug.Log($"USG-TEST Alloc Idle frames={frames} count={count}");
            if (!recorder.Valid || count != 0) throw new InvalidOperationException("Unexpected idle allocations.");
        }

        private static long Measure(string name, Func<bool> action, int maxPerCall = 0)
        {
            for (int i = 0; i < 64; i++)
                if (!action()) throw new InvalidOperationException(name + " warmup failed.");

            using var recorder = ProfilerRecorder.StartNew(ProfilerCategory.Internal, "GC.Alloc", 1, Options);
            for (int i = 0; i < Samples; i++)
                if (!action()) throw new InvalidOperationException(name + " failed.");
            recorder.Stop();
            long count = recorder.Count == 0 ? 0 : recorder.GetSample(0).Count;
            Debug.Log($"USG-TEST Alloc {name} samples={Samples} count={count}");
            if (!recorder.Valid || count > (long)maxPerCall * Samples)
                throw new InvalidOperationException(name + " allocation budget exceeded.");
            return count;
        }
    }
}
#endif
