using static USceneGraph.Specs.Mode;
using static USceneGraph.Specs.Phase;

namespace USceneGraph.Specs;

internal sealed class ProtocolTests
{
    [Test]
    public void RejectsOnlyClosingEdgeAndShowsRealWaitPath()
    {
        var waits = new WaitGraph();
        using var a = waits.Enter("UI", "SceneA");
        using var b = waits.Enter("SceneA", "Dialog");
        using var rejected = waits.Enter("Dialog", "UI");
        Assert.AreEqual("USG008", rejected.Error?.Code);
        Assert.That(rejected.Error?.Path, Is.EqualTo(new[] { "Dialog", "UI", "SceneA", "Dialog" }));
        b.Dispose();
        using var reverse = waits.Enter("SceneA", "Dialog");
        Assert.IsNull(reverse.Error, "Rejected edge must not alter the graph");
        a.Dispose();
        using var retry = waits.Enter("Dialog", "UI");
        Assert.IsNull(retry.Error);
    }

    [Test]
    public void ParallelWaitsHaveIndependentTokensAndSelfWaitIsRejected()
    {
        var waits = new WaitGraph();
        using var self = waits.Enter("A", "A");
        Assert.AreEqual("USG008", self.Error?.Code);
        using var first = waits.Enter("A", "B");
        using var second = waits.Enter("A", "B");
        first.Dispose();
        first.Dispose();
        using var conflict = waits.Enter("B", "A");
        Assert.NotNull(conflict.Error);
        second.Dispose();
        using var safe = waits.Enter("B", "A");
        Assert.IsNull(safe.Error);
    }

    [Test]
    public void SameNumbersFromOtherRuntimeAreNotValidHandlesOrCompletions()
    {
        var a = new Model(OwnershipTests.Towns);
        var b = new Model(OwnershipTests.Towns);
        var first = a.Acquire(new Scope("First"), "Audio", Run);
        b.Acquire(new Scope("Second"), "Audio", Run);
        Assert.False(a.Complete(b.Operations.Single()));
        a.Drain();
        b.Drain();
        Assert.False(b.Valid(a.Resolve(first)!.Value));
    }

    [Test]
    public void PlayEndingCannotWithdrawTheRunUsedByAnOutgoingView()
    {
        var m = new Model(OwnershipTests.Towns);
        var app = new Scope("App");
        var play = new Scope("Play", app);
        var host = new Scope("Navigation", app);
        var player = m.Acquire(play, "A", Run);
        var screen = m.Acquire(new Scope("OldView", host), "A", Run);
        var title = m.Acquire(new Scope("Title", host), "B", Run);
        m.Drain();
        var handoff = new Handoff(m, screen, title);
        handoff.Finish("open");
        handoff.Finish("close");
        m.Close(play);
        Assert.AreEqual(Outcome.Released, player.Result);
        Assert.IsNotNull(m.Resolve(screen));
        Assert.AreEqual(1, m.Owners("A"));
        handoff.Terminated();
        m.Drain();
        Assert.AreEqual(Absent, m.State("A"));
        Assert.IsNotNull(m.Resolve(title));
    }

    [Test]
    public void ReplacingAnEntryWithAnotherOfTheSameSceneKeepsOneInstance()
    {
        var m = new Model(OwnershipTests.Towns);
        var from = m.Acquire(new Scope("Detail#1"), "A", Run);
        var to = m.Acquire(new Scope("Detail#2"), "A", Run);
        m.Drain();
        var handoff = new Handoff(m, from, to);
        handoff.Finish("close");
        handoff.Finish("open");
        Assert.AreEqual(2, m.Owners("A"));
        Assert.AreEqual(1, m.Owners("Terrain"));
        handoff.Terminated();
        Assert.AreEqual(1, m.Owners("A"));
        Assert.AreEqual(1, m.Loads("A"));
        Assert.AreEqual(Outcome.Released, from.Result);
        Assert.NotNull(m.Resolve(to));
        Assert.That(m.Operations, Is.Empty);
    }

    [Test]
    public void AnOldOperationWithAnUnknownKeyCannotBreakTheNewRuntime()
    {
        var old = new Model("version 1\nscene OldKey");
        old.Acquire(new Scope("Old"), "OldKey", Run);
        var current = new Model(OwnershipTests.Towns);
        Assert.False(current.Complete(old.Operations.Single()));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void PreloadEvictionCannotStopOutgoingViewBeforeTerminate(bool openFirst)
    {
        var m = new Model(OwnershipTests.Towns);
        var cache = new Scope("Preload");
        var ui = new Scope("Navigation");
        m.Acquire(cache, "A", Hold);
        m.Drain();
        var from = m.Acquire(ui, "A", Run);
        var to = m.Acquire(ui, "B", Run);
        m.Drain();
        var transition = new Handoff(m, from, to);
        m.Close(cache);
        transition.Finish(openFirst ? "open" : "close");
        Assert.AreSame(from, transition.Current);
        Assert.AreEqual(Active, m.State("A"));
        transition.Finish(openFirst ? "close" : "open");
        Assert.AreSame(to, transition.Current);
        Assert.AreEqual(Active, m.State("A"), "Keep Run through Terminate");
        transition.Terminated();
        m.Drain();
        Assert.AreEqual(Absent, m.State("A"));
        Assert.AreEqual(Active, m.State("Terrain"));
        Assert.AreEqual(1, m.Loads("A"));
        Assert.AreEqual(1, m.Loads("Terrain"));
    }

    [TestCase("open")]
    [TestCase("close")]
    public void AFailedBranchWaitsForItsSiblingBeforeDiscardingTheDestination(string failed)
    {
        var m = new Model(OwnershipTests.Towns);
        var ui = new Scope("Navigation");
        var a = m.Acquire(ui, "A", Run);
        var b = m.Acquire(ui, "B", Run);
        m.Drain();
        var t = new Handoff(m, a, b);
        t.Finish(failed, false);
        Assert.AreEqual(Active, m.State("B"));
        t.Finish(failed == "open" ? "close" : "open");
        t.Terminated();
        m.Drain();
        Assert.AreSame(a, t.Current);
        Assert.AreEqual(Active, m.State("A"));
        Assert.AreEqual(Absent, m.State("B"));
    }

    [Test]
    public void CloseAndOpenMustBothCompleteBeforeCleanupAndLateSignalsAreHarmless()
    {
        var m = new Model(OwnershipTests.Towns);
        var ui = new Scope("Navigation");
        var a = m.Acquire(ui, "A", Run);
        var b = m.Acquire(ui, "B", Run);
        m.Drain();
        var t = new Handoff(m, a, b);
        t.Finish("open");
        t.Finish("open");
        Assert.Throws<InvalidOperationException>(() => t.Terminated());
        t.Finish("close");
        t.Finish("open", false);
        t.Terminated();
        t.Terminated();
        Assert.AreSame(b, t.Current);
        Assert.AreEqual(Outcome.Granted, b.Result);
    }
}
