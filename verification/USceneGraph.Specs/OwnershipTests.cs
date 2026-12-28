using static USceneGraph.Specs.Mode;
using static USceneGraph.Specs.Phase;

namespace USceneGraph.Specs;

internal sealed class OwnershipTests
{
    internal const string Towns = """
        version 1
        scene A
        scene B
        scene Terrain
        scene Audio
        requires A Terrain
        requires B Terrain
        observe Terrain A
        """;
    private readonly Scope _world = new("World");
    private readonly Scope _quest = new("Quest");

    [Test]
    public void PendingRequestsAndDependencyReservationsAreNotGrantedLeases()
    {
        var m = new Model(Towns);
        var a = m.Acquire(_world, "A", Run);
        var b = m.Acquire(_quest, "B", Hold);
        Assert.AreEqual(0, m.Owners("A"));
        Assert.AreEqual(0, m.Owners("Terrain"));
        Assert.That(m.Explain("A"), Is.EqualTo(new[] { "World #1 Run (pending)" }));
        Assert.That(m.Explain("Terrain"), Is.EquivalentTo(new[] { "A@1 Run (pending)", "B@1 Hold (pending)" }));
        m.Cancel(b);
        m.Finish("Terrain", Loading);
        m.Finish("Terrain", Starting);
        Assert.AreEqual(1, m.Owners("Terrain"));
        Assert.AreEqual(0, m.Owners("A"));
        Assert.That(m.Explain("Terrain"), Is.EqualTo(new[] { "A@1 Run" }));
        m.Drain();
        Assert.AreEqual(1, m.Owners("A"));
        Assert.AreEqual(Outcome.Granted, a.Result);
        Assert.AreEqual(0, m.Loads("B"));
    }

    [Test]
    public void SharedGroundTracksEachDirectParentOnceAndStopsOnlyAtLastRun()
    {
        var m = new Model(Towns);
        var a = m.Acquire(_world, "A", Run);
        var q = m.Acquire(_quest, "A", Hold);
        var b = m.Acquire(_world, "B", Run);
        Assert.That(m.Operations.Select(x => x.Key), Is.EqualTo(new[] { "Terrain" }));
        m.Drain();
        Assert.AreEqual(2, m.Owners("A"));
        Assert.AreEqual(2, m.Owners("Terrain"));
        Assert.AreEqual(1, m.Loads("Terrain"));
        Assert.IsNull(m.Resolve(q));
        Assert.NotNull(m.Resolve(a));
        m.Release(a);
        m.Drain();
        Assert.AreEqual(Held, m.State("A"));
        Assert.AreEqual(Active, m.State("Terrain"));
        m.Release(b);
        m.Finish("B", Stopping);
        Assert.AreEqual(Unloading, m.State("B"));
        Assert.AreEqual(2, m.Owners("Terrain"), "B still needs its dependency during unload");
        m.Drain();
        Assert.AreEqual(1, m.Owners("Terrain"));
        Assert.AreEqual(Held, m.State("Terrain"));
        m.Release(q);
        m.Drain();
        Assert.AreEqual(Absent, m.State("Terrain"));
        Assert.AreEqual(1, m.Loads("Terrain"));
    }

    [Test]
    public void DiamondWithOneLoadSlotOrdersBothDirections()
    {
        var m = new Model(Towns + "\nscene Game\nrequires Game A\nrequires Game B");
        var game = m.Acquire(_world, "Game", Run);
        m.Drain();
        Assert.AreEqual(Outcome.Granted, game.Result);
        Assert.AreEqual(2, m.Owners("Terrain"));
        Assert.AreEqual(1, m.Loads("Terrain"));
        m.Release(game);
        m.Drain();
        var unload = m.Begun.Where(op => op.Kind == Unloading).Select(op => op.Key).ToArray();
        Assert.AreEqual("Game", unload.First());
        Assert.AreEqual("Terrain", unload.Last());
        Assert.That(unload, Is.EquivalentTo(new[] { "Game", "A", "B", "Terrain" }));
    }

    [Test]
    public void SameOwnerCanAcquireTwiceAndReturningOneCannotStealAnother()
    {
        var m = new Model(Towns);
        var first = m.Acquire(_world, "Audio", Run);
        var second = m.Acquire(_world, "Audio", Run);
        m.Drain();
        var former = m.Resolve(first)!.Value;
        m.Release(first);
        m.Release(first);
        Assert.False(m.Valid(former));
        Assert.True(m.Valid(m.Resolve(second)!.Value));
        Assert.AreEqual(1, m.Owners("Audio"));
        Assert.That(m.Operations, Is.Empty);
    }

