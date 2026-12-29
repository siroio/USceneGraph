using USceneGraph.Navigation;

namespace USceneGraph.Core.Tests;

public sealed partial class NavigationTests
{
    private sealed class Life(List<string> log) : NavigationNode
    {
        public CancellationToken StandbyToken, LoadToken, InitializeToken, ActiveToken;
        public NodeContext Data = null!;
        public Func<CancellationToken, Task>? Init;
        public override void Standby(NodeContext context, CancellationToken token)
        {
            Data = context;
            StandbyToken = token;
            log.Add(context.Id + " standby");
        }
        public override Task LoadAsync(CancellationToken token)
        {
            LoadToken = token;
            log.Add(Data.Id + " load");
            return Task.CompletedTask;
        }
        public override Task InitializeAsync(CancellationToken token)
        {
            InitializeToken = token;
            log.Add(Data.Id + " init");
            return Init?.Invoke(token) ?? Task.CompletedTask;
        }
        public override void Activate(CancellationToken token)
        {
            ActiveToken = token;
            log.Add(Data.Id + " activate");
        }
        public override void Update(float seconds) => log.Add(Data.Id + " tick");
        public override void UpdateAlways(float seconds) => log.Add(Data.Id + " always");
        public override void Deactivate() => log.Add(Data.Id + " deactivate " + ActiveToken.IsCancellationRequested);
        public override void Terminate() => log.Add(Data.Id + " terminate " + InitializeToken.IsCancellationRequested);
        public override Task UnloadAsync()
        {
            log.Add(Data.Id + " unload " + LoadToken.IsCancellationRequested);
            return Task.CompletedTask;
        }
        public override void Release() => log.Add(Data.Id + " release " + StandbyToken.IsCancellationRequested);
    }

    [Test]
    public async Task ModalRevokesActiveTokenOnlyAndSharedAncestorSurvivesSiblingChanges()
    {
        var log = new List<string>();
        var root = new Life(log);
        var first = new Life(log);
        var shared = new Session("Lobby", lifecycle: () => root);
        var page = new Screen<int>("Page", (c, _) => Make(c), root: true, session: shared, lifecycle: () => first);
        var next = new Screen<int>("Next", (c, _) => Make(c), session: shared);
        var dialog = new Dialog<int, int>("Modal", (c, _) => Make(c), session: shared);
        _map = new NavigationMap([page, next, dialog], new Route(page, next));
        await Configure(new NavigationOptions());
        Ok(await _host.ResetAsync(page, 0));
        Assert.That(first.Data.Parent, Is.SameAs(root.Data));
        var original = Active.Context.ActiveToken;
        var ticket = (await _host.PresentAsync(_runtime.Root, dialog, 1)).Ticket!;
        Assert.That(original.IsCancellationRequested);
        Assert.That(first.ActiveToken.IsCancellationRequested);
        Assert.That(first.InitializeToken.IsCancellationRequested, Is.False);
        Assert.That(root.ActiveToken.IsCancellationRequested, Is.False);
        _host.Tick(1);
        Assert.That(log, Does.Contain("Page always").And.Not.Contain("Page tick"));
        Ok(await ticket.ResolveAsync(2));
        Assert.That(Active.Context.ActiveToken.IsCancellationRequested, Is.False);
        _host.Tick(1);
        Assert.That(log, Does.Contain("Page tick"));
        Ok(await _host.PushAsync(next, 1));
        Assert.That(log.TakeLast(4), Is.EqualTo(new[]
            { "Page deactivate True", "Page terminate True", "Page unload True", "Page release True" }));
        Assert.That(log.Count(x => x == "Lobby activate"), Is.EqualTo(1));
        await _host.DisposeAsync();
        Assert.That(log.Last(), Is.EqualTo("Lobby release True"));
    }

    [Test]
    public async Task FailedInitializeUnwindsEvenWhenObserverThrowsAndPublishesBalancedEvents()
    {
        var log = new List<string>();
        var node = new Life(log) { Init = Error };
        var next = new Screen<int>("Next", (c, _) => Make(c), ["B"], lifecycle: () => node);
        _map = new NavigationMap([_home, next], new Route(_home, next));
        await Configure(new NavigationOptions());
        var events = new List<NodeEvent>();
        var transitions = new List<NavigationEvent>();
        _host.Lifecycle += _ => throw new IOException();
        _host.Lifecycle += events.Add;
        _host.Transition += transitions.Add;
        Ok(await _host.ResetAsync(_home, 0));
        var original = Active;
        Assert.That((await _host.PushAsync(next, 2)).Status, Is.EqualTo(NavigationStatus.Failed));
        Assert.That(Active, Is.SameAs(original));
        Assert.That(_runtime.Explain("B").Phase, Is.EqualTo(ScenePhase.Absent));
        Assert.That(log.TakeLast(3), Is.EqualTo(new[] { "Next terminate True", "Next unload True", "Next release True" }));
        Assert.That(events.Count(e => e.Begin), Is.EqualTo(events.Count(e => !e.Begin)));
        Assert.That(events.Single(e => e.Phase == NodePhase.Initialize && !e.Begin).Outcome, Is.EqualTo(NavigationStatus.Failed));
        Assert.That(transitions.Select(e => e.Kind), Is.EqualTo(new[] { NavigationEventKind.Begin, NavigationEventKind.End,
            NavigationEventKind.Begin, NavigationEventKind.End }));
    }

