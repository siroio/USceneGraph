using System.Collections;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using USceneGraph.Navigation;
using USceneGraph.Fixtures;
using USceneGraph.Streaming;
using USceneGraph.Unity;

namespace USceneGraph.Tests
{
    public sealed partial class AdditiveTests
    {
        [UnityTest]
        public IEnumerator ModalAndTravelShareAdditiveScenes() => Await(JourneySmoke.RunAsync(_host, 4));

        [UnityTest]
        public IEnumerator ObserverSamplesTransformAndDisabledObserverLetsGo() => Await(CheckObservers());

        private async Task CheckObservers()
        {
            var player = new GameObject("Observer");
            var map = ScriptableObject.CreateInstance<WorldMapAsset>();
            try
            {
                map.areas = new[]
                {
                    new WorldMapAsset.Area { key = "A", bounds = new Rect(0, 0, 100, 100) },
                    new WorldMapAsset.Area { key = "B", bounds = new Rect(-100, 0, 100, 100) }
                };
                map.enterRadius = 1;
                map.exitRadius = 3;
                map.exitGraceSeconds = 30;
                var east = new Vector3(40, 3, 5);
                var west = new Vector3(-40, 8, 5);
                player.transform.position = east;
                var observers = player.AddComponent<WorldObservers>();
                observers.Configure(map, player.transform);
                var stream = observers.Bind(_host);
                await observers.SampleAsync();
                Assert.That(stream.IsAreaReady(WorldMapAsset.Point(east)));
                var denied = await observers.TransferAsync(0, west, 2, (_, _) => Task.FromResult(false));
                Assert.That(denied.Status, Is.EqualTo(TransferStatus.NotReady));
                Assert.That(player.transform.position, Is.EqualTo(east));
                Assert.That((await observers.TransferAsync(0, west, 2)).Arrived);
                Assert.That(player.transform.position, Is.EqualTo(west));
                Assert.That(stream.IsAreaReady(WorldMapAsset.Point(west)));
                observers.enabled = false;
                await stream.WhenIdleAsync();
                Assert.That(stream.Inspect().Areas, Is.Empty);
                await observers.UnbindAsync();
                Assert.That(_host.World, Is.Null);
            }
            finally
            {
                Object.Destroy(player);
                Object.Destroy(map);
            }
        }

        [UnityTest]
        public IEnumerator NativeCancelRespectsTheControlThenModalThenPage() => Await(CheckCancel());

        private async Task CheckCancel()
        {
            var go = new GameObject("Navigation input");
            go.SetActive(false);
            var settings = ScriptableObject.CreateInstance<PanelSettings>();
            var theme = ScriptableObject.CreateInstance<ThemeStyleSheet>();
            try
            {
                settings.themeStyleSheet = theme;
                var document = go.AddComponent<UIDocument>();
                document.panelSettings = settings;
                go.SetActive(true);
                await Awaitable.NextFrameAsync();
                var panel = document.rootVisualElement;
                var root = new VisualElement();
                panel.Add(root);
                var home = new Screen<int>("Home", (c, _) => new ToolkitScreen(c, root, new Label("Home")), root: true);
                var party = new Screen<int>("Party", (c, _) => new ToolkitScreen(c, root, new Label("Party")));
                var dialog = new Dialog<int, bool>("Modal", (c, _) => new ToolkitScreen(c, root, new Label("Modal")));
                var map = new NavigationMap(new ScreenDefinition[] { home, party, dialog }, new Route(home, party));
                var nav = _host.StartNavigation(map, backRoot: root);
                Assert.That((await nav.ResetAsync(home, 0)).Succeeded);
                Assert.That((await nav.PushAsync(party, 1)).Succeeded);
                int bubbled = 0;
                panel.RegisterCallback<NavigationCancelEvent>(_ => bubbled++);
                void Send(VisualElement target)
                {
                    using var cancel = NavigationCancelEvent.GetPooled();
                    cancel.target = target;
                    target.SendEvent(cancel);
                }
                var control = root[0];
                void Consume(NavigationCancelEvent evt) => evt.StopPropagation();
                control.RegisterCallback<NavigationCancelEvent>(Consume);
                Send(control);
                await nav.WhenIdleAsync();
                Assert.That(nav.Inspect().Entries.Count, Is.EqualTo(2));
                control.UnregisterCallback<NavigationCancelEvent>(Consume);
                var presented = await nav.PresentAsync(_host.Runtime.Root, dialog, 1);
                Assert.That(presented.Change.Succeeded);
                Send(root[1]);
                await nav.WhenIdleAsync();
                Assert.That(presented.Ticket.Result.IsCompleted);
                Assert.That((await presented.Ticket.Result).End, Is.EqualTo(ModalEnd.Dismissed));
                Assert.That(root.Q<Label>().text, Is.EqualTo("Party"));
                Send(root[0]);
                await nav.WhenIdleAsync();
                Assert.That(root.Q<Label>().text, Is.EqualTo("Home"));
                Assert.That(bubbled, Is.Zero);
                Send(root[0]);
                Assert.That(bubbled, Is.EqualTo(1), "unhandled root cancel");
                await nav.DisposeAsync();
                await Awaitable.NextFrameAsync();
                Send(root);
                Assert.That(bubbled, Is.EqualTo(2), "previous host disconnected");
                Debug.Log("USG-TEST UI Toolkit cancel consumed by control, dialog, page, then bubbled at root and after shutdown");
            }
            finally
            {
                Object.Destroy(go);
                Object.Destroy(settings);
                Object.Destroy(theme);
            }
        }

        [UnityTest, Category("TargetNavigation")]
        public IEnumerator GeneratedNavigationOnTarget()
        {
            var sample = Resources.Load<PlayerGraph>("USceneGraphPlayerProbe");
            Assert.That(sample && sample.catalog);
            yield return Await(sample.VerifyAsync());
            Debug.Log($"USG-TEST Target navigation passed platform={Application.platform} graphics={SystemInfo.graphicsDeviceType}");
        }
    }
}
