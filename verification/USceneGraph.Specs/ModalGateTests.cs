namespace USceneGraph.Specs;

[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
internal sealed class ModalGateTests
{
    private readonly Scope _area = new("Area");
    private readonly Scope _ui = new("UI");
    private readonly ModalGate _gate = new();

    private Dialog Show(Scope owner)
    {
        var request = _gate.Begin(owner);
        Assert.NotNull(request);
        return _gate.Shown(request!)!;
    }

    [Test]
    public void VisibleDialogDoesNotKeepTheMutationGateWhileWaitingForAnswer()
    {
        var opening = _gate.Begin(_area);
        Assert.NotNull(opening);
        Assert.IsNull(_gate.Begin(_ui), "A competing or reentrant request must fail immediately");
        var dialog = _gate.Shown(opening!);
        Assert.NotNull(dialog);
        Assert.Null(dialog!.Result);
        Assert.AreSame(dialog, _gate.Top);
        Assert.True(_gate.Answer(dialog));
        Assert.AreEqual(Reply.Answered, dialog.Result);
        Assert.False(_gate.Answer(dialog));
        Assert.IsEmpty(_gate.Stack);
    }

    [Test]
    public void TwoIdenticalModalsAcceptOnlyTheTopTicketAndReturnFocus()
    {
        var first = Show(_area);
        var second = Show(_area);
        Assert.AreNotSame(first, second);
        Assert.False(_gate.Answer(first));
        Assert.True(_gate.Answer(second));
        Assert.AreSame(first, _gate.Top);
        Assert.True(_gate.Answer(first));
        Assert.That(_gate.Completed, Is.EqualTo(new[] { second, first }));
    }

    [Test]
    public void OwnerEndsWhileAnotherSceneIsPresentingAChild()
    {
        var outside = Show(_ui);
        var area = Show(new Scope("Quest", _area));
        var child = Show(_ui);
        var next = _gate.Begin(_ui);
        _gate.End(_area);
        Assert.False(_gate.Answer(child));
        Assert.IsNull(_gate.Shown(next!), "Never publish an orphaned child");
        Assert.AreSame(outside, _gate.Top);
        Assert.That(_gate.Completed, Is.EqualTo(new[] { child, area }));
        Assert.AreEqual(Reply.OwnerEnded, child.Result);
        Assert.AreEqual(Reply.OwnerEnded, area.Result);
        Assert.IsNull(_gate.Begin(_area));
        Assert.True(_gate.Answer(outside));
    }

    [Test]
    public void ARequiredSceneCanDisappearWhileTheRequesterIsStillAlive()
    {
        var scenes = new Model(OwnershipTests.Towns);
        var host = new Scope("App/Navigation");
        var view = scenes.Acquire(host, "A", Mode.Run);
        scenes.Drain();
        var baseDialog = Show(_ui);
        var first = Show(_area);
        var second = Show(_ui);
        scenes.ExternalLoss("Terrain");
        Assert.AreEqual(Outcome.Lost, view.Result);
        _gate.DependencyLost(first);
        _gate.DependencyLost(first);
        Assert.That(_gate.Completed, Is.EqualTo(new[] { second, first }));
        Assert.AreEqual(Reply.DependencyLost, first.Result);
        Assert.AreEqual(Reply.DependencyLost, second.Result);
        Assert.False(_gate.Answer(second));
        Assert.AreSame(baseDialog, _gate.Top);
        Assert.NotNull(Show(_area), "The requester is still alive");
    }

    [TestCase(true)]
    [TestCase(false)]
    public void EarliestCauseWinsWhenOwnerAndDependencyVanishDuringOpen(bool lossFirst)
    {
        var parent = Show(_area);
        var child = Show(_ui);
        var candidate = _gate.Begin(_ui)!;
        if (lossFirst) _gate.DependencyLost(parent);
        _gate.End(_area);
        if (!lossFirst) _gate.DependencyLost(parent);
        Assert.Null(_gate.Shown(candidate));
        Assert.That(_gate.Completed, Is.EqualTo(new[] { child, parent }));
        Assert.AreEqual(lossFirst ? Reply.DependencyLost : Reply.OwnerEnded, parent.Result);
        Assert.AreEqual(parent.Result, child.Result);
    }

    [Test]
    public void LateCallbacksAndFailedResetCannotReplaceOrAnswerTheNextDialog()
    {
        var old = _gate.Begin(_ui)!;
        var first = _gate.Shown(old)!;
        _gate.Reset(committed: false);
        Assert.AreSame(first, _gate.Top);
        Assert.Null(first.Result);
        _gate.Reset(committed: true);
        Assert.AreEqual(Reply.Dismissed, first.Result);
        var next = _gate.Begin(_ui)!;
        Assert.IsNull(_gate.Shown(old));
        var current = _gate.Shown(next)!;
        Assert.False(_gate.Answer(first));
        Assert.True(_gate.Answer(current));
        Assert.That(_gate.Completed, Is.EqualTo(new[] { first, current }));
    }
}
