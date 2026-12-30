#if !UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;
using USceneGraph.Fixtures.Generated;
using USceneGraph.Navigation;
using USceneGraph.Streaming;
using USceneGraph.Unity;

namespace USceneGraph.Fixtures
{
    // Real frames from the standalone smoke Player, never auto-started in the Editor.
    public sealed class PlayerSoak : MonoBehaviour
    {
        private readonly List<double> _frames = new(4096);
        private long _peakManaged;

        private void Update()
        {
            _frames.Add(Time.unscaledDeltaTime * 1000d);
            _peakManaged = Math.Max(_peakManaged, GC.GetTotalMemory(false));
        }

        private static double P95(List<double> values)
        {
            values.Sort();
            return values[(int)Math.Ceiling(values.Count * .95) - 1];
        }

        private static void Check(bool condition, string context)
        {
            if (!condition) throw new InvalidOperationException("Journey soak " + context);
        }

        public static async Task RunAsync()
        {
            var probe = new GameObject("Journey metrics").AddComponent<PlayerSoak>();
            try { await probe.MeasureAsync(); }
            finally { Destroy(probe.gameObject); }
        }

        private async Task MeasureAsync()
        {
            const int count = 100;
            var timings = new List<double>(count);
            var root = new VisualElement();
            var samples = new List<WeakReference>();
            ToolkitScreen View(ScreenContext context, VisualElement tree)
            {
                var screen = new ToolkitScreen(context, root, tree);
                if (samples.Count < 90 && context.EntryId > 1)
                {
                    samples.Add(new WeakReference(context));
                    samples.Add(new WeakReference(context.Scope));
                    samples.Add(new WeakReference(screen));
                }
                return screen;
            }
            Func<NavigationNode> lifecycle = null;
#if DEVELOPMENT_BUILD
            lifecycle = static () => new PlayerAllocations.HomePage();
#endif
            var home = new Screen<int>("Home", (ctx, i) => View(ctx, new Label("Home")), root: true,
                lifecycle: lifecycle);
            var party = new Screen<int>("Party", (ctx, i) => View(ctx, new Label("Party")));
            var confirm = new Dialog<int, bool>("Confirm", (ctx, i) => View(ctx, new Button()));
            await using var host = new UnitySceneHost(SceneBindings.CreateCatalog());
            var runtime = host.Runtime;
            var nav = host.StartNavigation(new NavigationMap(new ScreenDefinition[] { home, party, confirm }, new Route(home, party)));
            var world = host.StartWorld(new WorldIndex(new[] { new WorldArea("A", 0, -50, 100, 50),
                new WorldArea("B", -100, -50, 0, 50) }),
                new WorldOptions { EnterRadius = 1, ExitRadius = 8, ExitGraceSeconds = 0 });
            var audio = await runtime.Root.AcquireAsync(SceneBindings.Scene_Audio, SceneMode.Run, "Music");
            var music = audio.Require(SceneBindings.Service_Sound);
            var quest = runtime.Root.CreateChild("Persistent quest");
            var east = await world.PinAsync(quest, "A", SceneMode.Hold, "Return");
            Check((await nav.ResetAsync(home, 0)).Succeeded, "root");
            var start = new[] { JourneySession.East };
            var destination = new[] { JourneySession.West };
#if DEVELOPMENT_BUILD
            await PlayerAllocations.CheckPendingAsync(host, east, start);
#endif
            await world.UpdateAsync(start, 0);
            await runtime.WhenIdleAsync();
#if DEVELOPMENT_BUILD
            PlayerAllocations.CheckFrame(host, start);
            await PlayerAllocations.CheckIdleAsync();
#endif
            var baseline = runtime.CaptureDiagnostics();
            var sceneCount = SceneManager.sceneCount;
            int gc = GC.CollectionCount(0);
            long managed = GC.GetTotalMemory(true);
            long steady = 0;
            int aliveHalfway = 0;
            _frames.Clear();
            _peakManaged = managed;
            for (int i = 0; i < count; i++)
            {
                Check((await nav.PushAsync(party, i)).Succeeded, "push");
                var first = await nav.PresentAsync(quest, confirm, i);
                var second = await nav.PresentAsync(quest, confirm, -i);
                Check(first.Change.Succeeded && second.Change.Succeeded, "modals");
                var begin = Time.realtimeSinceStartupAsDouble;
                await world.UpdateAsync(destination, 2 * i + 1);
                timings.Add((Time.realtimeSinceStartupAsDouble - begin) * 1000);
                Check(world.IsAreaReady(destination[0]) && root.Children().Count(e => e.enabledSelf) == 1, "west");
                Check((await nav.BackAsync()).Succeeded && (await second.Ticket.Result).End == ModalEnd.Dismissed, "dismiss");
                Check((await first.Ticket.ResolveAsync(true)).Succeeded && (await first.Ticket.Result).Value, "answer");
                Check((await nav.BackAsync()).Succeeded, "back");
                await world.UpdateAsync(start, 2 * i + 2);
                await runtime.WhenIdleAsync();
                if (i == 49)
                {
                    steady = GC.GetTotalMemory(true);
                    aliveHalfway = samples.Count(r => r.IsAlive);
                }
                var sample = runtime.CaptureDiagnostics();
                var ui = nav.Inspect();
                Check(sample.References.Count == baseline.References.Count && sample.Exports.Count == baseline.Exports.Count &&
                    ui.Entries.Count == 1 && ui.Entries[0].HasInput && ui.Quarantined == 0 &&
                    ui.Stage == NavigationStage.Idle && root.childCount == 1 && SceneManager.sceneCount == sceneCount &&
                    music.TryGet(out _) && sample.Scenes["A"].InstanceId == east.InstanceId, "baseline " + i);
                foreach (var item in sample.Scenes)
                {
                    var current = item.Value;
                    var initial = baseline.Scenes[item.Key];
                    Check(current.Phase == initial.Phase && current.Owners.Count == initial.Owners.Count &&
                        current.ObserverCount == initial.ObserverCount && current.Pending.Count == 0 &&
                        current.OperationId == null, "owners " + i + " " + item.Key);
                }
            }
            var retained = GC.GetTotalMemory(true);
            int alive = samples.Count(r => r.IsAlive);
            Debug.Log($"USG-TEST GC sampled={samples.Count} alive50={aliveHalfway} alive100={alive}");
            Check(alive == 0, "views, owners or contexts from the first ten iterations survived GC");
            int frames = _frames.Count;
            Check(frames > 0, "frame sampling");
            var frame = P95(_frames);
            await host.DisposeAsync();
            Check(root.childCount == 0 && SceneManager.sceneCount == 1 && runtime.IsRetired && !music.TryGet(out _), "teardown");
            Debug.Log(FormattableString.Invariant($"USG-TEST Soak cycles={count} frames={frames} westP95Ms={P95(timings):F3} frameP95Ms={frame:F3} gc0={GC.CollectionCount(0) - gc} managedStart={managed} managedPeak={_peakManaged} managedAt50={steady} managedAt100={retained} managedEnd={GC.GetTotalMemory(true)} leaks=0"));
        }
    }
}
#endif
