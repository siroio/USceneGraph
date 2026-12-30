using USceneGraph.Navigation;

namespace USceneGraph.Core.Tests;

public sealed partial class NavigationTests
{
    private sealed class Asset : ScreenResource
    {
        public Func<CancellationToken, Task>? Loading;
        public CancellationToken Lifetime;
        public int Loads, Releases;
        public override async Task LoadAsync(CancellationToken token)
        {
            Lifetime = token;
            Loads++;
            if (Loading != null) await Loading(token);
        }
        public override ValueTask DisposeAsync()
        {
            Releases++;
            return default;
        }
    }

    private Screen<int> WarmPage(string name, Func<Asset> make, int size = 2, string? scene = null) =>
        new(name, (c, _) => Make(c), scene == null ? null : [scene],
            preparation: new ScreenPreparation(size, make));

    [Test]
    public async Task PendingAutomaticLoadIsAdoptedAndHeldThroughCloseThenDropped()
    {
        using var gate = new Gate();
        var data = new Asset { Loading = _ => gate.Wait() };
        var hub = WarmPage("Hub", () => data);
        _map = new NavigationMap([_home, hub, _battle], new(_home, hub, true), new(hub, _battle));
        await Configure(new NavigationOptions { Preloads = new ScenePreloadLimits(1, 2, 4), Order = TransitionOrder.Cross });
        Ok(await _host.ResetAsync(_home, 0));
        await gate.Entered;
        Assert.That(_host.Inspect().Resources.Single().State, Is.EqualTo(ScreenResourceState.Loading));
        var push = _host.PushAsync(hub, 1);
        Assert.That(push.IsCompleted, Is.False);
        gate.Open();
        Ok(await push);
        Assert.That(Active.Context.Resource, Is.SameAs(data));
        Assert.That(data.Loads, Is.EqualTo(1));
        Assert.That(_host.Inspect().Resources.Single().State, Is.EqualTo(ScreenResourceState.Consumed));
        using var close = new Gate();
        Active.Close = _ => close.Wait();
        var leave = _host.PushAsync(_battle, 1);
        await close.Entered;
        Assert.That(data.Releases, Is.Zero);
        close.Open();
        Ok(await leave);
        Assert.That(data.Lifetime.IsCancellationRequested);
        Assert.That(data.Releases, Is.EqualTo(1));
        Assert.That(_host.Inspect().Resources, Is.Empty);
    }

    [Test]
    public async Task UnconsumedCanStayFarAwayConsumedUsesShortestForwardDistanceIgnoringShortcuts()
    {
        var assets = new List<Asset>();
        var hub = WarmPage("Hub", () => { var a = new Asset(); assets.Add(a); return a; });
        var finish = new Screen<int>("End", (c, _) => Make(c));
        _map = new NavigationMap(RouterMode.Tree, [_home, hub, _party, _battle, finish],
            [new(_home, hub, true), new(_home, _party), new(_party, _battle), new(_battle, hub),
             new(hub, _battle), new(_battle, finish)],
            [new(hub, parent: _home, shortcut: Shortcut.Global), new(_battle, parent: _party)]);
        await Configure(new NavigationOptions { Preloads = new ScenePreloadLimits(1, 2, 6), UnpreloadAdjacentDepth = 1 });
        Ok(await _host.ResetAsync(_home, 0));
        Ok(await _host.PushAsync(_party, 0));
        Assert.That(_host.Inspect().Resources.Single().Distance, Is.EqualTo(2));
        Ok(await _host.PushAsync(hub, 0));
        Ok(await _host.PushAsync(_battle, 0));
        Assert.That(_host.Inspect().Resources.Single().Distance, Is.EqualTo(1));
        Ok(await _host.PushAsync(hub, 1));
        Assert.That(assets, Has.Count.EqualTo(1));
        Ok(await _host.PushAsync(_battle, 0));
        Ok(await _host.PushAsync(finish, 0));
        Assert.That(assets[0].Releases, Is.EqualTo(1));
        Assert.That(_host.Inspect().Resources, Is.Empty);
    }

