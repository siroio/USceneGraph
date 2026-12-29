using USceneGraph.Navigation;

namespace USceneGraph.Core.Tests;

public sealed partial class NavigationTests
{
    private sealed class Router : IRouter
    {
        public int Index;
        public int Count;
        public bool Allows(ScreenDefinition from, ScreenDefinition to) => to.Id != "Party";
        public int BackIndex(IReadOnlyList<ScreenDefinition> history, int steps)
        {
            Assert.Throws<NotSupportedException>(() => ((IList<ScreenDefinition>)history).Clear());
            Count = history.Count;
            return Index;
        }
    }

    private sealed class Recipe(Func<NavigationIntent, TransitionRecipe> make) : ITransition
    {
        public TransitionRecipe Plan(NavigationIntent intent) => make(intent);
    }

    private sealed class Press : IBackKeyProvider
    {
        public bool Pending;
        public bool WasPressed()
        {
            bool pressed = Pending;
            Pending = false;
            return pressed;
        }
    }

    private sealed class Scores(Func<Route, int?> score) : IPreloadStrategy
    {
        public int? Priority(ScreenDefinition current, Route candidate, int depth) => score(candidate);
    }

    [Test]
    public async Task BackSkipsExcludedEntriesAndUsesOneGuardOneViewOneReply()
    {
        _map = new NavigationMap(RouterMode.Routes, _map.Screens, _map.Routes, [new(_battle, backTarget: false)]);
        var requests = new List<NavigationIntent>();
        await Configure(new NavigationOptions { Guard = i => { requests.Add(i); return NavigationStatus.Success; } });
        Ok(await _host.ResetAsync(_home, 1));
        var first = Active.Context;
        first.Save("item", 81);
        Ok(await _host.PushAsync(_party, 2));
        Ok(await _host.PushAsync(_battle, 3));
        Ok(await _host.PushAsync(_result, 4));
        requests.Clear();
        int before = _views.Count;
        Assert.Throws<ArgumentOutOfRangeException>(() => { _ = _host.BackAsync(0); });
        Assert.That((await _host.BackAsync(3)).Status, Is.EqualTo(NavigationStatus.Unhandled));
        var dialog = await _host.PresentAsync(_runtime.Root, _confirm, "ok");
        Ok(dialog.Change);
        Assert.That((await _host.BackAsync(2)).Status, Is.EqualTo(NavigationStatus.Blocked));
        Assert.That(dialog.Ticket!.Result.IsCompleted, Is.False);
        Ok(await dialog.Ticket.ResolveAsync(true));
        requests.Clear();
        Ok(await ((INavigation)_host).BackAsync(2, returnValue: 99));
        Assert.That(requests.Single().BackSteps, Is.EqualTo(2));
        Assert.That(requests.Single().To, Is.SameAs(_home));
        Assert.That(_views.Count, Is.EqualTo(before + 2)); // One modal, one final destination.
        Assert.That(Active.Context.EntryId, Is.EqualTo(first.EntryId));
        Assert.That(Active.Context.ReturnValue, Is.EqualTo(99));
        Assert.That(Active.Context.TryRestore<int>("item", out var value) && value == 81);
        Assert.That(_host.Inspect().Entries, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task BackFailureAndCancellationKeepTheOriginalHistoryAndConfirmation()
    {
        Ok(await _host.ResetAsync(_home, 1));
        Ok(await _host.PushAsync(_party, 2));
        var entered = await _host.PushAsync(_battle, 3);
        Ok(entered);
        var current = Active;
        var failed = TransitionRecipe.Sequential.After(TransitionStep.Open, (_, token) => Error(token));
        Assert.That((await _host.BackAsync(2, transition: new(failed))).Status, Is.EqualTo(NavigationStatus.Failed));
        using var source = new CancellationTokenSource();
        source.Cancel();
        Assert.That((await _host.BackAsync(2, source.Token)).Status, Is.EqualTo(NavigationStatus.Cancelled));
        Assert.That(_host.Inspect().Entries, Has.Count.EqualTo(3));
        Assert.That(Active, Is.SameAs(current));
        Ok(await _host.BackAsync(2, confirmation: entered.Stamp));
        Assert.That((await _host.BackAsync(confirmation: entered.Stamp)).Status, Is.EqualTo(NavigationStatus.Stale));
    }

    [Test]
    public async Task RouterCanChooseUnlinkedPagesButCannotInjectForeignOrModalEntries()
    {
        var router = new Router();
        await Configure(new NavigationOptions { Router = router });
        Ok(await _host.ResetAsync(_home, 0));
        Assert.That((await _host.PushAsync(_party, 1)).Status, Is.EqualTo(NavigationStatus.InvalidRoute));
        var foreign = new Screen<int>("Battle", (_, _) => throw new InvalidOperationException());
        Assert.That((await _host.PushAsync(foreign, 2)).Status, Is.EqualTo(NavigationStatus.InvalidRoute));
        Ok(await _host.PushAsync(_battle, 3));
        Ok(await _host.PushAsync(_result, 4));
        router.Index = 2;
        Assert.That((await _host.BackAsync()).Status, Is.EqualTo(NavigationStatus.InvalidRoute));
        router.Index = -1;
        Assert.That((await _host.BackAsync()).Status, Is.EqualTo(NavigationStatus.Unhandled));
        router.Index = 0;
        Ok(await _host.BackAsync());
        Assert.That(router.Count, Is.EqualTo(3));
        Assert.That(_host.Inspect().Entries.Single().Screen, Is.EqualTo("Home"));
    }

    [Test]
    public async Task OverridesAreLocalAndParallelHooksOnlyRunAtGroupBoundaries()
    {
        var fade = new Fade();
        var fallback = new Fade();
        await Configure(new NavigationOptions { CreateEffect = _ => fallback });
        Ok(await _host.ResetAsync(_home, 0, transition: TransitionRequest.Immediate));
        var first = Active;
        var recipe = new Recipe(i =>
        {
            Assert.That(i.To, Is.SameAs(_party));
            return TransitionRecipe.Parallel
                .Before(TransitionStep.Close, async (_, _) =>
                {
                    Assert.That(first.Visible);
                    Assert.That((await _host.BackAsync()).Status, Is.EqualTo(NavigationStatus.Busy));
                    fade.Calls.Add("before");
                })
                .After(TransitionStep.Open, (_, _) =>
                {
                    Assert.That(!first.Visible && _views.Last().Visible);
                    fade.Calls.Add("after");
                    return Task.CompletedTask;
                });
        });
        Ok(await _host.PushAsync(_party, 1, transition: new(recipe, fade)));
        Assert.That(fade.Calls, Is.EqualTo(new[] { "begin Party", "cover", "before", "after", "reveal", "finish" }));
        Assert.That(fallback.Calls, Is.Empty);
        Active.Close = Error;
        Ok(await _host.BackAsync(transition: TransitionRequest.Immediate));
        Assert.That(fallback.Calls, Is.Empty);
        Ok(await _host.PushAsync(_party, 2));
        Assert.That(fallback.Calls.Count, Is.EqualTo(4));
        Assert.Throws<ArgumentOutOfRangeException>(() => TransitionRecipe.Parallel.Before(TransitionStep.Release, (_, _) => Task.CompletedTask));
    }

    [Test]
    public async Task TimedOutUserStepReleasesWriterAndCannotCommitLate()
    {
        await Configure(new NavigationOptions { EffectTimeout = TimeSpan.FromMilliseconds(80) });
        Ok(await _host.ResetAsync(_home, 1));
        using var late = new Gate();
        var fade = new Fade();
        var token = CancellationToken.None;
        var recipe = TransitionRecipe.Sequential.After(TransitionStep.Load, (_, t) => { token = t; return late.Wait(); });
        var result = await _host.PushAsync(_party, 1, transition: new(recipe, fade));
        Assert.That(result.Status, Is.EqualTo(NavigationStatus.Timeout));
        Assert.That(fade.Calls.Last(), Is.EqualTo("finish"));
        Assert.That(token.IsCancellationRequested);
        Assert.That(_host.Inspect().Entries.Single().HasInput);
        Ok(await _host.PushAsync(_party, 2));
        var current = Active;
        late.Open();
        await Task.Yield();
        Assert.That(Active, Is.SameAs(current));
    }

    [Test]
    public async Task InputDuringTransitionIsConsumedWithoutBeingQueued()
    {
        var key = new Press();
        await Configure(new NavigationOptions { BackKeyProvider = key });
        Ok(await _host.ResetAsync(_home, 0));
        using var wait = new Gate();
        Active.Close = _ => wait.Wait();
        var push = _host.PushAsync(_party, 2);
        await wait.Entered;
        key.Pending = true;
        _host.Tick(.01f);
        wait.Open();
        Ok(await push);
        _host.Tick(.01f);
        Assert.That(_host.Inspect().Entries, Has.Count.EqualTo(2));
        key.Pending = true;
        _host.Tick(.01f);
        await _host.WhenIdleAsync();
        Assert.That(_host.Inspect().Entries.Single().Screen, Is.EqualTo("Home"));
    }

    [Test]
    public async Task RuntimePreloadPolicyRescoresWithinBudgetAndKeepsPinsIndependent()
    {
        _map = new NavigationMap([_home, _party, _battle], new(_home, _party, true), new(_home, _battle));
        await Configure(new NavigationOptions { Preloads = new ScenePreloadLimits(1, 1, 20) }, Priced());
        Ok(await _host.ResetAsync(_home, 0));
        Assert.That(_host.Inspect().Preloads, Is.EqualTo(new SceneKey[] { "A" }));
        var preferred = new Scores(r => r.To == _battle ? 10 : 0);
        Ok(await _host.SetPreloadStrategyAsync(preferred));
        Assert.That(_host.Inspect().Preloads, Is.EqualTo(new SceneKey[] { "B" }));
        var failure = await _host.SetPreloadStrategyAsync(new Scores(_ => throw new IOException()));
        Assert.That(failure.Status, Is.EqualTo(NavigationStatus.Failed));
        Ok(await _host.SetPreloadLimitsAsync(new ScenePreloadLimits(1, 1, 20)));
        Assert.That(_host.Inspect().Preloads, Is.EqualTo(new SceneKey[] { "B" }));
        await using (var pin = await _host.PreloadAsync(_battle))
        {
            Ok(await _host.SetPreloadStrategyAsync(new Scores(_ => null)));
            Assert.That(_host.Inspect().Preloads, Is.Empty);
            Assert.That(_runtime.Explain("B").Owners.Count, Is.EqualTo(1));
        }
        Assert.That(_runtime.Explain("B").Owners, Is.Empty);
        Ok(await _host.SetPreloadStrategyAsync(null));
        Assert.That(_host.Inspect().Preloads, Is.EqualTo(new SceneKey[] { "A" }));
    }

    [Test]
    public async Task DialogEffectsCannotConsumeAReplyUntilTheDismissalCommits()
    {
        Ok(await _host.ResetAsync(_home, 0));
        var page = Active;
        var modal = await _host.PresentAsync(_runtime.Root, _confirm, "ok");
        Ok(modal.Change);
        var ticket = modal.Ticket!;
        var dialog = Active;
        var failed = new Fade { Reveal = Error };
        Assert.That((await ticket.ResolveAsync(true, transition: new(TransitionRecipe.Cross, failed))).Status,
            Is.EqualTo(NavigationStatus.Failed));
        Assert.That(failed.Calls.Last(), Is.EqualTo("finish"));
        Assert.That(ticket.Result.IsCompleted, Is.False);
        Assert.That(Active, Is.SameAs(dialog));
        var fade = new Fade();
        var plan = TransitionRecipe.OutIn.Before(TransitionStep.Load, (_, t) => Error(t));
        Ok(await dialog.Context.AnswerAsync(true, transition: new(plan, fade)));
        Assert.That(Active, Is.SameAs(page));
        Assert.That((await ticket.Result).Value);
        Assert.That(fade.Calls, Is.EqualTo(new[] { "begin Home", "cover", "reveal", "finish" }));
        var second = await _host.PresentAsync(_runtime.Root, _confirm, "again");
        Active.Close = Error;
        Ok(await _host.BackAsync(transition: TransitionRequest.Immediate));
        Assert.That((await second.Ticket!.Result).End, Is.EqualTo(ModalEnd.Dismissed));
    }

    [Test]
    public async Task DeepTreeShortcutAndBackConstructOnlyTheTwoDestinations()
    {
        const int count = 4096;
        var screens = Enumerable.Range(0, count).Select(i =>
            new Screen<int>("Page" + i, (c, _) => Make(c), root: i == 0, defaultArguments: () => i)).ToArray();
        var routes = Enumerable.Range(1, count - 1).Select(i => new Route(screens[i - 1], screens[i]));
        _map = new NavigationMap(RouterMode.Tree, screens, routes, [new(screens[^1], shortcut: Shortcut.Global)]);
        await Configure(new NavigationOptions { HistoryCapacity = 16 });
        Ok(await _host.ResetAsync(screens[0], 1));
        var first = Active.Context.EntryId;
        Ok(await _host.PushAsync(screens[^1], count));
        Assert.That(_host.Inspect().Entries, Has.Count.EqualTo(count));
        Assert.That(_views, Has.Count.EqualTo(2));
        Ok(await _host.BackAsync(count - 1));
        Assert.That(Active.Context.EntryId, Is.EqualTo(first));
        Assert.That(_views, Has.Count.EqualTo(3));
        Assert.That(_host.Inspect().Entries, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task ASharedHoldReportsOnlyTheScreensWhichActuallyRequestedIt()
    {
        var extra = new Screen<int>("Hidden", (c, _) => Make(c), ["A"]);
        _map = new NavigationMap([_home, _party, _shop, extra], new(_home, _party, true, 3),
            new(_home, _shop, true, 4), new(_home, extra));
        await Configure(new NavigationOptions { Preloads = new ScenePreloadLimits(1, 1, 20) }, Priced());
        Ok(await _host.ResetAsync(_home, 0));
        await _runtime.WhenIdleAsync();
        var first = _host.Inspect();
        Assert.That(first.Preloads, Has.Count.EqualTo(1));
        Assert.That(first.PreloadReasons.Select(r => r.Screen), Is.EquivalentTo(new[] { "Party", "Shop" }));
        var id = _runtime.Explain("A").Owners.Single().ScopeId;
        Assert.That(first.PreloadReasons.All(r => r.ScopeId == id && r.Distance == 1 && !r.Consumed));
        Assert.That(first.PreloadReasons.Single(r => r.Screen == "Shop").Priority, Is.EqualTo(4));
        Ok(await _host.SetPreloadStrategyAsync(new Scores(r => r.To == extra ? 90 : null)));
        var current = _host.Inspect();
        Assert.That(current.PreloadStrategy, Is.EqualTo(nameof(Scores)));
        Assert.That(current.PreloadReasons.Single().Screen, Is.EqualTo("Hidden"));
        Assert.That(current.PreloadReasons.Single().ScopeId, Is.EqualTo(id));
        Assert.That(first.PreloadReasons, Has.Count.EqualTo(2), "previous snapshot stays immutable");
        Ok(await _host.SetPreloadStrategyAsync(null));
        Assert.That(_host.Inspect().PreloadReasons.Select(r => r.Screen), Is.EquivalentTo(new[] { "Party", "Shop" }));
        Assert.That(_loader.Count("A"), Is.EqualTo(1));
    }

    [Test]
    public async Task ModalOutInRetainsThePageAndInvokesCustomLoadAndOpenHooks()
    {
        Ok(await _host.ResetAsync(_home, 0));
        var first = Active;
        var calls = new List<string>();
        var plan = TransitionRecipe.OutIn
            .Before(TransitionStep.Load, (_, _) => { calls.Add("load"); return Task.CompletedTask; })
            .After(TransitionStep.Release, (_, t) => Error(t))
            .After(TransitionStep.Open, (_, _) => { calls.Add("opened"); return Task.CompletedTask; });

        var modal = await _host.PresentAsync(_runtime.Root, _confirm, "ok", transition: new(plan));
        Ok(modal.Change);
        Assert.That(calls, Is.EqualTo(new[] { "load", "opened" }));
        Ok(await modal.Ticket!.ResolveAsync(true));
        Assert.That(Active, Is.SameAs(first));
    }

    [Test]
    public async Task PreloadDiagnosticsIdentifyTheEdgeAndSeparateRetainedScenes()
    {
        _map = new NavigationMap([_home, _party, _battle], new(_home, _party, true, 5),
            new(_party, _battle, true, 10), new(_battle, _party));
        await Configure(new NavigationOptions { Preloads = new ScenePreloadLimits(2, 2, 100) }, Priced());
        Ok(await _host.ResetAsync(_home, 0));
        var first = _host.Inspect().PreloadReasons;
        Assert.That(first.Single(r => r.Screen == "Party").RequestedBy, Is.EqualTo("Home"));
        var next = first.Single(r => r.Screen == "Battle");
        Assert.That(next.RequestedBy, Is.EqualTo("Party"));
        Assert.That(next.Distance, Is.EqualTo(2));
        Ok(await _host.SetPreloadLimitsAsync(new ScenePreloadLimits(1, 2, 100)));
        var kept = _host.Inspect().PreloadReasons.Single(r => r.Screen == "Battle");
        Assert.That(kept.ScopeId, Is.EqualTo(next.ScopeId));
        Assert.That(kept.RequestedBy, Is.Null);
        Assert.That(kept.Priority, Is.Null);
    }
}
