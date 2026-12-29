using USceneGraph.Navigation;

namespace USceneGraph.Core.Tests;

public sealed partial class NavigationTests
{
    private sealed class Fade : ITransitionEffect
    {
        public readonly List<string> Calls = new();
        public Func<CancellationToken, Task>? Cover, Reveal;
        public void Begin(NavigationIntent info) => Calls.Add("begin " + info.To.Id);
        public Task CoverAsync(CancellationToken token) { Calls.Add("cover"); return Cover?.Invoke(token) ?? Task.CompletedTask; }
        public Task RevealAsync(CancellationToken token) { Calls.Add("reveal"); return Reveal?.Invoke(token) ?? Task.CompletedTask; }
        public void Update(float deltaTime) => Calls.Add("tick");
        public void Finish() => Calls.Add("finish");
    }

    [Test]
    public async Task OutInFitsWithoutSimultaneousResidencyAndRebuildsStateOnFailure()
    {
        var fade = new Fade();
        await Configure(new NavigationOptions
        {
            MaxResidentMiB = 12, ResolveTransition = i => i.To == _battle ? TransitionRecipe.OutIn : null,
            CreateEffect = i => i.To == _battle ? fade : null
        }, Priced());
        Ok(await _host.ResetAsync(_home, 0));
        Ok(await _host.PushAsync(_party, 0));
        var first = Active;
        first.Context.Save("team", 9);
        bool sawRelease = false;
        _loader.Loading = (req, _) =>
        {
            if (req.InstanceId.Key != (SceneKey)"B") return Task.CompletedTask;
            sawRelease = first.Disposed && _runtime.Explain("A").Phase == ScenePhase.Absent;
            return Task.FromException(new IOException("battle unavailable"));
        };
        Assert.That((await _host.PushAsync(_battle, 0)).Status, Is.EqualTo(NavigationStatus.Failed));
        Assert.That(sawRelease);
        Assert.That(fade.Calls, Is.EqualTo(new[] { "begin Battle", "cover", "finish" }));
        Assert.That(Active.Context.EntryId, Is.EqualTo(first.Context.EntryId));
        Assert.That(Active.Context.TryRestore<int>("team", out var team) && team == 9);
        Assert.That(_host.Inspect().Entries, Has.Count.EqualTo(2));
        _loader.Loading = null;
        Ok(await _host.PushAsync(_battle, 1));
        Assert.That(fade.Calls.TakeLast(4), Is.EqualTo(new[] { "begin Battle", "cover", "reveal", "finish" }));
        Assert.That(_host.Inspect().Entries, Has.Count.EqualTo(3));
    }

    [Test]
    public async Task OutInNeverEvictsAnotherOwnerOrUnloadsSharedSession()
    {
        await Configure(new NavigationOptions { Order = TransitionOrder.OutIn, MaxResidentMiB = 12 }, Priced());
        Ok(await _host.ResetAsync(_home, 0));
        var audio = _runtime.Explain("Audio").Owners.Single().LeaseId;
        Ok(await _host.PushAsync(_party, 0));
        Assert.That(_runtime.Explain("Audio").Owners.Single().LeaseId, Is.EqualTo(audio));
        var before = Active;
        await using var other = await _runtime.Root.AcquireAsync("A", SceneMode.Run, "World");
        Assert.That((await _host.PushAsync(_battle, 1)).Status, Is.EqualTo(NavigationStatus.BudgetExceeded));
        Assert.That(other.IsValid);
        Assert.That(Active, Is.SameAs(before));
        Assert.That(before.Disposed, Is.False);
        Assert.That(_host.Inspect().Entries.Single(s => s.HasInput).Screen, Is.EqualTo("Party"));
        Assert.That(_loader.Count("B"), Is.Zero);
    }

    [Test]
    public async Task CrossCoversWhileLoadingAndRevealsWhileOpening()
    {
        using var cover = new Gate();
        using var reveal = new Gate();
        using var load = new Gate();
        var fade = new Fade { Cover = _ => cover.Wait(), Reveal = _ => reveal.Wait() };
        await Configure(new NavigationOptions { Order = TransitionOrder.Cross, CreateEffect = i => i.To == _party ? fade : null });
        Ok(await _host.ResetAsync(_home, 0));
        var old = Active;
        _loader.Loading = (req, _) => req.InstanceId.Key == (SceneKey)"A" ? load.Wait() : Task.CompletedTask;
        var push = _host.PushAsync(_party, 4);
        await Task.WhenAll(cover.Entered, load.Entered);
        _host.Tick(0.01f);
        Assert.That(old.Input, Is.False);
        cover.Open();
        load.Open();
        await reveal.Entered;
        Assert.That(old.Disposed, Is.False);
        Assert.That(_views.Last().Visible);
        reveal.Open();
        Ok(await push);
        Assert.That(fade.Calls, Is.EqualTo(new[] { "begin Party", "cover", "tick", "reveal", "finish" }));
        Assert.That(old.Disposed);
    }

