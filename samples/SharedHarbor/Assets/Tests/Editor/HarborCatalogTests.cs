using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using USceneGraph;
using USceneGraph.Unity;
using USceneGraph.Unity.Editor;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace SharedHarbor.Tests
{
    public class HarborCatalogTests
    {
        private static SceneCatalogAsset Catalog =>
            AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>("Assets/Data/Harbor.asset");

        /// <summary>サンプルが使う Core と Unity Adapter の配布元を照合する。</summary>
        [Test]
        public void CoreAndAdapterUseTheSamePackage()
        {
            var package = PackageInfo.FindForAssembly(typeof(SceneCatalogAsset).Assembly);
            Assert.IsNotNull(package);
            Assert.AreEqual("com.siroio.uscenegraph", package.name);
            Assert.AreEqual(package.resolvedPath, PackageInfo.FindForAssembly(typeof(SceneRuntime).Assembly).resolvedPath);
            Debug.Log($"USG-TEST SharedHarbor UPM {package.name}@{package.version} source={package.source}");
        }

        [Test]
        public void PlayerShipsOnlyBootstrapAndGameScenes()
        {
            var game = Catalog.Build(includeDebug: false);
            Assert.IsFalse(game.Contains("DebugBuoys"));
            Assert.IsTrue(Catalog.Build(includeDebug: true).Contains("DebugBuoys"));
            var paths = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToList();
            Assert.AreEqual("Assets/Scenes/Bootstrap.unity", paths.First());
            CollectionAssert.AreEquivalent(game.LoadOrder.Select(key => game[key].AssetId), paths.Skip(1));

            var set = AssetDatabase.LoadAssetAtPath<SceneWorkset>("Assets/Data/Editor/HarborEditing.asset");
            Assert.AreEqual(Catalog, set.catalog);
            Assert.AreEqual("East", set.activeScene.name);
            CollectionAssert.AreEquivalent(new[] { "East", "West" }, set.scenes.Select(scene => scene.name));
            Assert.AreEqual("Preview", Catalog.testStartScene.name);
        }

        [Test]
        public void AddingTerrainToEastBackEdgeReportsCycle()
        {
            // 正常な定義は変更しない。複製にだけ Terrain → East を足して循環を作る。
            var copy = Object.Instantiate(Catalog);
            try
            {
                copy.scenes.Single(s => s.key == "Terrain").requires = new[] { "East" };
                var error = Assert.Throws<SceneCatalogException>(() => copy.Build());
                var cycle = error.Issues.Single(issue => issue.Code == "USG001");
                Assert.That(cycle.Path.Select(k => k.Value), Does.Contain("East").And.Contain("Terrain"));
            }
            finally { Object.DestroyImmediate(copy); }
        }
    }
}
