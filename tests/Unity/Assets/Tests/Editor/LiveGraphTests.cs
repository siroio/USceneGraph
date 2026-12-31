using System;
using System.Collections;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using USceneGraph.Fixtures;
using USceneGraph.Unity;
using USceneGraph.Unity.Editor;

namespace USceneGraph.Tests
{
    public sealed class LiveGraphTests
    {
        [UnityTest]
        public IEnumerator OneRetentionRouteTracksTheSameRequestAndExpiresWithoutBorrowingAnotherLease()
        {
            yield return new EnterPlayMode();
            var task = VerifySingleRoute();
            double end = EditorApplication.timeSinceStartup + 20;
            while (!task.IsCompleted && EditorApplication.timeSinceStartup < end) yield return null;
            Assert.That(task.IsCompleted, "single route stability");
            task.GetAwaiter().GetResult();
            yield return new ExitPlayMode();
        }

        private static async Task VerifySingleRoute()
        {
            var asset = AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>(Paths.GraphCatalog);
            await using var host = new UnitySceneHost(asset.Build());
            var graph = new LiveGraph();
            var scope = host.Runtime.Root.CreateChild("Quest");
            var first = scope.AcquireAsync("A", SceneMode.Hold, "first");
            var second = scope.AcquireAsync("A", SceneMode.Hold, "second");
            var west = scope.AcquireAsync("B", SceneMode.Run, "other area");
            var panel = new GraphPanel(_ => { }, _ => { }, () => { });
            panel.Mode(true, asset);
            void Sample(bool reset = false)
            {
                graph.Poll(host.Runtime.RuntimeId);
                panel.Display(graph.Document, reset);
            }
            Sample(true);
            panel.Browse(true);
            var list = panel.Q<GraphTable>();
            panel.FilterRows(GraphRowFilter.Pending);
            Assert.That(list.itemsSource.Cast<GraphNode>().Select(n => n.Key), Does.Contain("A"));
            Assert.That(graph.Document.Scenes["A"].Holdings, Does.Contain("App/Quest").And.Contain("(予約) ×2"));
            panel.FilterRows(GraphRowFilter.All);
            panel.Select("scene/A");
            var pending = Retention.Explain(graph.Document.Scenes["A"]).Single(r => r.Text.Contains("second"));
            Assert.That(pending.Pending);
            panel.TraceReason(pending);
            Assert.That(panel.ActiveRoute, Is.Not.Null, "select the pending request by its identity");
            Assert.That(panel.ActiveRoute.Pending);
            var pin1 = await first;
            var pin2 = await second;
            await west;
            Sample();
            Assert.That(panel.ActiveRoute, Is.Not.Null, "the pending request became a lease");
            Assert.That(panel.ActiveRoute.Pending, Is.False);
            Assert.That(panel.ActiveRoute.Text, Does.Contain("second"));
            Assert.That(panel.ActiveRoute.Links.Single().Demand.LeaseId, Is.EqualTo(pin2.LeaseId));
            panel.Select("scene/Terrain");
            var terrain = graph.Document.Scenes["Terrain"];
            var reasons = Retention.Explain(terrain);
            Assert.That(reasons.Count, Is.EqualTo(3));
            var latest = panel.Q<Button>("current");
            Assert.That(latest.text, Is.EqualTo("直近の Run　B"));
            Assert.That(latest.tooltip, Does.Contain("App/Quest → B").And.Contain("other area"));
            Assert.That(panel.Q<Label>("direct-count").text, Does.Contain("2 件"));
            Assert.That(panel.Q<Label>("shared-owner").text, Does.Contain("A 経由の 2 件"));
            Assert.That(panel.Q<Foldout>("retention-routes").text, Does.Contain("(3)"));
            panel.Select("scene/A");
            Assert.That(panel.Q<Label>("direct-count").text, Does.Contain("2 件"));
            Assert.That(panel.Q<Button>("direct-owner").text, Is.EqualTo("Quest ×2"));
            Assert.IsNull(panel.Q<Label>("shared-owner"));
            panel.Select("scene/Terrain");
            panel.TraceReason(reasons.Single(r => r.Text.Contains("second")));
            var canvas = panel.Q<GraphCanvas>();
            Assert.That(canvas.nodes.ToList().Select(n => n.name),
                Is.EquivalentTo(new[] { "scope/" + scope.ScopeId, "scene/A", "scene/Terrain" }));
            Assert.That(canvas.edges.ToList().Count, Is.EqualTo(2));
            Assert.That(canvas.edges.ToList().All(e => !e.tooltip.Contains("×")), Is.True);
            Assert.That(host.Runtime.Explain("A").Owners.Count, Is.EqualTo(2));
            panel.Navigate(panel.ActiveRoute.Origin.Id);
            Assert.That(panel.ActiveRoute, Is.Null);
            panel.ReturnTo(0);
            Assert.That(panel.ActiveRoute.Text, Does.Contain("second"));
            await pin2.DisposeAsync();
            Sample();
            Assert.That(panel.ActiveRoute, Is.Null, "do not silently switch to the first lease on the same path");
            panel.TraceReason(reasons.Single(r => r.Text.Contains("second")));
            Assert.That(panel.ActiveRoute, Is.Null, "ignore an expired reason still visible under the pointer");
            Assert.That(panel.SelectionId, Is.EqualTo("scene/Terrain"));
            Assert.That(canvas.nodes.ToList().Any(n => n.name == "scene/B"), "show the remaining routes");
            Assert.That(host.Runtime.Explain("A").Owners.Single().LeaseId, Is.EqualTo(pin1.LeaseId));
            panel.Browse(true);
            Assert.That(graph.Document.Scenes["A"].Holdings, Does.Contain("App/Quest").And.Not.Contain("予約"));
            panel.FilterRows(GraphRowFilter.Held);
            Assert.That(list.itemsSource.Cast<GraphNode>().Select(n => n.Key), Is.EquivalentTo(new[] { "A" }));
            panel.FilterRows(GraphRowFilter.Scopes);
            Assert.That(list.Count, Is.EqualTo(1));
            panel.Search("App/Quest");
            Assert.That(panel.SelectionId, Is.EqualTo("scope/" + scope.ScopeId));
            panel.FilterRows(GraphRowFilter.Present);
            Assert.That(list.itemsSource.Cast<GraphNode>().Select(n => n.Key), Is.EquivalentTo(new[] { "A", "B" }));
            Assert.That(panel.Q<Button>("add-rows").style.display.value, Is.EqualTo(DisplayStyle.None));
            await pin1.DisposeAsync();
            Sample();
            Assert.That(list.itemsSource.Cast<GraphNode>().Select(n => n.Key), Is.EquivalentTo(new[] { "B" }));
            Assert.That(panel.SelectionId, Is.EqualTo("scene/B"));
        }

