using System;
using System.Collections;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using USceneGraph.Fixtures;
using USceneGraph.Unity;
using USceneGraph.Unity.Editor;

namespace USceneGraph.Tests
{
    public sealed class LiveGraphTests
    {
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
