using USceneGraph.Navigation;

namespace USceneGraph.Core.Tests;

[TestFixture]
[NonParallelizable]
public sealed partial class NavigationTests
{
    private sealed class View(ScreenContext context) : NavigationView
    {
        public readonly ScreenContext Context = context;
        public Func<CancellationToken, Task>? Open, Close, Restore;
        public bool Input, Visible, Detached, Disposed;
        public bool FailDispose;
        public override void SetInput(bool enabled)
        {
            if (enabled && (!Visible || Detached)) throw new InvalidOperationException("invisible input");
            Input = enabled;
        }
        public override void SetVisible(bool visible) => Visible = visible;
        public override void Detach()
        {
            if (Detached) throw new InvalidOperationException("double detach");
            Detached = true;
            Visible = false;
        }
        public override Task OpenAsync(CancellationToken token) => Open?.Invoke(token) ?? Task.CompletedTask;
        public override Task CloseAsync(CancellationToken token) => Close?.Invoke(token) ?? Task.CompletedTask;
        public override Task RestoreAsync(CancellationToken token) => Restore?.Invoke(token) ?? Task.CompletedTask;
        public override ValueTask DisposeAsync()
        {
            Disposed = true;
            if (FailDispose) throw new IOException();
            return default;
        }
    }

    private readonly List<View> _views = new();
    private Screen<int> _home = null!, _party = null!, _battle = null!, _result = null!, _shop = null!;
    private Dialog<string, bool> _confirm = null!;
    private TestLoader _loader = null!;
    private SceneRuntime _runtime = null!;
    private NavigationMap _map = null!;
    private NavigationHost _host = null!;
    private Func<ScreenContext, View>? _create;

    private View Make(ScreenContext context)
    {
        var view = _create?.Invoke(context) ?? new View(context);
        _views.Add(view);
        return view;
    }
    private View Active => _views.Single(v => v.Input);
    private static Task Error(CancellationToken _) => Task.FromException(new IOException("effect failed"));
    private static Task Wait(CancellationToken token) => Task.Delay(Timeout.Infinite, token);

    [SetUp]
    public void Setup()
    {
        _views.Clear();
        _create = null;
        _loader = new TestLoader();
        _runtime = _loader.Create();
        var common = new Session("Shared", ["Audio"]);
        _home = new Screen<int>("Home", (c, _) => Make(c), root: true, session: common);
        _party = new Screen<int>("Party", (c, _) => Make(c), ["A"], session: common);
        _battle = new Screen<int>("Battle", (c, _) => Make(c), ["B"]);
        _result = new Screen<int>("Result", (c, _) => Make(c));
        _shop = new Screen<int>("Shop", (c, _) => Make(c), ["A"], root: true);
        _confirm = new Dialog<string, bool>("Confirm", (c, _) => Make(c), ["B"]);
        _map = new NavigationMap([_home, _party, _battle, _result, _shop, _confirm],
            new(_home, _party, true), new(_party, _battle, true), new(_battle, _result),
            new(_party, _party), new(_party, _home, true), new(_battle, _party));
        _host = new NavigationHost(_runtime, _map);
    }