        [UnityTest]
        public IEnumerator TwoHostsPendingRequestsTransitiveOwnersAndIsolationAreObservedWithoutAcquiring()
        {
            var wasEnabled = EditorSettings.enterPlayModeOptionsEnabled;
            var options = EditorSettings.enterPlayModeOptions;
            try
            {
                EditorSettings.enterPlayModeOptionsEnabled = true;
                EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload;
                yield return new EnterPlayMode(false);
                var work = VerifyLive();
                double end = EditorApplication.timeSinceStartup + 25;
                while (!work.IsCompleted && EditorApplication.timeSinceStartup < end) yield return null;
                Assert.That(work.IsCompleted, Is.True);
                work.GetAwaiter().GetResult();
                yield return new ExitPlayMode();
            }
            finally
            {
                EditorSettings.enterPlayModeOptions = options;
                EditorSettings.enterPlayModeOptionsEnabled = wasEnabled;
            }
        }

        private static async Task VerifyLive()
        {
            var asset = AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>(Paths.GraphCatalog);
            await using var host = new UnitySceneHost(asset.Build());
            await using var other = new UnitySceneHost(Paths.Catalog());
            var graph = new LiveGraph();
            var app = host.Runtime.Root;
            var quest = app.CreateChild("Quest");
            var world = app.CreateChild("World");
            var map = app.CreateChild("Map");
            var watcher = app.CreateChild("HUD");
            using var watch = watcher.Observe(new SceneRef<GameObject>("A", "Door"), _ => { }, () => { });
            var east = world.AcquireAsync("A", SceneMode.Run, "player");
            var pin = quest.AcquireAsync("A", SceneMode.Hold, "quest 42");
            var west = map.AcquireAsync("B", SceneMode.Run, "overview");
            graph.Poll(host.Runtime.RuntimeId);
            Assert.That(graph.RuntimeIds, Is.EquivalentTo(new[] { host.Runtime.RuntimeId, other.Runtime.RuntimeId }));
            var pending = graph.Document.Scenes["A"];
            Assert.That(pending.Incoming.Count(e => e.Pending), Is.EqualTo(2));
            Assert.That(Retention.Explain(pending).All(r => r.Pending), Is.True);
            await Task.WhenAll(east, pin, west);
            graph.Poll(other.Runtime.RuntimeId);
            Assert.That(graph.Document.Scopes, Is.Empty);
            var calls = host.Runtime.History().Count;
            Assert.That(graph.Poll(host.Runtime.RuntimeId), Is.True);
            Assert.That(graph.Poll(host.Runtime.RuntimeId), Is.False);
            Assert.That(host.Runtime.History().Count, Is.EqualTo(calls));
            Assert.That(graph.Document.Edges.Count(e => e.Kind == Relation.Read), Is.EqualTo(2));
            Assert.That(graph.Document.Edges.Count(e => e.Kind == Relation.Observe), Is.EqualTo(1));
            Assert.That(graph.Document.Edges.Single(e => e.Kind == Relation.Serialized).ExportId, Is.EqualTo("Door"));
            var terrain = graph.Document.Scenes["Terrain"];
            Assert.That(terrain.State.Owners.Count, Is.EqualTo(2));
            var filtered = new GraphLayout(graph.Document, new GraphQuery { Area = GraphArea.Owners }, terrain);
            Assert.That(filtered.Boxes.Keys.Select(n => n.Key),
                Is.EquivalentTo(new[] { "A", "B", "World", "Map", "Quest", "Terrain" }));
            Assert.That(filtered.Edges.All(e => e.Edge.Demand != null), Is.True);
            var dependenciesOnly = new GraphLayout(graph.Document,
                new GraphQuery { Claims = false, References = false }, terrain);
            Assert.That(dependenciesOnly.Boxes.Keys.All(n => !n.IsScope), Is.True);
            var paths = Retention.Explain(terrain);
            Assert.That(paths.Select(p => p.Path), Is.EquivalentTo(new[]
                { "App/Quest → A → Terrain", "App/World → A → Terrain", "App/Map → B → Terrain" }));
            Assert.That(paths.Any(p => p.Text.Contains("quest 42")), Is.True);
            await world.DisposeAsync();
            await map.DisposeAsync();
            graph.Poll(host.Runtime.RuntimeId);
            terrain = graph.Document.Scenes["Terrain"];
            Assert.That(terrain.State.Phase, Is.EqualTo(ScenePhase.Held));
            Assert.That(Retention.Explain(terrain).Single().Path, Is.EqualTo("App/Quest → A → Terrain"));
            await quest.DisposeAsync();
            graph.Poll(host.Runtime.RuntimeId);
            Assert.That(Retention.Explain(graph.Document.Scenes["A"]), Is.Empty, "HUD only observes");
            Assert.That(graph.Document.Scenes["A"].State.Phase, Is.EqualTo(ScenePhase.Absent));

            var fault = await app.AcquireAsync("A", SceneMode.Run, "fault");
            Assert.That(host.TryGetScene(fault.InstanceId, out var scene), Is.True);
            scene.GetRootGameObjects().Single().GetComponent<FixtureController>().FailOnceAt = "deactivate";
            try { await fault.DisposeAsync(); Assert.Fail("Expected cleanup error"); }
            catch (SceneCleanupException) { }
            graph.Poll(host.Runtime.RuntimeId);
            var blocker = Retention.Explain(graph.Document.Scenes["Terrain"]).Single();
            Assert.That(blocker.Path, Is.EqualTo("A → Terrain"));
            StringAssert.Contains("Injected: deactivate", blocker.Text);
            Assert.That(graph.Document.Scenes["A"].State.CanRetryCleanup, Is.True);
            await host.Runtime.RetryCleanupAsync(fault.InstanceId);
            await host.DisposeAsync();
            graph.Poll(host.Runtime.RuntimeId);
            Assert.That(graph.RuntimeIds, Is.EqualTo(new[] { other.Runtime.RuntimeId }));
            await other.DisposeAsync();
            graph.Poll();
            Assert.That(graph.RuntimeIds, Is.Empty);
            Assert.That(graph.Document, Is.Null);
        }
    }
}
