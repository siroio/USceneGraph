using USceneGraph.Multiplayer;

namespace USceneGraph.Core.Tests;

public sealed class SceneSessionTests
{
    [Test]
    public async Task TwoProvidersUseOnePlayerScopeAndLastDepartureReleasesItsContent()
    {
        var loader = new TestLoader();
        await using var runtime = loader.Create();
        await using var match = new SceneSession<string>(runtime.Root);
        var game = match.CreateSource<ulong>(id => id == 7 ? "alice" : "bob");
        var lobby = match.CreateSource<string>(id => id);
        var alice = game.Join(7);
        Assert.That(game.Join(7), Is.SameAs(alice));
        var alsoAlice = lobby.Join("alice");
        var bob = game.Join(8);
        Assert.That(match.PlayerCount, Is.EqualTo(2));
        Assert.That(alsoAlice.Scope, Is.SameAs(alice.Scope));
        Assert.That(bob.Scope, Is.Not.SameAs(alice.Scope));
        Assert.That(alice.Scope.Path, Does.Not.Contain("alice"));

        var a = await alice.Scope.RunAsync("A");
        var b = await bob.Scope.RunAsync("B");
        Assert.That(runtime.Explain("Terrain").Owners.Count, Is.EqualTo(2));
        Assert.That(loader.Count("Terrain"), Is.EqualTo(1));
        await game.LeaveAsync(7);
        await game.LeaveAsync(7);
        Assert.That(alice.IsConnected, Is.False);
        Assert.That(alsoAlice.IsConnected && a.IsValid, Is.True);
        await lobby.DisposeAsync();
        Assert.That(a.IsValid, Is.False);
        Assert.That(b.IsValid, Is.True);
        Assert.That(runtime.Explain("Terrain").Owners.Count, Is.EqualTo(1));
        await match.DisposeAsync();
        Assert.That(b.IsValid || bob.IsConnected, Is.False);
        Assert.That(runtime.Explain("Terrain").Phase, Is.EqualTo(ScenePhase.Absent));
        Assert.That(runtime.Root.IsOpen, Is.True);
    }