    [Test]
    public async Task TypedSessionValuesReachOnlyNewSessionsAndTypedBackRejectsWrongOrStaleSources()
    {
        var logs = new List<string>();
        var sessions = new List<Life>();
        var world = new Session<string>("World", identity: value => value,
            lifecycle: () => { var life = new Life(logs); sessions.Add(life); return life; });
        var hub = new Screen<int>("Hub", (c, _) => Make(c), root: true, session: world);
        var battle = new Screen<int, bool>("Arena", (c, _) => Make(c));
        _map = new NavigationMap([hub, battle], new Route(hub, battle));
        await Configure(new NavigationOptions());
        Ok(await _host.ResetAsync(hub, 3, sessions: SessionValues.For(world, "Forest")));
        Assert.That(sessions.Single().Data.Arguments, Is.EqualTo("Forest"));
        var stale = Active.Context;
        Ok(await _host.PushAsync(battle, 42));
        Assert.That((await _host.BackAsync(returnValue: 123)).Status, Is.EqualTo(NavigationStatus.InvalidRoute));
        Assert.That((await battle.ReturnAsync(stale, true)).Status, Is.EqualTo(NavigationStatus.Stale));
        Ok(await battle.ReturnAsync(Active.Context, true));
        Assert.That(Active.Context.TryGetResult<bool>(out var won) && won);
        Assert.That(sessions.Last().Data.Arguments, Is.EqualTo("Forest"));
        Assert.That(sessions.Last().Data.ReturnValue, Is.True);
    }

    [Test]
    public async Task OverdueInitializeRetainsItsScopeUntilTheHookHasReturned()
    {
        using var gate = new Gate();
        var events = new List<string>();
        var late = new Life(events) { Init = _ => gate.Wait() };
        var page = new Screen<int>("Slow", (c, _) => Make(c), ["A"], lifecycle: () => late);
        _map = new NavigationMap([_home, page], new Route(_home, page));
        await Configure(new NavigationOptions { EffectTimeout = TimeSpan.FromMilliseconds(120) });
        Ok(await _host.ResetAsync(_home, 0));
        var failed = await _host.PushAsync(page, 1);
        Assert.That(failed.Status, Is.EqualTo(NavigationStatus.Timeout));
        Assert.That(late.InitializeToken.IsCancellationRequested);
        Assert.That(_runtime.Explain("A").Phase, Is.EqualTo(ScenePhase.Active));
        Assert.That(events, Does.Not.Contain("Slow release True"));
        gate.Open();
        await _host.WhenReclaimedAsync().WaitAsync(TimeSpan.FromSeconds(2));
        Assert.That(events.Last(), Is.EqualTo("Slow release True"));
        Assert.That(_runtime.Explain("A").Phase, Is.EqualTo(ScenePhase.Absent));
    }

    private sealed class FailingUpdate : NavigationNode
    {
        internal bool Fail = true;
        public override void Update(float deltaTime)
        {
            if (Fail) throw new InvalidOperationException("update");
        }
    }

    [Test]
    public async Task IdleUpdateErrorsIdentifyTheNodeOncePerFailureAndDoNotBlockOtherNodes()
    {
        var fail = new FailingUpdate();
        var log = new List<string>();
        var session = new Session("Common", lifecycle: () => fail);
        var page = new Screen<int>("Page", (c, _) => Make(c), root: true, session: session,
            lifecycle: () => new Life(log));
        _map = new NavigationMap([page]);
        await Configure(new NavigationOptions());
        Ok(await _host.ResetAsync(page, 0));
        var events = new List<NavigationEvent>();
        _host.Transition += events.Add;
        for (int i = 0; i < 10; i++) _host.Tick(.016f);
        fail.Fail = false;
        _host.Tick(.016f);
        fail.Fail = true;
        _host.Tick(.016f);
        Assert.That(log.Count(x => x == "Page tick"), Is.EqualTo(12));
        var diagnostic = _host.Inspect().History.Where(e => e.Kind == NavigationEventKind.Diagnostic).ToArray();
        Assert.That(diagnostic, Has.Length.EqualTo(2));
        Assert.That(events, Is.EqualTo(diagnostic));
        Assert.That(diagnostic[0].Target, Is.EqualTo("Common"));
        Assert.That(diagnostic[0].Error, Is.EqualTo(nameof(InvalidOperationException)));
        Assert.That(diagnostic[0].Outcome, Is.EqualTo(NavigationStatus.Failed));
    }
}
