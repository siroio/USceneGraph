using System;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;
using USceneGraph.Navigation;
using USceneGraph.Streaming;
using USceneGraph.Unity;

namespace USceneGraph.Fixtures
{
    // The same scenario runs under the PlayMode runner and in a standalone Player.
    public static class JourneySmoke
    {
        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        public static async Task RunAsync(UnitySceneHost host, int trips)
        {
            var baseline = SceneManager.sceneCount;
            int eastLoads = 0, audioLoads = 0, terrainLoads = 0, westLoads = 0;
            void Count(Scene scene, LoadSceneMode mode)
            {
                if (scene.path == Paths.East) eastLoads++;
                if (scene.path == Paths.West) westLoads++;
                if (scene.path == Paths.Terrain) terrainLoads++;
                if (scene.path == Paths.Audio) audioLoads++;
            }

            SceneManager.sceneLoaded += Count;
            try
            {
                var root = host.Runtime.Root;
                var panel = new VisualElement();
                var session = new Session("Lobby", new SceneKey[] { "Audio" });
                var home = new Screen<int>("Home", (c, v) => new ToolkitScreen(c, panel, new Label("Home " + v)),
                    root: true, session: session);
                var party = new Screen<int>("Party", (c, v) => new ToolkitScreen(c, panel, new Label("Party " + v)),
                    new SceneKey[] { "Terrain" }, session: session);
                var prompt = new Dialog<string, bool>("Confirm", (c, v) => new ToolkitScreen(c, panel, new Button { text = v }),
                    new SceneKey[] { "Terrain" });
                var nav = host.StartNavigation(new NavigationMap(new ScreenDefinition[] { home, party, prompt },
                    new Route(home, party)));
                var east = new WorldPoint(50, 10);
                var west = new WorldPoint(-50, 10);
                var world = host.StartWorld(new WorldIndex(new[] {
                    new WorldArea("A", 0, 0, 100, 100), new WorldArea("B", -100, 0, 0, 100)
                }), new WorldOptions { EnterRadius = 1, ExitRadius = 8, ExitGraceSeconds = 0 });

                var music = root.AcquireAsync("Audio", SceneMode.Run, "Music");
                var spawn = world.UpdateAsync(new[] { east }, 0);
                Require((await nav.ResetAsync(home, 7)).Succeeded, "Home");
                await Task.WhenAll(spawn, music);
                Require(world.IsAreaReady(east) && host.Runtime.Explain("Audio").Owners.Count == 2, "Spawn shared Audio");
                var quest = root.CreateChild("Quest");
                var pin = await world.PinAsync(quest, "A", SceneMode.Hold, "Return portal");
                var doorLease = await quest.AcquireAsync("A", SceneMode.Run, "Travel");
                var door = doorLease.Require<GameObject>("Door");
                Require(door.TryGet(out _), "Door activation");
                await doorLease.DisposeAsync();
                Require((await nav.PushAsync(party, 2)).Succeeded, "Party");
                var confirm = await nav.PresentAsync(quest, prompt, "Travel?");
                Require(confirm.Change.Succeeded, "Confirm");
                for (var i = 0; i < trips; i++)
                {
                    await world.UpdateAsync(new[] { west }, i * 2 + 1);
                    Require(world.IsAreaReady(west) && !world.IsVisible("A") && !door.TryGet(out _)
                        && host.Runtime.Explain("A").Target == SceneMode.Hold, "Quest retains inactive East");
                    await world.UpdateAsync(new[] { east }, i * 2 + 2);
                    Require(world.IsAreaReady(east) && pin.InstanceId == host.Runtime.Explain("A").InstanceId,
                        "Return to the same East");
                    Require(nav.Inspect().Entries.Single(e => e.HasInput).Screen == "Confirm" &&
                        panel.Children().Single(e => e.enabledSelf) is Button, "Only the modal receives input");
                }
                Require((await confirm.Ticket.ResolveAsync(true)).Succeeded &&
                    (await confirm.Ticket.Result).Value, "Answer delivered");

                var first = await nav.PresentAsync(quest, prompt, "Quest");
                var second = await nav.PresentAsync(root, prompt, "Nested");
                await quest.DisposeAsync();
                Require((await first.Ticket.Result).End == ModalEnd.OwnerEnded &&
                    (await second.Ticket.Result).End == ModalEnd.OwnerEnded, "Unwind nested prompts");
                await nav.WhenIdleAsync();
                Require((await nav.BackAsync()).Succeeded && panel.Children().Single(e => e.enabledSelf) is Label label
                    && label.text == "Home 7", "Back restores Home");

                var refused = await world.TransferAsync(0, west, 1, _ => throw new InvalidOperationException("Unsafe move"),
                    (_, _) => Task.FromResult(false));
                Require(refused.Status == TransferStatus.NotReady && world.IsAreaReady(east), "Keep previous floor");
                var moves = 0;
                var arrived = await world.TransferAsync(0, west, 1, _ => { moves++; return true; });
                Require(arrived.Arrived && moves == 1 && world.IsAreaReady(west), "Travel committed once");
                Require(audioLoads == 1 && eastLoads == 1 && terrainLoads == 1 && westLoads >= trips,
                    $"Duplicate load Audio={audioLoads} East={eastLoads} Terrain={terrainLoads} West={westLoads}");

                await Task.WhenAll(nav.DisposeAsync().AsTask(), world.DisposeAsync().AsTask());
                Require(panel.childCount == 0 && (await music).IsValid && SceneManager.GetSceneByPath(Paths.Audio).isLoaded,
                    "Only independent music remains");
                await (await music).DisposeAsync();
                await host.Runtime.WhenIdleAsync();
                Require(SceneManager.sceneCount == baseline && host.Navigation == null && host.World == null, "Journey leak");
                Debug.Log($"USG-TEST Journey trips={trips} Audio={audioLoads} East={eastLoads} Terrain={terrainLoads} " +
                    $"West={westLoads} moves={moves} leaks={SceneManager.sceneCount - baseline}");
            }
            finally { SceneManager.sceneLoaded -= Count; }
        }
    }
}