    [Test]
    public async Task IdleInspectionTracksExternalScenesPinsAndNavigationWithoutHistory()
    {
        var target = WarmPage("Manual", () => new Asset());
        _map = new NavigationMap([_home, target], new Route(_home, target));
        await Configure(new NavigationOptions { HistoryCapacity = 0 });
        var empty = _host.Inspect();
        Assert.That(_host.Inspect(), Is.SameAs(empty));
        Assert.That(empty.ResidentMiB, Is.Zero);
        await using (var external = await _runtime.Root.AcquireAsync("B", SceneMode.Hold, "world"))
            Assert.That(_host.Inspect().ResidentMiB, Is.EqualTo(long.MaxValue));
        Assert.That(_host.Inspect().ResidentMiB, Is.Zero);

        Ok(await _host.ResetAsync(_home, 0));
        var initial = _host.Inspect();
        Assert.That(initial.Entries.Single().HasInput, Is.True);
        Assert.That(initial.History, Is.Empty);
        Assert.That(initial.Entries.Single().Scenes, Is.Not.InstanceOf<SceneKey[]>());
        await using var first = await _host.PreloadAsync(target);
        var pinned = _host.Inspect();
        Assert.That(_host.Inspect(), Is.SameAs(pinned));
        await using (var second = await _host.PreloadAsync(target))
            Assert.That(_host.Inspect().Resources.Single().Pins, Is.EqualTo(2));
        Assert.That(_host.Inspect().Resources.Single().Pins, Is.EqualTo(1));
        Assert.That(initial.Resources, Is.Empty);
        Assert.That(pinned.Resources.Single().Pins, Is.EqualTo(1));

        Ok(await _host.PushAsync(target, 1));
        Assert.That(_host.Inspect().Entries, Has.Count.EqualTo(2));
        Assert.That(_host.Inspect().Resources.Single().State, Is.EqualTo(ScreenResourceState.Consumed));
        Assert.That(initial.Entries, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task ExplicitPinsShareDataAndHoldScenesUntilLastDisposeOrShutdown()
    {
        var data = new Asset();
        var target = WarmPage("Manual", () => data, scene: "B");
        _map = new NavigationMap([_home, target], new Route(_home, target));
        await Configure(new NavigationOptions());
        var one = await _host.PreloadAsync(target);
        var two = await _host.PreloadAsync(target);
        Assert.That(_host.Inspect().Resources.Single().Pins, Is.EqualTo(2));
        Assert.That(_runtime.Explain("B").Phase, Is.EqualTo(ScenePhase.Held));
        await one.DisposeAsync();
        await one.DisposeAsync();
        Ok(await _host.ResetAsync(_home, 0));
        Ok(await _host.SetPreloadLimitsAsync(ScenePreloadLimits.Disabled));
        Assert.That(data.Loads, Is.EqualTo(1));
        Assert.That(data.Releases, Is.Zero);
        await _host.DisposeAsync();
        Assert.That(two.IsValid, Is.False);
        Assert.That(data.Releases, Is.EqualTo(1));
        Assert.That(_runtime.Explain("B").Phase, Is.EqualTo(ScenePhase.Absent));
        await two.DisposeAsync();
        Assert.That(data.Releases, Is.EqualTo(1));
    }

    [Test]
    public async Task FailedPreloadDoesNotPoisonRetryAndCancelledDemandDoesNotCancelAnIndependentPin()
    {
        using var gate = new Gate();
        var bad = new Asset { Loading = Error };
        var good = new Asset { Loading = _ => gate.Wait() };
        int made = 0;
        var target = WarmPage("Quest", () => ++made == 1 ? bad : good);
        _map = new NavigationMap([_home, target], new Route(_home, target, true));
        await Configure(new NavigationOptions { Preloads = new ScenePreloadLimits(1, 1, 3) });
        Ok(await _host.ResetAsync(_home, 0));
        Assert.That(_host.Inspect().Resources.Single().State, Is.EqualTo(ScreenResourceState.Failed));
        var pin = _host.PreloadAsync(target);
        await gate.Entered;
        using var stop = new CancellationTokenSource();
        var push = _host.PushAsync(target, 0, stop.Token);
        stop.Cancel();
        Assert.That((await push.WaitAsync(TimeSpan.FromSeconds(2))).Status, Is.EqualTo(NavigationStatus.Cancelled));
        Assert.That(good.Lifetime.IsCancellationRequested, Is.False);
        gate.Open();
        await using var held = await pin;
        Ok(await _host.PushAsync(target, 0));
        Assert.That(made, Is.EqualTo(2));
        Assert.That(bad.Releases, Is.EqualTo(1));
        Assert.That(Active.Context.Resource, Is.SameAs(good));
    }

    [Test]
    public async Task DataAndSceneSizesShareOneBudgetNoUnboundedAutomaticFanout()
    {
        var a = WarmPage("A", () => new Asset(), 5);
        var b = WarmPage("B", () => new Asset(), 3);
        _map = new NavigationMap([_home, a, b], new(_home, b, true), new(_home, a, true, 99));
        await Configure(new NavigationOptions { MaxResidentMiB = 7, Preloads = new ScenePreloadLimits(1, 2, 5) }, Priced());
        Ok(await _host.ResetAsync(_home, 0));
        Assert.That(_host.Inspect().Resources.Single().Screen, Is.EqualTo("A"));
        Ok(await _host.PushAsync(a, 1));
        Assert.That(_host.Inspect().ResidentMiB, Is.EqualTo(5));
        await _host.SetPreloadLimitsAsync(ScenePreloadLimits.Disabled);
        Assert.That(Active.Context.Resource, Is.Not.Null);
    }

    [Test]
    public async Task LostExplicitSceneInvalidatesPinAndRetiresPreparation()
    {
        var data = new Asset();
        var target = WarmPage("Manual", () => data, scene: "B");
        _map = new NavigationMap([_home, target], new Route(_home, target));
        await Configure(new NavigationOptions());
        var pin = await _host.PreloadAsync(target);
        await _runtime.ReportUnloadedAsync(_runtime.Explain("B").InstanceId);
        await _runtime.WhenIdleAsync();
        Assert.That(pin.IsValid, Is.False);
        await pin.DisposeAsync();
        Assert.That(data.Releases, Is.EqualTo(1));
    }

    [TestCase(0, ScenePhase.Absent, 2)]
    [TestCase(1, ScenePhase.Held, 1)]
    public async Task AdjacentConsumedSceneTransfersToHoldWithoutPhysicalReload(int depth, ScenePhase afterLeave, int loads)
    {
        var next = new Screen<int>("Details", (c, _) => Make(c));
        _map = new NavigationMap([_home, _party, next], new(_home, _party, true), new(_party, next), new(next, _party));
        await Configure(new NavigationOptions
        {
            Order = TransitionOrder.Cross, Preloads = new ScenePreloadLimits(1, 1, 9), UnpreloadAdjacentDepth = depth
        }, Priced());
        Ok(await _host.ResetAsync(_home, 0));
        await _runtime.WhenIdleAsync();
        Ok(await _host.PushAsync(_party, 1));
        var first = _runtime.Explain("A").InstanceId;
        Ok(await _host.PushAsync(next, 2));
        await _runtime.WhenIdleAsync();
        Assert.That(_runtime.Explain("A").Phase, Is.EqualTo(afterLeave));
        if (depth > 0) Assert.That(_runtime.Explain("A").InstanceId, Is.EqualTo(first));
        Ok(await _host.BackAsync());
        Assert.That(_loader.Count("A"), Is.EqualTo(loads));
        Ok(await _host.SetPreloadLimitsAsync(ScenePreloadLimits.Disabled));
        Ok(await _host.PushAsync(next, 3));
        Assert.That(_runtime.Explain("A").Phase, Is.EqualTo(ScenePhase.Absent));
    }

    [Test]
    public async Task UnusedSceneSurvivesReachableDetourButNotShortcutOnlyRoute()
    {
        var middle = new Screen<int>("Middle", (c, _) => Make(c));
        var far = new Screen<int>("Far", (c, _) => Make(c));
        var end = new Screen<int>("End", (c, _) => Make(c));
        _map = new NavigationMap(RouterMode.Tree, [_home, _party, middle, far, end],
            [new(_home, _party, true), new(_home, middle), new(middle, far), new(far, _party), new(middle, end)],
            [new(_party, parent: _home, shortcut: Shortcut.Global)]);
        await Configure(new NavigationOptions { Preloads = new ScenePreloadLimits(1, 1, 9) }, Priced());
        Ok(await _host.ResetAsync(_home, 0));
        await _runtime.WhenIdleAsync();
        Ok(await _host.PushAsync(middle, 0));
        Assert.That(_runtime.Explain("A").Phase, Is.EqualTo(ScenePhase.Held));
        Ok(await _host.PushAsync(end, 0));
        Assert.That(_runtime.Explain("A").Phase, Is.EqualTo(ScenePhase.Absent));
    }

    [Test]
    public async Task AResourceCycleReportsThePathImmediatelyWithoutHoldingTheWriterOrLeases()
    {
        var a = new Asset();
        var b = new Asset();
        var one = WarmPage("One", () => a);
        var two = WarmPage("Two", () => b);
        a.Loading = async token => { await using var nested = await _host.PreloadAsync(two, token); };
        b.Loading = async token => { await using var nested = await _host.PreloadAsync(one, token); };
        _map = new NavigationMap([_home, one, two], new(_home, one), new(_home, two));
        await Configure(new NavigationOptions { EffectTimeout = TimeSpan.FromSeconds(10) });
        Ok(await _host.ResetAsync(_home, 0));
        var result = await _host.PushAsync(one, 1).WaitAsync(TimeSpan.FromSeconds(2));
        Assert.That(result.Status, Is.EqualTo(NavigationStatus.Failed));
        Assert.That(result.Error, Is.TypeOf<SceneWaitCycleException>());
        var cycle = (SceneWaitCycleException)result.Error!;
        Assert.That(cycle.Code, Is.EqualTo("USG008"));
        Assert.That(cycle.Path, Is.EqualTo(new[] { "Prepare/Two", "Prepare/One", "Prepare/Two" }));
        Assert.That(_host.Inspect().Entries.Single().Screen, Is.EqualTo("Home"));
        Assert.That(a.Releases + b.Releases, Is.EqualTo(2));
        a.Loading = null;
        b.Loading = null;
        Ok(await _host.PushAsync(two, 1));
    }

    [Test]
    public async Task CancellationUnblocksNavigationEvenWhenADataLoaderIgnoresItsToken()
    {
        using var gate = new Gate();
        using var stop = new CancellationTokenSource();
        var data = new Asset { Loading = _ => gate.Wait() };
        var page = WarmPage("Slow", () => data);
        _map = new NavigationMap([_home, page, _party], new(_home, page), new(_home, _party));
        await Configure(new NavigationOptions());
        Ok(await _host.ResetAsync(_home, 0));
        var request = _host.PushAsync(page, 0, stop.Token);
        await gate.Entered;
        stop.Cancel();
        Assert.That((await request.WaitAsync(TimeSpan.FromSeconds(1))).Status, Is.EqualTo(NavigationStatus.Cancelled));
        Assert.That(_host.Inspect().Quarantined, Is.EqualTo(1));
        Assert.That(data.Releases, Is.Zero);
        Ok(await _host.PushAsync(_party, 0));
        var drained = _host.WhenReclaimedAsync();
        Assert.That(drained.IsCompleted, Is.False);
        gate.Open();
        await drained.WaitAsync(TimeSpan.FromSeconds(1));
        Assert.That(data.Releases, Is.EqualTo(1));
    }

    [Test]
    public async Task ConcurrentPinsDependingOnEachOtherCannotHang()
    {
        using var readyA = new Gate();
        using var readyB = new Gate();
        var first = new Asset();
        var second = new Asset();
        var one = WarmPage("One", () => first);
        var two = WarmPage("Two", () => second);
        first.Loading = async token => { await readyA.Wait(); await using var pin = await _host.PreloadAsync(two, token); };
        second.Loading = async token => { await readyB.Wait(); await using var pin = await _host.PreloadAsync(one, token); };
        _map = new NavigationMap([_home, one, two], new(_home, one), new(_home, two));
        await Configure(new NavigationOptions());
        var pinA = _host.PreloadAsync(one);
        var pinB = _host.PreloadAsync(two);
        await Task.WhenAll(readyA.Entered, readyB.Entered);
        readyA.Open();
        readyB.Open();
        try
        {
            await Task.WhenAll(pinA, pinB).WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Fail("Cycle did not fail");
        }
        catch (SceneWaitCycleException) { }
        Assert.That(first.Releases, Is.EqualTo(1));
        Assert.That(second.Releases, Is.EqualTo(1));
    }

    [Test]
    public async Task UncooperativePreparationCannotHandTheRuntimeToAnotherHostDuringShutdown()
    {
        using var gate = new Gate();
        var data = new Asset { Loading = _ => gate.Wait() };
        var page = WarmPage("Slow", () => data);
        _map = new NavigationMap([_home, page], new Route(_home, page, true));
        await Configure(new NavigationOptions { Preloads = new ScenePreloadLimits(1, 1, 2) });
        Ok(await _host.ResetAsync(_home, 0));
        await gate.Entered;
        await _host.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(1));
        Assert.That(NavigationHost.Find(_runtime), Is.SameAs(_host));
        Assert.Throws<InvalidOperationException>(() => new NavigationHost(_runtime, _map));
        gate.Open();
        await _host.WhenReclaimedAsync().WaitAsync(TimeSpan.FromSeconds(2));
        Assert.That(data.Releases, Is.EqualTo(1));
        Assert.That(NavigationHost.Find(_runtime), Is.Null);
    }

    [TestCase(1)]
    [TestCase(2)]
    public async Task MarkedReturnEdgeCannotTurnAConsumedSceneIntoAnUnusedOne(int expansionDepth)
    {
        _party = new Screen<int>("Party", (c, _) => Make(c), ["A"]);
        var near = new Screen<int>("Near", (c, _) => Make(c));
        var far = new Screen<int>("Far", (c, _) => Make(c));
        _map = new NavigationMap([_home, _party, near, far], new(_home, _party, true), new(_party, near),
            new(near, _party, true), new(near, far), new(far, near, true));
        await Configure(new NavigationOptions
        {
            Order = TransitionOrder.Cross, Preloads = new ScenePreloadLimits(expansionDepth, 1, 9),
            UnpreloadAdjacentDepth = 1
        }, Priced());
        Ok(await _host.ResetAsync(_home, 0));
        await _runtime.WhenIdleAsync();
        Ok(await _host.PushAsync(_party, 1));
        var original = _runtime.Explain("A").InstanceId;
        Ok(await _host.PushAsync(near, 1));
        await _runtime.WhenIdleAsync();
        Assert.That(_runtime.Explain("A").Phase, Is.EqualTo(ScenePhase.Held));
        Assert.That(_runtime.Explain("A").InstanceId, Is.EqualTo(original));
        Ok(await _host.PushAsync(far, 2));
        await _runtime.WhenIdleAsync();
        Assert.That(_runtime.Explain("A").Phase, Is.EqualTo(ScenePhase.Absent));
        Assert.That(_host.Inspect().Preloads, Is.Empty);
    }
}