    [TearDown]
    public async Task Clean()
    {
        await _host.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(4));
        await _host.WhenReclaimedAsync().WaitAsync(TimeSpan.FromSeconds(4));
        await _runtime.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(4));
        Assert.That(_runtime.IsRetired);
        Assert.That(_views.Count(v => v.Input), Is.Zero);
    }

    private async Task Configure(NavigationOptions options, SceneCatalog? catalog = null)
    {
        await _host.DisposeAsync();
        if (catalog != null)
        {
            await _runtime.DisposeAsync();
            _runtime = new SceneRuntime(catalog, _loader);
        }
        _host = new NavigationHost(_runtime, _map, options);
    }

    private static void Ok(NavigationResult change) => Assert.That(change.Status, Is.EqualTo(NavigationStatus.Success), change.ToString());

    [Test]
    public async Task OneWriterPerRuntimeWithIndependentGameSessions()
    {
        Assert.Throws<InvalidOperationException>(() => new NavigationHost(_runtime, _map));
        await using var other = _loader.Create();
        await using var second = new NavigationHost(other, _map);
        Assert.That(NavigationHost.Find(_runtime), Is.SameAs(_host));
        Assert.That(NavigationHost.Find(other), Is.SameAs(second));
        Ok(await _host.ResetAsync(_home, 0));
        Assert.That(second.Inspect().Entries, Is.Empty);
        Assert.That((await _host.PresentAsync(other.Root, _confirm, "foreign")).Change.Status,
            Is.EqualTo(NavigationStatus.InvalidRoute));
        await _host.DisposeAsync();
        Assert.That(NavigationHost.Find(_runtime), Is.Null);
        Assert.That((await _host.BackAsync()).Status, Is.EqualTo(NavigationStatus.Disposed));
    }

    [Test]
    public async Task BackFromResultRestoresPartyAndOnlyTheCurrentTabOwnsViews()
    {
        Assert.That((await _host.ResetAsync(_party, 0)).Status, Is.EqualTo(NavigationStatus.InvalidRoute));
        Ok(await _host.ResetAsync(_home, 0));
        var audio = _runtime.Explain("Audio").Owners.Single().LeaseId;
        Assert.That((await _host.PushAsync(_battle, 0)).Status, Is.EqualTo(NavigationStatus.InvalidRoute));
        Ok(await _host.PushAsync(_party, 4));
        var party = Active;
        party.Context.Save("selection", 42);
        Assert.That(_runtime.Explain("Audio").Owners.Single().LeaseId, Is.EqualTo(audio));
        Ok(await _host.PushAsync(_battle, 4));
        Assert.That(party.Disposed);
        Assert.That(_runtime.Explain("A").Phase, Is.EqualTo(ScenePhase.Absent));
        Ok(await _host.ReplaceAsync(_result, 5));
        Ok(await _host.BackAsync(returnValue: 19));
        Assert.That(Active.Context.EntryId, Is.EqualTo(party.Context.EntryId));
        Assert.That(Active.Context.TryRestore<int>("selection", out var selection) && selection == 42);
        Assert.That(Active.Context.ReturnValue, Is.EqualTo(19));
        Ok(await _host.SelectTabAsync("Shop", _shop, 0));
        Assert.That(_host.Inspect().Entries.Count(e => e.ScopeId.HasValue), Is.EqualTo(1));
        Ok(await _host.SelectTabAsync("Main", _home, 0));
        Assert.That(Active.Context.ReturnValue, Is.Null);
        Assert.That(Active.Context.TryRestore<int>("selection", out selection) && selection == 42);
        Ok(await _host.BackAsync());
        Assert.That((await _host.BackAsync()).Status, Is.EqualTo(NavigationStatus.Unhandled));
    }

    [Test]
    public async Task TwoConfirmationsHaveIndependentTicketsAndNoAnswerWaitHoldsTheGate()
    {
        Ok(await _host.ResetAsync(_home, 0));
        var page = Active;
        var a = (await _host.PresentAsync(_runtime.Root, _confirm, "first")).Ticket!;
        var first = Active;
        var b = (await _host.PresentAsync(_runtime.Root, _confirm, "second")).Ticket!;
        Assert.That(a.EntryId, Is.Not.EqualTo(b.EntryId));
        Assert.That(_runtime.Explain("B").Owners.Count, Is.EqualTo(2));
        Assert.That((await _host.PushAsync(_party, 1)).Status, Is.EqualTo(NavigationStatus.Blocked));
        Assert.That((await a.ResolveAsync(true)).Status, Is.EqualTo(NavigationStatus.Stale));
        Ok(await _host.BackAsync());
        Assert.That((await b.Result).End, Is.EqualTo(ModalEnd.Dismissed));
        Assert.That(first, Is.SameAs(Active));
        Assert.That((await b.ResolveAsync(true)).Status, Is.EqualTo(NavigationStatus.Stale));
        async Task<NavigationResult> Resume()
        {
            Assert.That((await a.Result).Value);
            Assert.That(page, Is.SameAs(Active));
            return await _host.PushAsync(_party, 1);
        }
        var resume = Resume();
        Ok(await first.Context.AnswerAsync(true));
        Ok(await resume);
        Assert.That(_runtime.Explain("B").Phase, Is.EqualTo(ScenePhase.Absent));
    }

    [Test]
    public async Task SimultaneousCallsAndRecursiveCallsReturnBusyWithoutBlockingAnotherScene()
    {
        using var gate = new Gate();
        Ok(await _host.ResetAsync(_home, 0));
        NavigationStatus? recursive = null;
        _create = c => new View(c) { Open = async _ =>
        {
            recursive = (await _host.BackAsync()).Status;
            await gate.Wait();
        }};
        var push = _host.PushAsync(_party, 7);
        await gate.Entered;
        Assert.That(_host.Inspect().Stage, Is.EqualTo(NavigationStage.Opening));
        Assert.That(_host.Inspect().Entries.Count(e => e.HasInput), Is.Zero);
        Assert.That((await _host.PushAsync(_party, 8)).Status, Is.EqualTo(NavigationStatus.Busy));
        Assert.That(recursive, Is.EqualTo(NavigationStatus.Busy));
        await using var world = await _runtime.Root.AcquireAsync("B", SceneMode.Run, "world");
        Assert.That(world.IsValid);
        gate.Open();
        Ok(await push);
        Assert.That(_views.Count(v => v.Input), Is.EqualTo(1));
    }

    [Test]
    public async Task OwnerEndsDuringAChildOpenAndDoesNotWaitForAnAnswer()
    {
        Ok(await _host.ResetAsync(_home, 0));
        var owner = _runtime.Root.CreateChild("Area");
        var ticket = (await _host.PresentAsync(owner, _confirm, "parent")).Ticket!;
        _create = c => new View(c) { Open = Wait };
        var child = _host.PresentAsync(_runtime.Root, _confirm, "pending child");
        Assert.That(_host.Inspect().Stage, Is.EqualTo(NavigationStage.Opening));
        await owner.DisposeAsync();
        var result = await child.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.That(result.Change.Status, Is.EqualTo(NavigationStatus.OwnerEnded));
        Assert.That(result.Ticket, Is.Null);
        Assert.That((await ticket.Result).End, Is.EqualTo(ModalEnd.OwnerEnded));
        Assert.That(_views.First(), Is.SameAs(Active));
        Assert.That(_runtime.Explain("B").Phase, Is.EqualTo(ScenePhase.Absent));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task ParentTerminationClosesAllChildrenExactlyOnce(bool ownerFirst)
    {
        Ok(await _host.ResetAsync(_home, 0));
        var owner = _runtime.Root.CreateChild("Equipment");
        var a = (await _host.PresentAsync(owner, _confirm, "a")).Ticket!;
        var b = (await _host.PresentAsync(_runtime.Root, _confirm, "b")).Ticket!;
        var instance = _runtime.Explain("B").InstanceId;
        if (ownerFirst) await owner.DisposeAsync();
        await _runtime.ReportUnloadedAsync(instance);
        await owner.DisposeAsync();
        var expected = ownerFirst ? ModalEnd.OwnerEnded : ModalEnd.DependencyLost;
        Assert.That((await b.Result.WaitAsync(TimeSpan.FromSeconds(3))).End, Is.EqualTo(expected));
        Assert.That((await a.Result).End, Is.EqualTo(expected));
        Assert.That((await a.ResolveAsync(true)).Status, Is.EqualTo(NavigationStatus.Stale));
        Assert.That(_views.First(), Is.SameAs(Active));
    }

    [Test]
    public async Task FailedResetPreservesDialogSuccessfulResetDiscardsLateAnswers()
    {
        Ok(await _host.ResetAsync(_home, 0));
        var dialog = (await _host.PresentAsync(_runtime.Root, _confirm, "confirm")).Ticket!;
        var view = Active;
        _create = c => new View(c) { Open = Error };
        Assert.That((await _host.ResetAsync(_shop, 1)).Status, Is.EqualTo(NavigationStatus.Failed));
        Assert.That(dialog.Result.IsCompleted, Is.False);
        Assert.That(Active, Is.SameAs(view));
        _create = null;
        Ok(await _host.ResetAsync(_home, 0));
        Assert.That((await dialog.Result).End, Is.EqualTo(ModalEnd.Dismissed));
        Assert.That((await dialog.ResolveAsync(true)).Status, Is.EqualTo(NavigationStatus.Stale));
    }

    [Test]
    public async Task BackRevalidatesAnEntryAndItsHistoryVersionAfterConfirmation()
    {
        await Configure(new NavigationOptions
        {
            Guard = x => x.Action == NavigationAction.Back && !x.Confirmed ? NavigationStatus.NeedsConfirmation : NavigationStatus.Success
        });
        Ok(await _host.ResetAsync(_home, 0));
        Ok(await _host.PushAsync(_party, 1));
        var back = await _host.BackAsync();
        Assert.That(back.Status, Is.EqualTo(NavigationStatus.NeedsConfirmation));
        var confirm = (await _host.PresentAsync(_runtime.Root, _confirm, "leave?")).Ticket!;
        Ok(await confirm.ResolveAsync(true));
        Ok(await _host.BackAsync(confirmation: back.Stamp));
        Ok(await _host.PushAsync(_party, 2));
        Assert.That((await _host.BackAsync(confirmation: back.Stamp)).Status, Is.EqualTo(NavigationStatus.Stale));
    }

    [Test]
    public async Task FailedRestoreShowsEmergencyAndResetCanRebuildTheStack()
    {
        var signals = new List<bool>();
        await Configure(new NavigationOptions { EmergencyDisplay = signals.Add });
        Ok(await _host.ResetAsync(_home, 0));
        Active.Restore = Error;
        _create = c => new View(c) { Open = Error };
        Assert.That((await _host.PushAsync(_party, 4)).Status, Is.EqualTo(NavigationStatus.Emergency));
        Assert.That(_views.Any(v => v.Input), Is.False);
        Assert.That(_host.Inspect().Emergency);
        _create = null;
        Ok(await _host.ResetAsync(_home, 0));
        Assert.That(signals, Is.EqualTo(new[] { true, false }));
        Active.FailDispose = true;
        Ok(await _host.PushAsync(_party, 0));
        Assert.That(_host.Inspect().History.Any(e => e.Error == "IOException"));
    }

    [Test]
    public async Task ResetFromEmergencyRetiresTheFailedSingletonBeforeRebuildingIt()
    {
        var home = new Screen<int>("Home", (c, _) => Make(c), ["Audio"], root: true, singleInstance: true);
        _map = new NavigationMap([home, _party], new Route(home, _party));
        await Configure(new NavigationOptions());
        Ok(await _host.ResetAsync(home, 0));
        var broken = Active;
        var audio = _runtime.Explain("Audio").InstanceId;
        Assert.That((await _host.ResetAsync(home, 0)).Status, Is.EqualTo(NavigationStatus.Blocked));
        broken.Restore = Error;
        _create = c => new View(c) { Open = Error };
        Assert.That((await _host.PushAsync(_party, 4)).Status, Is.EqualTo(NavigationStatus.Emergency));
        bool retired = false;
        _create = c => { retired = broken.Detached && broken.Disposed; return new View(c); };
        Ok(await _host.ResetAsync(home, 1));
        Assert.That(retired, Is.True);
        Assert.That(_runtime.Explain("Audio").InstanceId, Is.EqualTo(audio));
        Assert.That(Active, Is.Not.SameAs(broken));
        Assert.That(_host.Inspect().Emergency, Is.False);
        Assert.That(_host.Inspect().Entries.Count, Is.EqualTo(1));
    }

    [Test]
    public async Task LosingTheCurrentSceneRebuildsThePreviousScreen()
    {
        Ok(await _host.ResetAsync(_home, 0));
        long home = Active.Context.EntryId;
        Ok(await _host.PushAsync(_party, 1));
        await _runtime.ReportUnloadedAsync(_runtime.Explain("A").InstanceId);
        await _host.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(3));
        Assert.That(Active.Context.EntryId, Is.EqualTo(home));
        Assert.That(_host.Inspect().Entries.Count, Is.EqualTo(1));
    }

    [Test]
    public async Task OverdueEffectIsDetachedAndRetainsOnlyItsOwnLeaseUntilItActuallyStops()
    {
        using var gate = new Gate();
        await Configure(new NavigationOptions { EffectTimeout = TimeSpan.FromMilliseconds(100) });
        Ok(await _host.ResetAsync(_home, 0));
        var initial = Active;
        _create = c => new View(c) { Open = _ => gate.Wait() };
        var timed = await _host.PushAsync(_party, 3);
        Assert.That(timed.Status, Is.EqualTo(NavigationStatus.Timeout));
        Assert.That(Active, Is.SameAs(initial));
        Assert.That(_host.Inspect().Quarantined, Is.EqualTo(1));
        Assert.That(_views.Last().Detached);
        Assert.That(_runtime.Explain("A").Owners.Count, Is.EqualTo(1));
        gate.Open();
        await _host.WhenReclaimedAsync().WaitAsync(TimeSpan.FromSeconds(3));
        Assert.That(_runtime.Explain("A").Phase, Is.EqualTo(ScenePhase.Absent));
        Assert.That(_host.Inspect().Entries.Single().HasInput);
    }

    [Test]
    public async Task RecreatedHostRejectsOldConfirmationAndStaleContextCannotEditHistory()
    {
        var first = await _host.ResetAsync(_home, 0);
        await _host.DisposeAsync();
        _host = new NavigationHost(_runtime, _map);
        Ok(await _host.ResetAsync(_home, 0));
        Assert.That((await _host.PushAsync(_party, 1, confirmation: first.Stamp)).Status, Is.EqualTo(NavigationStatus.Stale));
        var old = Active.Context;
        old.Save("slot", 2);
        Ok(await _host.PushAsync(_party, 1));
        old.Save("slot", 100);
        Ok(await _host.BackAsync());
        Assert.That(Active.Context.TryRestore<int>("slot", out var selected));
        Assert.That(selected, Is.EqualTo(2));
    }

    [Test]
    public async Task WaitsFromInsideAnEffectAreRejectedWithoutWaitingForTheDeadline()
    {
        Ok(await _host.ResetAsync(_home, 0));
        _create = c => new View(c) { Open = async _ =>
        {
            await Task.Yield();
            Assert.Throws<InvalidOperationException>(() => { _host.WhenIdleAsync(); });
            Assert.Throws<InvalidOperationException>(() => { _host.DisposeAsync(); });
            Assert.That((await _host.BackAsync()).Status, Is.EqualTo(NavigationStatus.Busy));
        }};
        var change = await _host.PushAsync(_party, 1).WaitAsync(TimeSpan.FromSeconds(2));
        Ok(change);
        var events = _host.Inspect().History.Where(e => e.TransitionId == change.TransitionId).ToList();
        Assert.That(events.Count(e => e.Kind == NavigationEventKind.Begin), Is.EqualTo(1));
        Assert.That(events.Count(e => e.Kind == NavigationEventKind.End), Is.EqualTo(1));
        Assert.That(events.Where(e => e.Kind == NavigationEventKind.EffectBegin).Select(e => e.Target),
            Is.EquivalentTo(new[] { "Close Home", "Open Party" }));
        Assert.That(events.Where(e => e.Kind == NavigationEventKind.EffectEnd).Select(e => e.Target),
            Is.EquivalentTo(new[] { "Close Home", "Open Party" }));
    }

    [Test]
    public async Task ShutdownDoesNotHandAnIsolatedViewToAnotherHost()
    {
        using var gate = new Gate();
        await Configure(new NavigationOptions { EffectTimeout = TimeSpan.FromMilliseconds(80) });
        Ok(await _host.ResetAsync(_home, 0));
        _create = c => new View(c) { Open = _ => gate.Wait() };
        Assert.That((await _host.PushAsync(_party, 0)).Status, Is.EqualTo(NavigationStatus.Timeout));
        await _host.DisposeAsync();
        Assert.That(NavigationHost.Find(_runtime), Is.SameAs(_host));
        Assert.That(_runtime.Explain("A").Phase, Is.EqualTo(ScenePhase.Active));
        gate.Open();
        await _host.WhenReclaimedAsync().WaitAsync(TimeSpan.FromSeconds(2));
        Assert.That(NavigationHost.Find(_runtime), Is.Null);
        Assert.That(_runtime.Explain("A").Phase, Is.EqualTo(ScenePhase.Absent));
    }

    [Test]
    public async Task LosingAnOptionalPreloadDoesNotLoseTheScreenAndTheNextPlanCanRetry()
    {
        var limits = new ScenePreloadLimits(1, 1, 20);
        await Configure(new NavigationOptions { Preloads = limits }, Priced());
        Ok(await _host.ResetAsync(_home, 0));
        await _runtime.WhenIdleAsync();
        var initial = _runtime.Explain("A").InstanceId;
        await _runtime.ReportUnloadedAsync(initial);
        await _runtime.WhenIdleAsync();
        Assert.That(_host.Inspect().Preloads, Is.Empty);
        Assert.That(_host.PreloadStats.Failed, Is.EqualTo(1));
        Assert.That(_host.Inspect().Entries.Single().HasInput);
        Ok(await _host.SetPreloadLimitsAsync(limits));
        await _runtime.WhenIdleAsync();
        Assert.That(_runtime.Explain("A").InstanceId, Is.Not.EqualTo(initial));
        Assert.That(_runtime.Explain("A").Phase, Is.EqualTo(ScenePhase.Held));
    }

    private static SceneCatalog Priced() => new(new[]
    {
        new SceneDefinition("Terrain").WithPreload(4), new SceneDefinition("Audio").WithPreload(2),
        new SceneDefinition("A", "Terrain").WithPreload(5), new SceneDefinition("B", "Terrain").WithPreload(6)
    });

    [Test]
    public async Task ParallelOpenCannotReleaseAPreviousSceneUntilCloseHasFinished()
    {
        await Configure(new NavigationOptions { Mode = TransitionMode.Parallel,
            Preloads = new ScenePreloadLimits(2, 2, 15) }, Priced());
        Ok(await _host.ResetAsync(_home, 0));
        await _runtime.WhenIdleAsync();
        Assert.That(_host.Inspect().Preloads, Is.EquivalentTo(new SceneKey[] { "A", "B" }));
        Assert.That(_runtime.Explain("A").Phase, Is.EqualTo(ScenePhase.Held));
        Ok(await _host.PushAsync(_party, 1));
        Assert.That(_loader.Count("A"), Is.EqualTo(1));
        using var gate = new Gate();
        Active.Close = _ => gate.Wait();
        var push = _host.PushAsync(_battle, 4);
        await gate.Entered;
        Assert.That(_runtime.Explain("A").Phase, Is.EqualTo(ScenePhase.Active));
        Assert.That(_runtime.Explain("B").Phase, Is.EqualTo(ScenePhase.Active));
        Assert.That(push.IsCompleted, Is.False);
        gate.Open();
        Ok(await push);
        Assert.That(_runtime.Explain("A").Phase, Is.EqualTo(ScenePhase.Absent));
        Assert.That(_host.PreloadStats.Used, Is.EqualTo(2));
    }

    [Test]
    public async Task UnusedPreloadsCanBeTrimmedButAnUnrelatedOwnerCannotBeEvicted()
    {
        await Configure(new NavigationOptions { MaxResidentMiB = 17, Preloads = new ScenePreloadLimits(2, 2, 15) }, Priced());
        Ok(await _host.ResetAsync(_home, 0));
        await using var quest = await _runtime.Root.AcquireAsync("B", SceneMode.Run, "quest");
        Ok(await _host.SetPreloadLimitsAsync(ScenePreloadLimits.Disabled));
        Assert.That(quest.IsValid);
        Assert.That(_host.Inspect().Preloads, Is.Empty);
        Assert.That(_host.PreloadStats.Unused, Is.EqualTo(2));
        Ok(await _host.PushAsync(_party, 1));
        Ok(await _host.PushAsync(_party, 2));
        Assert.That(_loader.Count("A", ScenePhase.Stopping), Is.Zero);
    }

    [Test]
    public async Task BudgetCountsPeakDependenciesOnlyOnceAndDoesNotChangeHistoryOnRejection()
    {
        await Configure(new NavigationOptions { MaxResidentMiB = 16 }, Priced());
        Ok(await _host.ResetAsync(_home, 0));
        Ok(await _host.PushAsync(_party, 1));
        var before = Active;
        Assert.That((await _host.PushAsync(_battle, 2)).Status, Is.EqualTo(NavigationStatus.BudgetExceeded));
        Assert.That(Active, Is.SameAs(before));
        Assert.That(_runtime.Explain("B").Phase, Is.EqualTo(ScenePhase.Absent));
    }
}
