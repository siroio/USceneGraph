using System.Collections;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using USceneGraph.Fixtures;
using USceneGraph.Streaming;
using USceneGraph.Unity;

namespace USceneGraph.Tests
{
    public sealed partial class AdditiveTests
    {
        [UnityTest]
        public IEnumerator ModalAndTravelShareAdditiveScenes() => Await(JourneySmoke.RunAsync(_host, 4));

        [UnityTest]
        public IEnumerator ObserverSamplesTransformAndDisabledObserverLetsGo() => Await(CheckObservers());

        private async Task CheckObservers()
        {
            var player = new GameObject("Observer");
            var map = ScriptableObject.CreateInstance<WorldMapAsset>();
            try
            {
                map.areas = new[]
                {
                    new WorldMapAsset.Area { key = "A", bounds = new Rect(0, 0, 100, 100) },
                    new WorldMapAsset.Area { key = "B", bounds = new Rect(-100, 0, 100, 100) }
                };
                map.enterRadius = 1;
                map.exitRadius = 3;
                map.exitGraceSeconds = 30;
                var east = new Vector3(40, 3, 5);
                var west = new Vector3(-40, 8, 5);
                player.transform.position = east;
                var observers = player.AddComponent<WorldObservers>();
                observers.Configure(map, player.transform);
                var stream = observers.Bind(_host);
                await observers.SampleAsync();
                Assert.That(stream.IsAreaReady(WorldMapAsset.Point(east)));
                var denied = await observers.TransferAsync(0, west, 2, (_, _) => Task.FromResult(false));
                Assert.That(denied.Status, Is.EqualTo(TransferStatus.NotReady));
                Assert.That(player.transform.position, Is.EqualTo(east));
                Assert.That((await observers.TransferAsync(0, west, 2)).Arrived);
                Assert.That(player.transform.position, Is.EqualTo(west));
                Assert.That(stream.IsAreaReady(WorldMapAsset.Point(west)));
                observers.enabled = false;
                await stream.WhenIdleAsync();
                Assert.That(stream.Inspect().Areas, Is.Empty);
                await observers.UnbindAsync();
                Assert.That(_host.World, Is.Null);
            }
            finally
            {
                Object.Destroy(player);
                Object.Destroy(map);
            }
        }
    }
}
