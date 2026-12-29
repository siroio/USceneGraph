using System;
using System.Collections;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using USceneGraph.Fixtures;
using USceneGraph.Navigation;
using USceneGraph.Streaming;
using USceneGraph.Unity;

namespace USceneGraph.Tests
{
    public sealed partial class AdditiveTests
    {
        private sealed class FailingView : ToolkitScreen
        {
            internal FailingView(ScreenContext context, VisualElement parent)
                : base(context, parent, new Label()) { }
            internal bool FailOpen;
            internal bool FailRestore;
            public override Task OpenAsync(CancellationToken token) => FailOpen ?
                Task.FromException(new InvalidOperationException("opening")) : Task.CompletedTask;
            public override Task RestoreAsync(CancellationToken token) => FailRestore ?
                Task.FromException(new InvalidOperationException("restoring")) : Task.CompletedTask;
        }

        [UnityTest]
        public IEnumerator RollbackAndEmergencyInputSurviveUnitySceneFailures() => Await(RecoveryJourney());

        private async Task RecoveryJourney()
        {
            var root = new VisualElement();
            FailingView original = null;
            var home = new Screen<int>("Home", (c, _) => original = new FailingView(c, root),
                new SceneKey[] { "Audio" }, root: true, singleInstance: true);
            var fail = new Screen<int>("Fail", (c, _) => new FailingView(c, root) { FailOpen = true },
                new SceneKey[] { "B" });
            var invalid = new Screen<int>("Missing", (c, _) => new FailingView(c, root), new SceneKey[] { "NoEntry" });
            var map = new NavigationMap(new ScreenDefinition[] { home, fail, invalid },
                new Route(home, fail), new Route(home, invalid));
            using var emergency = new NavigationRecovery(root, () => _host.Navigation.ResetAsync(home, 0));
            var nav = _host.StartNavigation(map, new NavigationOptions { EmergencyDisplay = emergency.Show });
            Assert.That((await nav.ResetAsync(home, 0)).Succeeded);
            var id = Runtime.Explain("Audio").InstanceId;
            Assert.That((await nav.PushAsync(invalid, 0)).Status, Is.EqualTo(NavigationStatus.Failed));
            Assert.That(original.Root.enabledSelf);
            Assert.That((await nav.PushAsync(fail, 0)).Status, Is.EqualTo(NavigationStatus.Failed));
            Assert.That(original.Root.enabledSelf);
            Assert.That(Runtime.Explain("B").Phase, Is.EqualTo(ScenePhase.Absent));
            original.FailRestore = true;
            Assert.That((await nav.PushAsync(fail, 0)).Status, Is.EqualTo(NavigationStatus.Emergency));
            var fallback = root.Q("navigation-recovery");
            Assert.That(fallback.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(nav.Inspect().Entries.Any(e => e.HasInput), Is.False);
            Assert.That(original.Root.enabledSelf, Is.False);
            Assert.That((await nav.ResetAsync(home, 0)).Succeeded);
            Assert.That(fallback.style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(nav.Inspect().Entries.Single().HasInput);
            Assert.That(Runtime.Explain("Audio").InstanceId, Is.EqualTo(id));
            await nav.DisposeAsync();
            Assert.That(root.childCount, Is.EqualTo(1));
            Debug.Log("USG-TEST load failure, failed open, restore failure, bootstrap recovery");
        }

        [UnityTest]
        public IEnumerator StaleApprovalAndLowMemoryNeverMoveThePlayer() => Await(UnsafeTransfers());

        private async Task UnsafeTransfers()
        {
            await _host.DisposeAsync();
            _host = new UnitySceneHost(new SceneCatalog(new[]
            {
                SceneDefinition.ForAsset("Terrain", Paths.Terrain).WithPreload(4),
                SceneDefinition.ForAsset("A", Paths.East, "Terrain").WithPreload(5),
                SceneDefinition.ForAsset("B", Paths.West, "Terrain").WithPreload(6)
            }));
            var index = new WorldIndex(new[]
            {
                new WorldArea("A", 0, -50, 100, 50), new WorldArea("B", -100, -50, 0, 50)
            });
            var east = JourneySession.East;
            var west = JourneySession.West;
            int moves = 0;
            var options = new WorldOptions { EnterRadius = 1, ExitRadius = 5, ExitGraceSeconds = 0, MaxResidentMiB = 14 };
            var limited = _host.StartWorld(index, options);
            await limited.UpdateAsync(new[] { east }, 0);
            var denied = await limited.TransferAsync(0, west, 2, _ => ++moves > 0);
            Assert.That(denied.Status, Is.EqualTo(TransferStatus.BudgetExceeded));
            Assert.That(limited.IsAreaReady(east));
            Assert.That(Count(Paths.West), Is.Zero);
            await limited.DisposeAsync();
            options.MaxResidentMiB = 15;
            var world = _host.StartWorld(index, options);
            await world.UpdateAsync(new[] { east }, 0);
            var original = Loaded("A");
            var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var old = world.TransferAsync(0, west, 2, _ => ++moves > 0,
                (_, _) => { entered.SetResult(true); return answer.Task; });
            await entered.Task;
            Assert.That(Count(Paths.West), Is.EqualTo(1));
            Assert.That(world.IsAreaReady(east));
            var latest = await world.TransferAsync(0, east, 2, _ => { moves++; return true; });
            Assert.That(latest.Arrived);
            Assert.That((await old).Status, Is.EqualTo(TransferStatus.Superseded));
            answer.SetResult(true);
            await Task.Yield();
            Assert.That(moves, Is.EqualTo(1));
            Assert.That(original, Is.EqualTo(Loaded("A")));
            Assert.That(Count(Paths.West), Is.Zero);
            Debug.Log("USG-TEST 14 MiB rejected, 15 MiB safe, superseded transfer released West");
        }
    }
}
