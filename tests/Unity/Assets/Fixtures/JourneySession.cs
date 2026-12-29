using System;
using System.Threading.Tasks;
using UnityEngine.UIElements;
using USceneGraph.Navigation;
using USceneGraph.Fixtures.Generated;
using USceneGraph.Streaming;
using USceneGraph.Unity;

namespace USceneGraph.Fixtures
{
    /// <summary>Sample bindings shared by the demo window and the integration tests.</summary>
    public sealed class JourneySession : IAsyncDisposable
    {
        public UnitySceneHost Host { get; }
        public NavigationProgram Program { get; }
        public SceneScope Quest { get; }
        public static readonly WorldPoint East = new(50, 0), West = new(-50, 0);
        private readonly VisualElement _screens;
        private readonly Label _log;
        private readonly NavigationRecovery _fallback;
        private bool _closed;

        public JourneySession(SceneCatalogAsset asset, VisualElement root)
        {
            var catalog = asset.Build();
            asset.navigation.Validate(catalog);
            var index = asset.world.Build();
            var views = new NavigationBindings();
            SceneBindings.BindSession_Lobby(views, null);
            SceneBindings.Nav_Home.Bind(views, Home);
            SceneBindings.Nav_Party.Bind(views, Party);
            SceneBindings.Nav_Battle.Bind(views, Battle);
            SceneBindings.Nav_Confirm.Bind(views, Confirm);
            Program = asset.navigation.Bind(views, catalog);
            root.Add(_screens = new VisualElement { name = "journey-screens" });
            root.Add(_log = new Label { enableRichText = false });
            Host = new UnitySceneHost(catalog);
            Quest = Host.Runtime.Root.CreateChild("Quest");
            _fallback = new NavigationRecovery(root, ResetAsync);
            var options = Program.Options;
            options.EmergencyDisplay = _fallback.Show;
            Host.StartNavigation(Program);
            Host.StartWorld(index, asset.world.Options());
        }

        public async Task StartAsync()
        {
            var music = Host.Runtime.Root.AcquireAsync("Audio", SceneMode.Run, "Music");
            var pin = Host.World.PinAsync(Quest, "A", SceneMode.Hold, "Portal");
            var move = Host.World.UpdateAsync(new[] { East }, 0);
            var home = ResetAsync();
            await Task.WhenAll(music, pin, move, home);
            Check(await home);
        }

        public Task<NavigationResult> ResetAsync() => Host.Navigation.ResetAsync(SceneBindings.Screen_Home(Program), 0,
            sessions: SessionValues.For(SceneBindings.Session_Lobby(Program), 1));
        public Task<NavigationResult> PartyAsync() => Host.Navigation.PushAsync(SceneBindings.Nav_Home.Next.To_Party(Program), 1);
        public Task<Presentation<bool>> AskAsync() =>
            Host.Navigation.PresentAsync(Quest, SceneBindings.Dialog_Confirm(Program),
                new SceneBindings.Nav_Confirm.Parameter { Question = "バトルに移動しますか？" });

        private async Task PromptAsync()
        {
            var prompt = await AskAsync();
            Check(prompt.Change);
            var result = await prompt.Ticket.Result;
            if (result.End == ModalEnd.Answered && result.Value && !_closed)
                Check(await Host.Navigation.PushAsync(SceneBindings.Nav_Party.Next.To_Battle(Program), 1));
        }

        public async Task TravelAsync(WorldPoint point)
        {
            var result = await Host.World.TransferAsync(0, point, 2, _ => true);
            if (!result.Arrived) throw new InvalidOperationException(result.Status.ToString());
            _log.text = point.X > 0 ? "東区画に到着" : "西区画に到着";
        }

        private static void Check(NavigationResult change)
        {
            if (!change.Succeeded) throw new InvalidOperationException(change.ToString());
        }

        private VisualElement Content(string title)
        {
            var page = new VisualElement();
            page.Add(new Label(title));
            return page;
        }

        private void Command(VisualElement page, string label, Func<Task> perform)
        {
            page.Add(new Button(async () =>
            {
                try { await perform(); }
                catch (Exception error) { if (!_closed) _log.text = error.Message; }
            }) { text = label });
        }

        private NavigationView Home(ScreenContext context, int arg)
        {
            var page = Content("ホーム");
            Command(page, "編成へ", async () => Check(await PartyAsync()));
            return new ToolkitScreen(context, _screens, page);
        }

        private NavigationView Party(ScreenContext context, int arg)
        {
            var page = Content("編成");
            var number = new IntegerField("選択中の編成")
                { value = context.TryRestore<int>("slot", out var value) ? value : arg };
            number.RegisterValueChangedCallback(e => context.Save("slot", e.newValue));
            page.Add(number);
            Command(page, "出撃を確認", PromptAsync);
            Command(page, "戻る", async () => Check(await context.Navigation.BackAsync()));
            return new PartyView(context, _screens, page, number);
        }

        private sealed class PartyView : ToolkitScreen
        {
            private readonly ScreenContext _context;
            private readonly IntegerField _number;

            internal PartyView(ScreenContext context, VisualElement parent, VisualElement page, IntegerField number)
                : base(context, parent, page)
            {
                _context = context;
                _number = number;
            }

            public override Task CloseAsync(System.Threading.CancellationToken token)
            {
                // Also capture a value set before the tree was attached to a panel.
                _context.Save("slot", _number.value);
                return Task.CompletedTask;
            }
        }

        private NavigationView Battle(ScreenContext context, int arg)
        {
            var page = Content("バトル");
            Command(page, "編成に戻る", async () => Check(await SceneBindings.Screen_Battle(Program).ReturnAsync(context, true)));
            return new ToolkitScreen(context, _screens, page);
        }

        private NavigationView Confirm(ScreenContext context, SceneBindings.Nav_Confirm.Parameter input)
        {
            var page = Content(input.Question);
            Command(page, "出撃", async () => Check(await context.AnswerAsync(true)));
            Command(page, "キャンセル", async () => Check(await context.AnswerAsync(false)));
            return new ToolkitScreen(context, _screens, page);
        }

        public async ValueTask DisposeAsync()
        {
            _closed = true;
            try { await Host.DisposeAsync(); }
            finally
            {
                _fallback.Dispose();
                _screens.RemoveFromHierarchy();
                _log.RemoveFromHierarchy();
            }
        }
    }
}
