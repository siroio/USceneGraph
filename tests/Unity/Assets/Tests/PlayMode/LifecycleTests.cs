using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using USceneGraph.Fixtures;
using Object = UnityEngine.Object;

namespace USceneGraph.Tests
{
    public sealed partial class AdditiveTests
    {
        [UnityTest]
        public IEnumerator StagedExportsStayPrivateAndPartialStartsAreCompensated() => Await(StartFailure());

        private async Task StartFailure()
        {
            var hold = await App.AcquireAsync("A", SceneMode.Hold, "quest");
            var controller = Controller("A");
            var door = new SceneRef<GameObject>("A", "Door");
            var notices = new List<string>();
            using var observer = App.Observe(door, _ => notices.Add("up"), () => notices.Add("down"));

            foreach (var step in new[] { "initialize", "activate" })
            {
                controller.Steps.Clear();
                controller.FailOnceAt = step;
                var failure = await Throws<SceneOperationException>(App.AcquireAsync("A", SceneMode.Run, "fault"));
                Assert.That(failure.Phase, Is.EqualTo(ScenePhase.Starting));
                Assert.That(failure.InnerException.Message, Is.EqualTo("Injected: " + step));
                await Runtime.WhenIdleAsync();
                Assert.That(controller.Steps, Is.EqualTo(step == "initialize"
                    ? new[] { "initialize", "terminate" }
                    : new[] { "initialize", "activate", "deactivate", "terminate" }));
                Assert.That(controller.Lifetime.IsCancellationRequested, Is.True);
                Assert.That(notices, Is.Empty);
                Assert.That(hold.IsValid, Is.True);
                Assert.That(Runtime.Explain("A").Phase, Is.EqualTo(ScenePhase.Held));
                Assert.That(Runtime.Explain("Terrain").Phase, Is.EqualTo(ScenePhase.Held));
            }

            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            controller.WaitAtStart = gate.Task;
            var waiting = App.AcquireAsync("A", SceneMode.Run, "ready after hook");
            try
            {
                Assert.That(Runtime.Explain("A").Phase, Is.EqualTo(ScenePhase.Starting));
                Assert.That(waiting.IsCompleted, Is.False);
                Assert.That(App.TryResolve(door, out _), Is.False);
                Assert.That(notices, Is.Empty);
            }
            finally { gate.TrySetResult(true); }
            var ready = await waiting;
            Assert.That(ready.InstanceId, Is.EqualTo(hold.InstanceId));
            Assert.That(notices, Is.EqualTo(new[] { "up" }));
            Assert.That(App.TryResolve(door, out var borrowed), Is.True);
            await ready.DisposeAsync();
            Assert.That(notices, Is.EqualTo(new[] { "up", "down" }));
            Assert.That(borrowed.TryGet(out _), Is.False);
            await hold.DisposeAsync();
            Absent("A", Paths.East);
        }

        [UnityTest]
        public IEnumerator RetryOnlyUnfinishedStopStepsAndKeepDependenciesUntilSafe() => Await(StopFailure());

        private async Task StopFailure()
        {
            foreach (var step in new[] { "deactivate", "terminate" })
            {
                var lease = await App.AcquireAsync("A", SceneMode.Run, "cleanup");
                var door = lease.Require<GameObject>("Door");
                var controller = Controller("A");
                var steps = controller.Steps;
                controller.FailOnceAt = step;
                var failure = await Throws<SceneCleanupException>(lease.DisposeAsync().AsTask());
                Assert.That(failure.Failures.Single().Phase, Is.EqualTo(ScenePhase.Stopping));
                var stuck = Runtime.Explain("A");
                Assert.That(stuck.Phase, Is.EqualTo(ScenePhase.Quarantined));
                Assert.That(stuck.LastFailure.InstanceId, Is.EqualTo(lease.InstanceId));
                Assert.That(stuck.CanRetryCleanup, Is.True);
                Assert.That(door.TryGet(out _), Is.False);
                Assert.That(Count(Paths.East), Is.EqualTo(1));
                Assert.That(Runtime.Explain("Terrain").Phase, Is.EqualTo(ScenePhase.Active));
                await Throws<SceneUnavailableException>(App.AcquireAsync("A", SceneMode.Run, "blocked"));
                await Runtime.RetryCleanupAsync(stuck.InstanceId);
                Assert.That(steps, Is.EqualTo(step == "deactivate"
                    ? new[] { "initialize", "activate", "deactivate", "deactivate", "terminate" }
                    : new[] { "initialize", "activate", "deactivate", "terminate", "terminate" }));
                Absent("A", Paths.East);
                Absent("Terrain", Paths.Terrain);
            }
        }

