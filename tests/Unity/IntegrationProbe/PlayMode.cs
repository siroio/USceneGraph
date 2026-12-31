using System;
using System.Collections;
using System.Threading;
using System.Threading.Tasks;
using Cysharp.Threading.Tasks;
using NUnit.Framework;
using R3;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using USceneGraph.Fixtures.Generated;
using VContainer;
using USceneGraph.Fixtures;
using USceneGraph.Navigation;
using USceneGraph.Unity;

namespace USceneGraph.IntegrationProbe
{
    public sealed class PlayMode
    {
        public sealed class Shared : IDisposable
        {
            internal int Disposals;
            public void Dispose() => Disposals++;
        }

        private sealed class Page : UniTaskNavigationView
        {
            internal bool Opened;
            protected override async UniTask OnOpenAsync(CancellationToken token)
            {
                await UniTask.NextFrame(cancellationToken: token);
                Opened = true;
            }
            public override void SetInput(bool enabled) { }
            public override void SetVisible(bool visible) { }
            public override void Detach() { }
        }

        private sealed class Life : UniTaskNavigationNode
        {
            internal int Loaded;
            protected override async UniTask OnLoadAsync(CancellationToken token)
            {
                await UniTask.Yield(cancellationToken: token);
                Loaded++;
            }
        }

        [UnityTest]
        public IEnumerator AdaptersUseRealPackages()
        {
            Assert.That(TestDesktop.IsolatedRun());
            var work = VerifyAsync();
            var deadline = Time.realtimeSinceStartupAsDouble + 25;
            while (!work.IsCompleted && Time.realtimeSinceStartupAsDouble < deadline) yield return null;
            Assert.That(work.IsCompleted, "Integration timed out");
            work.GetAwaiter().GetResult();
        }