    [Test]
    public async Task CancelAfterOutInReleaseReopensPreviousWithoutReusingCancelledToken()
    {
        using var stop = new CancellationTokenSource();
        await Configure(new NavigationOptions { Order = TransitionOrder.OutIn });
        Ok(await _host.ResetAsync(_home, 0));
        var previous = Active;
        _create = c => new View(c) { Open = _ => { stop.Cancel(); return Task.CompletedTask; } };
        Assert.That((await _host.PushAsync(_party, 1, stop.Token)).Status, Is.EqualTo(NavigationStatus.Cancelled));
        Assert.That(previous.Disposed);
        Assert.That(Active.Context.EntryId, Is.EqualTo(previous.Context.EntryId));
        Assert.That(_host.Inspect().Emergency, Is.False);
    }

    [Test]
    public void InvalidRecipesAreRejectedBeforeAnyScreenCanBeReleased()
    {
        Assert.Throws<ArgumentException>(() => new TransitionRecipe(TransitionStep.Close, TransitionStep.Open, TransitionStep.Load));
        Assert.Throws<ArgumentException>(() => new TransitionRecipe(TransitionStep.Cover, TransitionStep.Close,
            TransitionStep.Release | TransitionStep.Load, TransitionStep.Open, TransitionStep.Reveal));
        Assert.Throws<ArgumentException>(() => new TransitionRecipe(TransitionStep.Cover, TransitionStep.Close,
            TransitionStep.Load, TransitionStep.Open, TransitionStep.Open, TransitionStep.Reveal));
    }

    [Test]
    public async Task AnimationTokensEndAtTheirOwnBoundaryIncludingFailedOpenAndRestore()
    {
        var animations = new List<CancellationToken>();
        Task Record(CancellationToken token) { animations.Add(token); return Task.CompletedTask; }
        _create = context => new View(context) { Open = Record, Close = Record, Restore = Record };
        Ok(await _host.ResetAsync(_home, 0));
        var active = Active.Context.ActiveToken;
        Assert.That(animations.Single().IsCancellationRequested, Is.True);
        Assert.That(active.IsCancellationRequested, Is.False);
        _create = context => new View(context) { Open = token => { animations.Add(token); return Error(token); } };
        Assert.That((await _host.PushAsync(_party, 0)).Status, Is.EqualTo(NavigationStatus.Failed));
        Assert.That(animations.Distinct().Count(), Is.EqualTo(4));
        Assert.That(animations.All(token => token.IsCancellationRequested), Is.True);
        Assert.That(active.IsCancellationRequested, Is.True);
        Assert.That(Active.Context.ActiveToken.IsCancellationRequested, Is.False);
    }

    [Test]
    public async Task CustomOrderCanFinishOpeningBeforeClosingAndMustKeepInputWithheld()
    {
        var order = new List<string>();
        var fade = new Fade();
        var custom = new TransitionRecipe(TransitionStep.Load | TransitionStep.Cover, TransitionStep.Open,
            TransitionStep.Close, TransitionStep.Reveal);
        await Configure(new NavigationOptions
        {
            ResolveTransition = intent => intent.To == _party ? custom : null,
            CreateEffect = intent => intent.To == _party ? fade : null
        });
        Ok(await _host.ResetAsync(_home, 0));
        Active.Close = _ => { order.Add("close"); return Task.CompletedTask; };
        _create = context => new View(context)
        {
            Open = _ =>
            {
                Assert.That(_views.Any(view => view.Input), Is.False);
                order.Add("open");
                return Task.CompletedTask;
            }
        };
        Ok(await _host.PushAsync(_party, 1));
        Assert.That(order, Is.EqualTo(new[] { "open", "close" }));
        Assert.That(fade.Calls, Is.EqualTo(new[] { "begin Party", "cover", "reveal", "finish" }));
        Assert.That(Active.Context.ActiveToken.IsCancellationRequested, Is.False);
    }
}
