using System;
using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine.TestTools;
using USceneGraph.Unity.Editor;

namespace USceneGraph.Tests
{
    public sealed class GraphDemoTests
    {
        [UnityTest]
        public IEnumerator MenuCommandsReproduceWorldMapQuestAndIndependentAudio()
        {
            yield return new EnterPlayMode();
            yield return RunSteps();
            yield return new ExitPlayMode();
        }

        private static IEnumerator RunSteps()
        {
            var graph = new LiveGraph();

            IEnumerator Step(string command, Func<GraphDocument, bool> finished)
            {
                Assert.That(EditorApplication.ExecuteMenuItem("Tools/USceneGraph Demo/" + command), Is.True);
                double timeout = EditorApplication.timeSinceStartup + 15;
                do
                {
                    yield return null;
                    graph.Poll();
                } while (!finished(graph.Document) && EditorApplication.timeSinceStartup < timeout);
                Assert.That(finished(graph.Document), Is.True, command);
            }

            yield return Step("1 Start", doc =>
                doc?.Scenes["Audio"].State.Phase == ScenePhase.Active &&
                doc.Scenes["A"].State.Phase == ScenePhase.Active &&
                doc.Scenes["B"].State.Phase == ScenePhase.Active);
            Assert.That(Retention.Explain(graph.Document.Scenes["Terrain"]).Count, Is.EqualTo(3));
            yield return Step("2 Release World", doc => doc.Scenes["A"].State.Phase == ScenePhase.Held);
            Assert.That(graph.Document.Scenes["Terrain"].State.Phase, Is.EqualTo(ScenePhase.Active));
            yield return Step("3 Release Map", doc => doc.Scenes["Terrain"].State.Phase == ScenePhase.Held);
            Assert.That(Retention.Explain(graph.Document.Scenes["Terrain"]).Single().Path, Is.EqualTo("App/Quest → A → Terrain"));
            yield return Step("4 Release Quest", doc => doc.Scenes["Terrain"].State.Phase == ScenePhase.Absent);
            Assert.That(graph.Document.Scenes["A"].State.ObserverCount, Is.EqualTo(1));
            Assert.That(graph.Document.Scenes["Audio"].State.Phase, Is.EqualTo(ScenePhase.Active));
            yield return Step("5 Stop", doc => doc == null);
        }
    }
}
