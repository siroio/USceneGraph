using USceneGraph.Navigation;

namespace USceneGraph.Core.Tests;

[TestFixture]
public sealed class NavigationRoutingTests
{
    private sealed class Page : NavigationView
    {
        public override void SetInput(bool enabled) { }
        public override void SetVisible(bool visible) { }
        public override void Detach() { }
    }

    private static Screen<int> PageOf(string id, bool root = false, bool single = false) =>
        new(id, (_, _) => new Page(), root: root, singleInstance: single);

    private static void Ok(NavigationResult result) => Assert.That(result.Succeeded, result.ToString());

    [Test]
    public async Task ExplicitRoutesDoNotAccumulateSingletonsOverOneHundredLoops()
    {
        var home = PageOf("Home", true, true);
        var quest = PageOf("Quest");
        var party = PageOf("Party");
        var map = new NavigationMap([home, quest, party], new(home, quest), new(quest, party), new(party, home));
        await using var runtime = new TestLoader().Create();
        await using var host = new NavigationHost(runtime, map, new NavigationOptions { HistoryCapacity = 8 });
        Ok(await host.ResetAsync(home, 0));
        for (int i = 1; i <= 100; i++)
        {
            Ok(await host.PushAsync(quest, i));
            Ok(await host.PushAsync(party, i));
            Ok(await host.PushAsync(home, i));
        }
        Assert.That(host.Inspect().Entries, Has.Count.EqualTo(1));
        Assert.That((await host.BackAsync()).Status, Is.EqualTo(NavigationStatus.Unhandled));
    }

    [Test]
    public async Task StackIsFreeButTrimsOnlyTheCurrentTabAfterSuccessfulEntry()
    {
        var root = PageOf("Home", true);
        var menu = PageOf("Menu", true);
        var party = PageOf("Party");
        var fail = false;
        int last = 0;
        var quest = new Screen<int>("Quest", (_, x) =>
        {
            if (fail) throw new IOException();
            last = x;
            return new Page();
        });
        var dialog = new Dialog<int, bool>("Confirm", (_, _) => new Page());
        var map = new NavigationMap(RouterMode.Stack, [root, menu, quest, party, dialog], []);
        await using var runtime = new TestLoader().Create();
        await using var host = new NavigationHost(runtime, map);
        Assert.That(map.Allows(root, dialog) || map.Allows(dialog, quest) || map.Allows(root, PageOf("Party")), Is.False);
        Ok(await host.ResetAsync(root, 0));
        Ok(await host.PushAsync(quest, 1));
        Ok(await host.PushAsync(party, 2));
        fail = true;
        Assert.That((await host.PushAsync(quest, 3)).Status, Is.EqualTo(NavigationStatus.Failed));
        Assert.That(host.Inspect().Entries, Has.Count.EqualTo(3));
        fail = false;
        Ok(await host.SelectTabAsync("Menu", menu, 0));
        Ok(await host.PushAsync(quest, 4));
        Ok(await host.SelectTabAsync("Main", root, 0));
        Ok(await host.PushAsync(quest, 5));
        Assert.That(last, Is.EqualTo(5));
        Assert.That(host.Inspect().Entries, Has.Count.EqualTo(4));
        Ok(await host.BackAsync());
        Assert.That(host.Inspect().Entries.Single(s => s.HasInput).Screen, Is.EqualTo("Home"));
    }

    [Test]
    public async Task TreeShortcutsRespectAncestorsAndBackCreatesMissingParentsAndSkipsTransientOnes()
    {
        var title = PageOf("Title", true);
        var home = PageOf("Home");
        var quest = PageOf("Quest");
        var cutscene = PageOf("Intro");
        var battle = PageOf("Battle");
        int choice = 0;
        var top = new Screen<int>("Top", (_, n) => { choice = n; return new Page(); }, defaultArguments: () => 42);
        var map = new NavigationMap(RouterMode.Tree, [title, home, quest, top, cutscene, battle],
            [new(title, home), new(home, quest), new(home, top), new(top, cutscene), new(cutscene, battle)],
            [new(cutscene, backTarget: false), new(battle, shortcut: Shortcut.Scoped, scope: home),
             new(quest, shortcut: Shortcut.Global)]);
        await using var runtime = new TestLoader().Create();
        await using var host = new NavigationHost(runtime, map);
        Ok(await host.ResetAsync(title, 1));
        Assert.That((await host.PushAsync(battle, 5)).Status, Is.EqualTo(NavigationStatus.InvalidRoute));
        Ok(await host.PushAsync(quest, 1));
        Ok(await host.PushAsync(battle, 2));
        Assert.That(host.Inspect().Entries.Select(s => s.Screen), Is.EqualTo(new[] { "Title", "Home", "Top", "Intro", "Battle" }));
        Ok(await host.BackAsync());
        Assert.That(choice, Is.EqualTo(42));
        Ok(await host.BackAsync());
        Assert.That(host.Inspect().Entries.Single(s => s.HasInput).Screen, Is.EqualTo("Home"));
        Ok(await host.PushAsync(top, 77));
        Ok(await host.PushAsync(battle, 0));
        Ok(await host.BackAsync());
        Assert.That(choice, Is.EqualTo(77));
        Ok(await host.PushAsync(title, 2));
        Assert.That(host.Inspect().Entries, Has.Count.EqualTo(1));
    }

    [Test]
    public void TreeRejectsAmbiguousParentsForeignShortcutsAndCyclesAtBuildTime()
    {
        var root = PageOf("Root", true);
        var a = PageOf("A");
        var b = PageOf("B");
        Route[] routes = [new(root, a), new(a, b), new(b, a)];
        NavigationMap Build(params ScreenRule[] rules) => new(RouterMode.Tree, [root, a, b], routes, rules);
        Assert.Throws<ArgumentException>(() => Build());
        Assert.Throws<ArgumentException>(() => Build(new ScreenRule(a, parent: b)));
        Assert.Throws<ArgumentException>(() => Build(new(a, parent: root), new(b, shortcut: Shortcut.Scoped, scope: PageOf("A"))));
        Assert.Throws<ArgumentException>(() => Build(new(a, parent: root), new(b, parent: root)));
        Assert.That(Build(new ScreenRule(a, parent: root)).ParentOf(a), Is.SameAs(root));
    }
}