    [Test]
    public void ScopeClosureRevokesChildrenAndCancelsWaitersWithoutTouchingPeers()
    {
        var m = new Model(Towns);
        var play = new Scope("Play");
        var child = new Scope("World", play);
        var sameName = new Scope("World");
        var a = m.Acquire(child, "A", Run);
        var other = m.Acquire(sameName, "A", Hold);
        m.Drain();
        var pending = m.Acquire(child, "B", Run);
        m.Close(play);
        m.Close(play);
        m.Drain();
        Assert.AreEqual(Outcome.Released, a.Result);
        Assert.AreEqual(Outcome.Cancelled, pending.Result);
        Assert.AreEqual(Outcome.Granted, other.Result);
        Assert.AreEqual(Absent, m.State("B"));
        Assert.AreEqual(Held, m.State("A"));
        Assert.Throws<InvalidOperationException>(() => m.Acquire(child, "Audio", Run));
    }

    [Test]
    public void OneCancellationDoesNotCancelJoinedLoadAndLateCancellationCannotRevoke()
    {
        var m = new Model(Towns);
        var a = m.Acquire(_world, "Audio", Run);
        var b = m.Acquire(_quest, "Audio", Run);
        m.Cancel(a);
        m.Drain();
        m.Cancel(b);
        Assert.AreEqual(Outcome.Cancelled, a.Result);
        Assert.AreEqual(Outcome.Granted, b.Result);
        Assert.AreEqual(1, m.Loads("Audio"));
        Assert.AreEqual(1, m.Owners("Audio"));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void LastCancellationDuringLoadRespectsRejoinBeforeCompletion(bool rejoin)
    {
        var m = new Model(Towns);
        var a = m.Acquire(_world, "Audio", Run);
        m.Cancel(a);
        if (rejoin) m.Acquire(_quest, "Audio", Run);
        m.Drain();
        Assert.AreEqual(1, m.Loads("Audio"));
        Assert.AreEqual(rejoin ? Active : Absent, m.State("Audio"));
        Assert.AreEqual(rejoin ? 1 : 0, m.Begun.Count(o => o.Kind == Starting));
    }

    [Test]
    public void ReacquireDuringUnloadWaitsForNewGenerationAndIgnoresStaleCompletion()
    {
        var m = new Model(Towns);
        var first = m.Acquire(_world, "Audio", Run);
        m.Drain();
        var old = m.Resolve(first)!.Value;
        m.Release(first);
        m.Finish("Audio", Stopping);
        var unload = m.Operations.Single();
        var next = m.Acquire(_world, "Audio", Run);
        Assert.AreEqual(Outcome.Pending, next.Result);
        Assert.AreEqual(1, m.Loads("Audio"));
        Assert.True(m.Complete(unload));
        Assert.False(m.Complete(unload));
        m.Drain();
        Assert.AreEqual(2, m.Loads("Audio"));
        Assert.AreNotEqual(old.Generation, m.Resolve(next)!.Value.Generation);
        Assert.False(m.Valid(old));
    }

    [Test]
    public void SameLoadCanActivateAgainButDoesNotRevivePreviousPublication()
    {
        var m = new Model(Towns);
        m.Acquire(_quest, "A", Hold);
        var a = m.Acquire(_world, "A", Run);
        m.Drain();
        var old = m.Resolve(a)!.Value;
        m.Release(a);
        var stop = m.Operations.Single();
        var b = m.Acquire(_world, "A", Run);
        Assert.AreEqual(Outcome.Pending, b.Result);
        Assert.True(m.Complete(stop));
        m.Drain();
        Assert.False(m.Complete(stop));
        var current = m.Resolve(b)!.Value;
        Assert.AreEqual(old.Generation, current.Generation);
        Assert.AreNotEqual(old.Activation, current.Activation);
        Assert.False(m.Valid(old));
        Assert.True(m.Valid(current));
    }

    [Test]
    public void FailureReleasesOnlyTheFailedAttempt()
    {
        var m = new Model(Towns);
        var peer = m.Acquire(_world, "B", Run);
        m.Drain();
        var failed = m.Acquire(_quest, "A", Run);
        m.Finish("A", Loading, false);
        m.Drain();
        Assert.AreEqual(Outcome.Failed, failed.Result);
        Assert.AreEqual(1, m.Owners("Terrain"));
        Assert.True(m.Valid(m.Resolve(peer)!.Value));
        var retry = m.Acquire(_quest, "A", Run);
        m.Drain();
        Assert.AreEqual(Outcome.Granted, retry.Result);
        Assert.AreEqual(2, m.Loads("A"));
        Assert.AreEqual(1, m.Loads("Terrain"));
    }

    [Test]
    public void DependencyActivationFailurePreservesExistingHold()
    {
        var m = new Model(Towns);
        var hold = m.Acquire(_quest, "A", Hold);
        m.Drain();
        var run = m.Acquire(_world, "A", Run);
        m.Finish("Terrain", Starting, false);
        m.Drain();
        Assert.AreEqual(Outcome.Failed, run.Result);
        Assert.AreEqual(Outcome.Granted, hold.Result);
        Assert.AreEqual(Held, m.State("Terrain"));
        Assert.AreEqual(Held, m.State("A"));
    }

    [TestCase(Stopping, Active)]
    [TestCase(Unloading, Held)]
    public void QuarantineProtectsDependenciesUntilExplicitRetry(Phase failure, Phase required)
    {
        var m = new Model(Towns);
        var a = m.Acquire(_world, "A", Run);
        m.Drain();
        m.Release(a);
        if (failure == Unloading) m.Finish("A", Stopping);
        m.Finish("A", failure, false);
        m.Drain();
        Assert.AreEqual(Quarantined, m.State("A"));
        Assert.AreEqual(required, m.State("Terrain"));
        Assert.Throws<InvalidOperationException>(() => m.Acquire(_quest, "A", Run));
        m.Retry("A");
        Assert.Throws<InvalidOperationException>(() => m.Acquire(_quest, "A", Run),
            "Retry does not release quarantine before recovery");
        m.Drain();
        Assert.AreEqual(Absent, m.State("Terrain"));
        Assert.AreEqual(Absent, m.State("A"));
        Assert.AreEqual(1, m.Loads("A"));
    }

    [Test]
    public void ADependencyFailingToUnloadDoesNotBringBackItsDepartedParent()
    {
        var m = new Model(Towns);
        var a = m.Acquire(_world, "A", Run);
        m.Drain();
        m.Release(a);
        m.Finish("A", Stopping);
        m.Finish("A", Unloading);
        m.Finish("Terrain", Stopping);
        m.Finish("Terrain", Unloading, false);
        Assert.AreEqual(Outcome.Released, a.Result);
        Assert.AreEqual(Absent, m.State("A"));
        Assert.AreEqual(Quarantined, m.State("Terrain"));
        Assert.Throws<InvalidOperationException>(() => m.Acquire(_quest, "B", Run));
        m.Retry("Terrain");
        Assert.Throws<InvalidOperationException>(() => m.Acquire(_quest, "B", Run));
        m.Drain();
        Assert.AreEqual(Absent, m.State("Terrain"));
        var next = m.Acquire(_quest, "B", Run);
        m.Drain();
        Assert.IsNotNull(m.Resolve(next));
    }

    [Test]
    public void RequiredAppServiceIsALifetimeEdgeButOptionalUseIsNot()
    {
        var m = new Model(Towns + "\nrequires A Audio\nobserve B Audio");
        var app = m.Acquire(new Scope("App"), "Audio", Run);
        var a = m.Acquire(_world, "A", Run);
        var b = m.Acquire(_world, "B", Run);
        m.Drain();
        Assert.AreEqual(2, m.Owners("Audio"));
        m.ExternalLoss("Audio");
        Assert.AreEqual(Outcome.Lost, app.Result);
        Assert.AreEqual(Outcome.Lost, a.Result);
        m.Drain();
        Assert.IsNotNull(m.Resolve(b));
        Assert.AreEqual(Active, m.State("Terrain"));
        Assert.AreEqual(1, m.Owners("Terrain"));
    }

    [Test]
    public void ExternalLossInvalidatesTransitiveParentsButNotObservers()
    {
        var m = new Model(Towns + "\nscene Game\nrequires Game A\nobserve Audio Terrain");
        var game = m.Acquire(_world, "Game", Run);
        var other = m.Acquire(_quest, "B", Hold);
        var audio = m.Acquire(_quest, "Audio", Run);
        m.Drain();
        var handle = m.Resolve(game)!.Value;
        m.ExternalLoss("Terrain");
        Assert.False(m.Valid(handle));
        Assert.AreEqual(Outcome.Lost, game.Result);
        Assert.AreEqual(Outcome.Lost, other.Result);
        m.Drain();
        Assert.AreEqual(Active, m.State("Audio"));
        Assert.AreEqual(Outcome.Granted, audio.Result);
        Assert.AreEqual(Absent, m.State("Game"));
        Assert.AreEqual(Absent, m.State("Terrain"));
    }
}