        private static async Task VerifyAsync()
        {
#if UNITY_EDITOR
            var asset = UnityEditor.AssetDatabase.LoadAssetAtPath<NavigationCatalogAsset>(Paths.Navigation);
            await using (var generated = new UnitySceneHost(SceneBindings.CreateCatalog()))
            {
                var panelRoot = new VisualElement();
                var program = SceneBindings.StartNavigation(generated, asset, panelRoot);
                var navigator = generated.Navigation;
                var sessions = SessionValues.For(SceneBindings.Session_Lobby(program), 7);
                Assert.That((await navigator.ResetAsync(SceneBindings.Screen_Home(program), 0, sessions: sessions)).Succeeded);
                Assert.That(panelRoot.Q<Label>().text, Is.EqualTo("Home"));
                Assert.That((await navigator.PushAsync(SceneBindings.Nav_Home.Next.To_Party(program), 3)).Succeeded);
                Assert.That(panelRoot.Q<Label>().text, Is.EqualTo("Party"));
                Assert.That((await navigator.PushAsync(SceneBindings.Nav_Party.Next.To_Battle(program), 4)).Succeeded);
                Assert.That(panelRoot.Q<Label>().text, Is.EqualTo("Battle"));
                Assert.That((await navigator.BackAsync(2, transition: TransitionRequest.Immediate)).Succeeded);
                Assert.That(panelRoot.Q<Label>().text, Is.EqualTo("Home"));
                var response = await navigator.PresentAsync(generated.Root, SceneBindings.Dialog_Confirm(program),
                    new SceneBindings.Nav_Confirm.Parameter());
                Assert.That(response.Change.Succeeded);
                Assert.That((await response.Ticket.ResolveAsync(true)).Succeeded);
                Assert.That((await response.Ticket.Result).Value);
                Assert.That(program.Map.Screens.Count, Is.EqualTo(102));
                Assert.That((await navigator.PushAsync(SceneBindings.Nav_Home.Next.To_DailyTask(program), 7)).Succeeded);
                Assert.That(panelRoot.Q<Label>().text, Is.EqualTo("Task 7"));
                Assert.That((await navigator.BackAsync()).Succeeded);
                Assert.That((await navigator.PushAsync(SceneBindings.Nav_Home.Next.To_EventTask(program), 23)).Succeeded);
                Assert.That(panelRoot.Q<Label>().text, Is.EqualTo("Task 23"));
                Assert.That((await navigator.BackAsync()).Succeeded);
                var entry = SceneBindings.Nav_Home.Next.To_Flow001(program);
                for (int i = 1; i <= 96; i++)
                {
                    var page = i == 1 ? entry : program.Screen<int>("Flow" + i.ToString("D3"));
                    Assert.That((await navigator.PushAsync(page, i)).Succeeded);
                    Assert.That(panelRoot.childCount, Is.EqualTo(1));
                    Assert.That(panelRoot.Q<Label>().text, Is.EqualTo(page.Id));
                }
                Assert.That(navigator.Inspect().Entries.Count, Is.EqualTo(97));
                Assert.That((await navigator.BackAsync(96)).Succeeded);
                Assert.That(navigator.Inspect().Entries.Count, Is.EqualTo(1));
                Assert.That(panelRoot.Q<Label>().text, Is.EqualTo("Home"));
                await navigator.DisposeAsync();
                Assert.That(panelRoot.childCount, Is.Zero);
            }
            Debug.Log("USG-TEST Generated bootstrap, 100 automatic views and 2 assigned views, typed session, Back(2), Back(96) and reply passed");
#endif
            using var root = new ContainerBuilder().Build();
            await using var host = new UnitySceneHost(Paths.Catalog());
            var preload = await host.Root.HoldAsync("Plain", "Before navigation");
            Assert.That(host.Runtime.Explain("Plain").Phase, Is.EqualTo(ScenePhase.Held));
            var parent = new Session("Common", lifecycle: () => new NavigationContainer(root,
                (builder, _) => builder.Register<Shared>(Lifetime.Scoped)));
            Shared one = null, two = null;
            Page view = null;
            var first = new Screen<int>("Home", (c, _) =>
            {
                one = NavigationContainer.For(c).Resolve<Shared>();
                return view = new Page();
            }, scenes: new SceneKey[] { "Plain" }, root: true, session: parent);
            var life = new Life();
            var next = new Screen<int>("Next", (c, _) =>
            {
                two = NavigationContainer.For(c).Resolve<Shared>();
                return new Page();
            }, session: parent, lifecycle: () => life);
            IObjectResolver child = null;
            var third = new Screen<int>("Child", (c, _) =>
            {
                child = NavigationContainer.For(c);
                Assert.That(child.Resolve<NodeContext>().Id, Is.EqualTo("Child"));
                Assert.That(((IScopedObjectResolver)child).Parent.Resolve<NodeContext>().Id, Is.EqualTo("Common"));
                return new Page();
            }, session: parent, lifecycle: () => new NavigationContainer(root));
            var panel = new VisualElement();
            var confirm = new Dialog<SceneBindings.Nav_Confirm.Parameter, bool>("Confirm",
                (context, args) => SceneBindings.Nav_Confirm.CreateView(context, args, panel));
            var map = new NavigationMap(RouterMode.Stack, new ScreenDefinition[] { first, next, third, confirm }, Array.Empty<Route>());
            var nav = host.StartNavigation(map);
            int events = 0, phases = 0;
            using var transitions = nav.Transitions().Subscribe(_ => events++);
            using var nodes = nav.NodeEvents().Subscribe(_ => phases++);
            Assert.That((await nav.ResetAsync(first, 0).AsUniTask()).Succeeded);
            Assert.That(view.Opened);
            var opened = host.Runtime.Explain("Plain");
            Assert.That(opened.InstanceId, Is.EqualTo(preload.InstanceId));
            Assert.That(opened.Phase, Is.EqualTo(ScenePhase.Active));
            Assert.That(opened.Owners.Count, Is.EqualTo(2));
            Assert.That((await nav.PushAsync(next, 1)).Succeeded);
            Assert.That(two, Is.SameAs(one));
            Assert.That(one.Disposals, Is.Zero);
            Assert.That(life.Loaded, Is.EqualTo(1));
            Assert.That((await nav.PushAsync(third, 2)).Succeeded);
            Assert.That(child, Is.Not.Null);
            Assert.That(events, Is.EqualTo(6));
            Assert.That(phases, Is.GreaterThan(10));
            transitions.Dispose();
            var modal = await nav.PresentAsync(host.Root, confirm, new SceneBindings.Nav_Confirm.Parameter());
            Assert.That(modal.Change.Succeeded);
            Assert.That(panel.Q<Label>().text, Is.EqualTo("Confirm"));
            Assert.That((await modal.Ticket.ResolveAsync(true)).Succeeded);
            Assert.That(panel.childCount, Is.Zero);
            Debug.Log("USG-TEST Compiled generated Confirm view, displayed and detached");
            await nav.DisposeAsync();
            Assert.That(events, Is.EqualTo(6));
            Assert.That(one.Disposals, Is.EqualTo(1));
            var held = host.Runtime.Explain("Plain");
            Assert.That(held.InstanceId, Is.EqualTo(preload.InstanceId));
            Assert.That(held.Phase, Is.EqualTo(ScenePhase.Held));
            Assert.That(held.Owners.Count, Is.EqualTo(1));
            await preload.DisposeAsync();
            Assert.That(host.Runtime.Explain("Plain").Phase, Is.EqualTo(ScenePhase.Absent));
            Debug.Log("USG-TEST Integration scene Held -> Active -> Held -> Absent passed");
            Debug.Log("USG-TEST UniTask hooks, R3 subscriptions, VContainer child and shared scope passed");
        }
    }
}