        [UnityTest]
        public IEnumerator SuspendedActivationDoesNotBlockAudioAndCannotPublishAfterLoss() =>
            Await(LossDuringStart());

        private async Task LossDuringStart()
        {
            var hold = await App.AcquireAsync("A", SceneMode.Hold, "pin");
            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var controller = Controller("A");
            controller.WaitAtStart = gate.Task;
            int notifications = 0;
            using var watch = App.Observe(new SceneRef<GameObject>("A", "Door"),
                _ => notifications++, () => notifications++);
            var start = App.AcquireAsync("A", SceneMode.Run, "starting");
            var lifetime = controller.Lifetime;
            try
            {
                Assert.That(Runtime.Explain("A").Phase, Is.EqualTo(ScenePhase.Starting));
                var audio = await App.AcquireAsync("Audio", SceneMode.Run, "independent");
                Assert.That(audio.Require<AudioSource>("Mixer").TryGet(out _), Is.True);
                Assert.That(start.IsCompleted, Is.False);
                await Native(UnityEngine.SceneManagement.SceneManager.UnloadSceneAsync(Loaded("A")));
                var error = await Throws<SceneOperationException>(start);
                Assert.That(error.InstanceId, Is.EqualTo(hold.InstanceId));
                Assert.That(hold.IsValid, Is.False);
                Assert.That(lifetime.IsCancellationRequested, Is.True);
            }
            finally { gate.TrySetResult(true); }
            await Runtime.WhenIdleAsync();
            Assert.That(notifications, Is.Zero);
            Absent("A", Paths.East);
            Absent("Terrain", Paths.Terrain);
            Assert.That(Count(Paths.Audio), Is.EqualTo(1));
        }

        [UnityTest]
        public IEnumerator OptionalGameObjectDestructionWithdrawsOnlyItsOwnExport() => Await(OptionalLoss());

        private async Task OptionalLoss()
        {
            var hold = await App.AcquireAsync("A", SceneMode.Hold, "pin");
            var run = await App.AcquireAsync("A", SceneMode.Run, "use door");
            var key = new SceneRef<GameObject>("A", "Door");
            int notices = 0;
            using var observer = App.Observe(key, _ => notices++, () => notices--);
            Assert.That(notices, Is.EqualTo(1));
            var handle = run.Require<GameObject>("Door");
            Assert.That(handle.TryGet(out var target), Is.True);
            Object.Destroy(target);
            await Task.Yield();
            await Task.Yield();
            Assert.That(notices, Is.Zero, "Loss should arrive even if nobody reads the destroyed object");
            Assert.That(handle.TryGet(out _), Is.False);
            Assert.That(run.Require<GameObject>("Root").TryGet(out _), Is.True);
            await run.DisposeAsync();
            var again = await App.AcquireAsync("A", SceneMode.Run, "return");
            Assert.That(App.TryResolve(key, out _), Is.False);
            Assert.That(again.IsValid && hold.IsValid, Is.True);
            Assert.That(notices, Is.Zero);
        }

        [UnityTest]
        public IEnumerator RequiredComponentBehindAnInterfaceInvalidatesDependentsOnDestroy() =>
            Await(RequiredLoss());

