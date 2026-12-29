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
            using var root = new ContainerBuilder().Build();
            await using var host = new UnitySceneHost(Paths.Catalog());
            var parent = new Session("Common", lifecycle: () => new NavigationContainer(root,
                (builder, _) => builder.Register<Shared>(Lifetime.Scoped)));
            Shared one = null, two = null;
            Page view = null;
            var first = new Screen<int>("Home", (c, _) =>
            {
                one = NavigationContainer.For(c).Resolve<Shared>();
                return view = new Page();
            }, root: true, session: parent);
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
            Assert.That((await nav.PushAsync(next, 1)).Succeeded);
            Assert.That(two, Is.SameAs(one));
            Assert.That(one.Disposals, Is.Zero);
            Assert.That(life.Loaded, Is.EqualTo(1));
            Assert.That((await nav.PushAsync(third, 2)).Succeeded);
            Assert.That(child, Is.Not.Null);
            Assert.That(events, Is.EqualTo(6));
            Assert.That(phases, Is.GreaterThan(10));
            transitions.Dispose();
            var modal = await nav.PresentAsync(host.Runtime.Root, confirm, new SceneBindings.Nav_Confirm.Parameter());
            Assert.That(modal.Change.Succeeded);
            Assert.That(panel.Q<Label>().text, Is.EqualTo("Confirm"));
            Assert.That((await modal.Ticket.ResolveAsync(true)).Succeeded);
            Assert.That(panel.childCount, Is.Zero);
            Debug.Log("USG-TEST Compiled generated Confirm view, displayed and detached");
            await nav.DisposeAsync();
            Assert.That(events, Is.EqualTo(6));
            Assert.That(one.Disposals, Is.EqualTo(1));
            Debug.Log("USG-TEST UniTask hooks, R3 subscriptions, VContainer child and shared scope passed");
        }
    }
}
