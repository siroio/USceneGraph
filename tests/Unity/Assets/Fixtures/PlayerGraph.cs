using System;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UIElements;
using USceneGraph.Fixtures.Generated;
using USceneGraph.Navigation;
using USceneGraph.Unity;

namespace USceneGraph.Fixtures
{
    // The test project keeps the saved sample reachable for Mono and IL2CPP builds.
    public sealed class PlayerGraph : ScriptableObject
    {
        public SceneCatalogAsset catalog;

        public async Task VerifyAsync()
        {
            var panel = new VisualElement();
            await using (var demo = new JourneySession(catalog, panel))
            {
                await demo.StartAsync();
                var nav = demo.Host.Navigation;
                var home = nav.Inspect().Entries.Single().EntryId;
                if (!(await demo.PartyAsync()).Succeeded) throw new InvalidOperationException("Cannot open Party.");
                var dialog = await demo.AskAsync();
                if (!dialog.Change.Succeeded || !(await dialog.Ticket.ResolveAsync(true)).Succeeded ||
                    !(await dialog.Ticket.Result).Value) throw new InvalidOperationException("Missing typed dialog answer.");
                var battle = SceneBindings.Nav_Party.Next.To_Battle(demo.Program);
                if (!(await nav.PushAsync(battle, 1)).Succeeded) throw new InvalidOperationException("Cannot enter Battle.");
                bool prepared = false;
                var plan = TransitionRecipe.Cross.After(TransitionStep.Load, (intent, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    prepared = intent.BackSteps == 2 && intent.To == SceneBindings.Screen_Home(demo.Program);
                    return Task.CompletedTask;
                });
                var change = await nav.BackAsync(2, transition: new TransitionRequest(plan));
                if (!change.Succeeded || !prepared || nav.Inspect().Entries.Single().EntryId != home)
                    throw new InvalidOperationException("Failed generated Back(2): " + change);
                await demo.TravelAsync(JourneySession.West);
            }
            if (panel.childCount != 0) throw new InvalidOperationException("Generated view was not released.");
            Debug.Log("USG-TEST Generated navigation typed session, answer, Cross Back(2), world transfer and teardown");
        }
    }
}