        private async Task RequiredLoss()
        {
            var a = await App.AcquireAsync("A", SceneMode.Run, "depends on terrain");
            var handle = Controller("A").Terrain;
            Assert.That(handle.TryGet(out var value), Is.True);
            Object.Destroy((Component)value);
            await Task.Yield();
            await Task.Yield();
            await Runtime.WhenIdleAsync();
            Assert.That(a.IsValid, Is.False);
            Assert.That(a.Loss.Path, Is.EqualTo(new SceneKey[] { "A", "Terrain" }));
            StringAssert.Contains("Service", a.Loss.InnerException.Message);
            Assert.That(handle.TryGet(out _), Is.False);
            Absent("A", Paths.East);
            Absent("Terrain", Paths.Terrain);
        }

        [UnityTest]
        public IEnumerator LosingAnEntryOrControllerReclaimsTheStillLoadedScene() => Await(BrokenScene());

        private async Task BrokenScene()
        {
            foreach (var mode in new[] { SceneMode.Hold, SceneMode.Run })
            {
                var a = await App.AcquireAsync("A", mode, "requires terrain");
                var terrain = Loaded("Terrain");
                var root = terrain.GetRootGameObjects().Single();
                if (mode == SceneMode.Hold) Object.Destroy(root);
                else Object.Destroy(root.GetComponent<FixtureController>());
                await Task.Yield();
                await Task.Yield();
                await Task.Yield();
                await Runtime.WhenIdleAsync();
                Assert.That(a.IsValid, Is.False, "Broken entry contract during " + mode);
                Assert.That(a.Loss.Path, Is.EqualTo(new SceneKey[] { "A", "Terrain" }));
                StringAssert.Contains("Terrain", a.Loss.InnerException.Message);
                Assert.That(terrain.isLoaded, Is.False);
                Absent("A", Paths.East);
                Absent("Terrain", Paths.Terrain);
            }
        }

        [UnityTest]
        public IEnumerator PlainEntryRunsWithoutControllerAndRejectsOutsideContentToggles() =>
            Await(PlainContent());

        private async Task PlainContent()
        {
            foreach (var mode in new[] { SceneMode.Run, SceneMode.Hold })
            {
                var lease = await App.AcquireAsync("Plain", mode, "entry only");
                var root = Loaded("Plain").GetRootGameObjects().Single();
                Assert.That(root.GetComponent<FixtureController>() == null, Is.True);
                var content = root.GetComponent<USceneGraph.Unity.SceneEntry>().ContentRoot;
                await Task.Yield();
                await Task.Yield();
                Assert.That(lease.IsValid, Is.True);
                Assert.That(content.activeSelf, Is.EqualTo(mode == SceneMode.Run));
                var handle = mode == SceneMode.Run ? lease.Require<GameObject>("Door") : default;
                Assert.That(handle.TryGet(out _), Is.EqualTo(mode == SceneMode.Run));

                content.SetActive(!content.activeSelf);
                await Task.Yield();
                await Task.Yield();
                await Runtime.WhenIdleAsync();
                Assert.That(lease.IsValid, Is.False, "Lost content state during " + mode);
                Assert.That(lease.Loss.InstanceId, Is.EqualTo(lease.InstanceId));
                Assert.That(handle.TryGet(out _), Is.False);
                Absent("Plain", Paths.Plain);
            }
        }

        [UnityTest]
        public IEnumerator AControllerCannotExportAnObjectFromAnotherScene() => Await(RejectExport());

        private async Task RejectExport()
        {
            var audio = await App.AcquireAsync("Audio", SceneMode.Run, "session");
            Assert.That(audio.Require<GameObject>("Door").TryGet(out var foreign), Is.True);
            await using var quest = await App.AcquireAsync("A", SceneMode.Hold, "quest");
            var controller = Controller("A");
            controller.Extra = foreign;
            var failure = await Throws<SceneOperationException>(App.AcquireAsync("A", SceneMode.Run, "bad export"));
            Assert.That(failure.InnerException, Is.TypeOf<ArgumentException>());
            await Runtime.WhenIdleAsync();
            Assert.That(controller.Steps, Is.Empty);
            controller.Extra = null;
            var a = await App.AcquireAsync("A", SceneMode.Run, "clean");
            Assert.That(a.IsValid && audio.IsValid, Is.True);
        }
    }
}