    [Test]
    public async Task ReadySignalsAreSpecificToTheRoundAndTheLiveConnection()
    {
        await using var runtime = new TestLoader().Create();
        await using var match = new SceneSession<int>(runtime.Root);
        var source = match.CreateSource<int>(id => id);
        match.BeginRound(7);
        Assert.That(match.AllReady || match.TryStart(7), Is.False);
        var a = source.Join(1);
        var b = source.Join(2);
        Assert.That(source.TryGet(1, out var existing) && existing == a);
        Assert.That(a.TryMarkReady(6) || a.TryMarkReady(8), Is.False);
        Assert.That(a.TryMarkReady(7));
        Assert.That(a.TryMarkReady(7), Is.False);
        Assert.That(match.ReadyCount, Is.EqualTo(1));
        Assert.That(match.TryStart(7), Is.False);
        await source.LeaveAsync(1);
        var newA = source.Join(1);
        Assert.That(newA.Scope.ScopeId, Is.Not.EqualTo(a.Scope.ScopeId));
        Assert.That(a.TryMarkReady(7), Is.False);
        await source.LeaveAsync(1, a);
        Assert.That(newA.IsConnected);
        Assert.That(b.TryMarkReady(7));
        Assert.That(match.TryStart(7), Is.False);
        Assert.That(newA.TryMarkReady(7));
        Assert.That(match.TryStart(6) || match.TryStart(7, 3), Is.False);
        Assert.That(match.TryStart(7, 2));
        var late = source.Join(3);
        Assert.That(match.Started && !match.AllReady);
        Assert.That(late.TryMarkReady(7));
        Assert.That(match.TryStart(7), Is.False);
        match.BeginRound(8);
        Assert.That(match.ReadyCount, Is.Zero);
        Assert.That(match.Started || late.TryMarkReady(7), Is.False);
        Assert.Throws<ArgumentOutOfRangeException>(() => match.BeginRound(8));
        Assert.Throws<ArgumentOutOfRangeException>(() => match.BeginRound(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => match.TryStart(8, 0));
    }

    [Test]
    public async Task LosingTheOnlyReadyLinkRevokesReadinessButKeepsTheLobbyOwner()
    {
        await using var runtime = new TestLoader().Create();
        await using var match = new SceneSession<int>(runtime.Root);
        var game = match.CreateSource<int>(x => x);
        var lobby = match.CreateSource<int>(x => x);
        var first = game.Join(4);
        var second = lobby.Join(4);
        match.BeginRound(1);
        Assert.That(first.TryMarkReady(1));
        Assert.That(match.AllReady);
        await game.LeaveAsync(4);
        Assert.That(match.ReadyCount, Is.Zero);
        Assert.That(second.Scope.IsOpen);
        Assert.That(second.TryMarkReady(1));
        var third = game.Join(4);
        Assert.That(third.TryMarkReady(1));
        Assert.That(match.ReadyCount, Is.EqualTo(1));
        await lobby.LeaveAsync(4);
        Assert.That(match.AllReady);
        match.BeginRound(2);
        await game.DisposeAsync();
        Assert.That(match.ReadyCount, Is.Zero);
    }

    [Test]
    public async Task DepartureDuringLoadCancelsOnlyThatPlayerAndReusedIdCannotReleaseReplacement()
    {
        using var gate = new Gate();
        var loader = new TestLoader { Loading = (_, _) => gate.Wait() };
        await using var runtime = loader.Create();
        await using var match = new SceneSession<int>(runtime.Root);
        var players = match.CreateSource<int>(id => id);
        var old = players.Join(4);
        var request = old.Scope.RunAsync("Audio").AsTask();
        var keep = players.Join(5).Scope.RunAsync("Audio").AsTask();
        try
        {
            await gate.Entered;
            var leaving = players.LeaveAsync(4);
            var replacement = players.Join(4);
            Assert.That(replacement.Scope.IsOpen && !old.IsConnected);
            await players.LeaveAsync(4, old);
            Assert.That(replacement.IsConnected);
            gate.Open();
            await leaving;
            Assert.CatchAsync<OperationCanceledException>(async () => await request);
            Assert.That((await keep).IsValid);
            Assert.That(loader.Count("Audio"), Is.EqualTo(1));
        }
        finally { gate.Open(); }
    }

    [Test]
    public async Task DeferredEventsReportInvalidIdentityAndStillReleaseEveryMember()
    {
        await using var runtime = new TestLoader().Create();
        await using var match = new SceneSession<int>(runtime.Root);
        var source = match.CreateSource<int>(x => x == 0 ? throw new ArgumentException("Unverified") : x);
        source.NotifyJoined(0);
        source.NotifyJoined(1);
        Assert.That(source.Count, Is.EqualTo(1));
        Assert.ThrowsAsync<ArgumentException>(async () => await source.WhenSettled);
        Assert.ThrowsAsync<ArgumentException>(async () => await source.DisposeAsync());
        source.NotifyJoined(2);
        Assert.That(match.PlayerCount, Is.Zero);
    }

    [Test]
    public async Task ASceneCallbackCannotReenterSessionShutdownOrWaitOnItsOwnTimeline()
    {
        var loader = new TestLoader();
        await using var runtime = loader.Create();
        await using var match = new SceneSession<int>(runtime.Root);
        var players = match.CreateSource<int>(id => id);
        var entry = players.Join(2);
        await using var timeline = new SceneTimeline(entry.Scope);
        loader.Starting = (_, _) =>
        {
            Assert.Throws<InvalidOperationException>(() => _ = timeline.ConfirmThroughAsync(1));
            Assert.Throws<InvalidOperationException>(() => _ = players.LeaveAsync(2));
            Assert.Throws<InvalidOperationException>(() => _ = players.DisposeAsync());
            Assert.Throws<InvalidOperationException>(() => _ = match.DisposeAsync());
            return Task.CompletedTask;
        };
        timeline.Set(1, "Audio");
        await timeline.ConfirmThroughAsync(1);
        Assert.That(entry.IsConnected && players.Count == 1);
    }

    [Test]
    public async Task ShutdownCannotBeReenteredFromTheDisconnectCallback()
    {
        await using var runtime = new TestLoader().Create();
        await using var match = new SceneSession<int>(runtime.Root);
        var players = match.CreateSource<int>(id => id);
        var original = players.Join(8);
        using var whenClosing = original.Scope.Lifetime.Register(() => _ = players.LeaveAsync(9));
        players.Join(9);
        await players.DisposeAsync();
        Assert.That(match.PlayerCount, Is.Zero);
        Assert.That(players.Count, Is.Zero);
    }

    [Test]
    public async Task ClosingTheParentDropsPredictionsAndUnsubscribesEveryProvider()
    {
        await using var runtime = new TestLoader().Create();
        await using var parent = runtime.Root.CreateChild("Network");
        await using var session = new SceneSession<int>(parent);
        int detached = 0;
        var links = session.CreateSource<int>(id => id, () => detached++);
        var lobby = session.CreateSource<int>(id => id, () => detached++);
        var player = links.Join(7);
        lobby.Join(7);
        await using var timeline = new SceneTimeline(player.Scope);
        timeline.Set(1, "A");
        await timeline.ConfirmThroughAsync(1);
        timeline.Set(2, "B");
        await parent.DisposeAsync();
        Assert.That(detached, Is.EqualTo(2));
        Assert.That(links.Count + lobby.Count + session.PlayerCount, Is.Zero);
        Assert.That(timeline.Current, Is.Null);
        Assert.That(timeline.PendingCount, Is.Zero);
        Assert.Throws<ObjectDisposedException>(() => timeline.Set(3, "A"));
        links.NotifyJoined(8);
        await session.DisposeAsync();
        Assert.That(detached, Is.EqualTo(2));
    }

    [Test]
    public async Task DetachingAProviderReturnsTheSameShutdownTaskWhenAnEventReentersIt()
    {
        using var gate = new Gate();
        var loader = new TestLoader { Unloading = (_, _) => gate.Wait() };
        await using var runtime = loader.Create();
        await using var session = new SceneSession<int>(runtime.Root);
        SceneConnections<int, int>? source = null;
        Task? second = null;
        source = session.CreateSource<int>(id => id, () => second = source!.DisposeAsync().AsTask());
        var player = source.Join(1);
        await player.Scope.RunAsync("Audio");
        var first = source.DisposeAsync().AsTask();
        try
        {
            await gate.Entered;
            Assert.That(second, Is.SameAs(first));
            Assert.That(second!.IsCompleted, Is.False);
        }
        finally { gate.Open(); }
        await first;
        Assert.That(player.IsConnected, Is.False);
    }

    [Test]
    public async Task ClosingAProviderFromTheLastPlayersLifetimeStillWaitsForUnloading()
    {
        using var gate = new Gate();
        var loader = new TestLoader { Unloading = (_, _) => gate.Wait() };
        await using var runtime = loader.Create();
        await using var session = new SceneSession<int>(runtime.Root);
        var links = session.CreateSource<int>(id => id);
        var player = links.Join(5);
        await player.Scope.RunAsync("Audio");
        Task? closing = null;
        using var subscription = player.Scope.Lifetime.Register(() => closing = links.DisposeAsync().AsTask());
        var left = links.LeaveAsync(5, player);
        try
        {
            await gate.Entered;
            Assert.That(closing, Is.Not.Null);
            Assert.That(closing!.IsCompleted, Is.False);
            Assert.That(links.WhenSettled, Is.SameAs(closing));
        }
        finally { gate.Open(); }
        await Task.WhenAll(left, closing!);
    }

    [Test]
    public async Task SessionClosesSourcesExactlyOnceAndRejectsNewWork()
    {
        await using var runtime = new TestLoader().Create();
        await using var match = new SceneSession<string>(runtime.Root);
        int detached = 0;
        var players = match.CreateSource<int>(id => id == 1 ? "one" : throw new ArgumentException(), () => detached++);
        Assert.Throws<ArgumentException>(() => players.Join(2));
        Assert.That(match.PlayerCount, Is.Zero);
        var current = players.Join(1);
        await match.DisposeAsync();
        await players.DisposeAsync();
        Assert.That(detached, Is.EqualTo(1));
        Assert.That(current.IsConnected || players.TryGet(1, out _), Is.False);
        Assert.Throws<ObjectDisposedException>(() => players.Join(1));
        Assert.Throws<ObjectDisposedException>(() => match.BeginRound(2));
        Assert.Throws<ObjectDisposedException>(() => match.CreateSource<string>(x => x));
    }
}
