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
using USceneGraph.Unity;
using ThreadPriority = UnityEngine.ThreadPriority;

namespace USceneGraph.Tests
{
    public sealed partial class AdditiveTests
    {
        private sealed class LiveData : ScreenResource
        {
            internal int Loaded, Released;
            public override async Task LoadAsync(CancellationToken lifetime)
            {
                Loaded++;
                await Awaitable.NextFrameAsync(lifetime);
            }
            public override ValueTask DisposeAsync()
            {
                Released++;
                return default;
            }
        }

        private sealed class TickNode : NavigationNode
        {
            internal int Frames;
            public override void Update(float deltaTime) => Frames++;
        }

        [UnityTest]
        public IEnumerator TreePreloadAndOutInUseRealAdditiveSceneLifetimes() => Await(RunTreeAsync());

        private async Task RunTreeAsync()
        {
            await _host.DisposeAsync();
            _host = new UnitySceneHost(USceneGraph.Fixtures.Generated.SceneBindings.CreateCatalog());
            var root = new VisualElement();
            var data = new LiveData();
            var tick = new TickNode();
            var session = new Session("Lobby", new SceneKey[] { "Audio" }, lifecycle: () => tick);
            var home = new Screen<int>("Home", (c, _) => new FailingView(c, root), root: true, session: session);
            bool adopted = false;
            var party = new Screen<int>("Party", (c, _) =>
            {
                adopted = c.Resource == data;
                return new FailingView(c, root);
            }, new SceneKey[] { "A" }, session: session, preparation: new ScreenPreparation(1, () => data));
            var battle = new Screen<int>("Battle", (c, _) => new FailingView(c, root), new SceneKey[] { "B" });
            var map = new NavigationMap(RouterMode.Tree, new ScreenDefinition[] { home, party, battle },
                new[] { new Route(home, party, true, order: TransitionOrder.Cross),
                    new Route(party, battle, order: TransitionOrder.OutIn) });
            var nav = _host.StartNavigation(map, new NavigationOptions
            {
                MaxResidentMiB = 33, Preloads = new ScenePreloadLimits(1, 3, 25), CreateEffect = _ => new ToolkitFade(root, Color.black, 0.01f)
            });
            Assert.That((await nav.ResetAsync(home, 0)).Succeeded);
            var audio = Runtime.Explain("Audio").InstanceId;
            await Runtime.WhenIdleAsync();
            Assert.That(Runtime.Explain("A").Phase, Is.EqualTo(ScenePhase.Held));
            Assert.That((await nav.PushAsync(party, 1)).Succeeded);
            Assert.That(adopted && data.Loaded == 1);
            Assert.That(Runtime.Explain("Audio").InstanceId, Is.EqualTo(audio));
            await Awaitable.NextFrameAsync();
            await Awaitable.NextFrameAsync();
            Assert.That(tick.Frames, Is.GreaterThan(0));
            Assert.That((await nav.PushAsync(battle, 2)).Succeeded);
            Assert.That(data.Released, Is.EqualTo(1));
            Assert.That(Runtime.Explain("A").Phase, Is.EqualTo(ScenePhase.Absent));
            Assert.That(Runtime.Explain("Audio").Phase, Is.EqualTo(ScenePhase.Absent));
            Assert.That(Runtime.Explain("B").Phase, Is.EqualTo(ScenePhase.Active));
            Assert.That(nav.Inspect().Entries.Single(e => e.HasInput).Screen, Is.EqualTo("Battle"));
            Assert.That(root.Q("navigation-cover"), Is.Null);
            await nav.DisposeAsync();
            Assert.That(root.childCount, Is.Zero);
            Debug.Log("USG-TEST Tree and Cross shared Audio, OutIn released East and screen data exactly once");
        }

        [UnityTest]
        public IEnumerator AdjacentReturnPreservesTheUnitySceneInstance() => Await(AdjacentAsync());

        private async Task AdjacentAsync()
        {
            await _host.DisposeAsync();
            _host = new UnitySceneHost(USceneGraph.Fixtures.Generated.SceneBindings.CreateCatalog());
            var root = new VisualElement();
            var home = new Screen<int>("Home", (c, _) => new FailingView(c, root), root: true);
            var party = new Screen<int>("Party", (c, _) => new FailingView(c, root), new SceneKey[] { "A" });
            var detail = new Screen<int>("Details", (c, _) => new FailingView(c, root));
            var map = new NavigationMap(new ScreenDefinition[] { home, party, detail },
                new Route(home, party, true), new Route(party, detail), new Route(detail, party));
            var nav = _host.StartNavigation(map, new NavigationOptions
            {
                Order = TransitionOrder.Cross, MaxResidentMiB = 24,
                UnpreloadAdjacentDepth = 1, Preloads = new ScenePreloadLimits(1, 1, 24)
            });
            Assert.That((await nav.ResetAsync(home, 0)).Succeeded);
            await Runtime.WhenIdleAsync();
            var id = Runtime.Explain("A").InstanceId;
            Assert.That(_host.TryGetScene(id, out var east));
            Assert.That((await nav.PushAsync(party, 0)).Succeeded);
            for (int i = 0; i < 10; i++)
            {
                Assert.That((await nav.PushAsync(detail, i)).Succeeded);
                await Runtime.WhenIdleAsync();
                Assert.That(Runtime.Explain("A").Phase, Is.EqualTo(ScenePhase.Held));
                Assert.That((await nav.BackAsync()).Succeeded);
                Assert.That(Runtime.Explain("A").InstanceId, Is.EqualTo(id));
                Assert.That(_host.TryGetScene(id, out var returned) && returned == east);
                Assert.That(Count(Paths.East), Is.EqualTo(1));
            }
            Assert.That((await nav.SetPreloadLimitsAsync(ScenePreloadLimits.Disabled)).Succeeded);
            Assert.That((await nav.PushAsync(detail, 1)).Succeeded);
            await Runtime.WhenIdleAsync();
            Assert.That(Count(Paths.East), Is.Zero);
            Debug.Log("USG-TEST 10 returns reused one Additive instance and changing the budget released East");
        }

        [Test]
        public void ForegroundPriorityWinsAcrossHostsAndRestoresThePreviousValue()
        {
            var previous = Application.backgroundLoadingPriority;
            var asset = ScriptableObject.CreateInstance<NavigationCatalogAsset>();
            try
            {
                asset.manageLoadingPriority = true;
                var enter = asset.Options().BeginLoading;
                using (enter(NavigationLoad.Speculative))
                {
                    Assert.That(Application.backgroundLoadingPriority, Is.EqualTo(ThreadPriority.BelowNormal));
                    using (enter(NavigationLoad.Foreground))
                    using (enter(NavigationLoad.Speculative))
                        Assert.That(Application.backgroundLoadingPriority, Is.EqualTo(ThreadPriority.High));
                    Assert.That(Application.backgroundLoadingPriority, Is.EqualTo(ThreadPriority.BelowNormal));
                }
                Assert.That(Application.backgroundLoadingPriority, Is.EqualTo(previous));
            }
            finally { Application.backgroundLoadingPriority = previous; Object.Destroy(asset); }
        }
    }
}
