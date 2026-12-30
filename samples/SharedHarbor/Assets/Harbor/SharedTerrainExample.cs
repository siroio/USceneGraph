using System;
using System.Threading.Tasks;
using USceneGraph;
using USceneGraph.Unity;

namespace SharedHarbor
{
    /// <summary>二つの港から同じ地形を共有し、最後の所有者が返却した時点で解放する最小例。</summary>
    public static class SharedTerrainExample
    {
        /// <summary>東西の港を取得し、東、西の順に返却しながら地形の状態を通知する。</summary>
        /// <param name="catalog">East と West の必須依存に Terrain を登録したカタログ。</param>
        /// <param name="show">両方の取得後、東港の返却後、西港の返却後に順に呼ばれる処理。</param>
        /// <returns>二つの港の取得、返却、地形の状態通知が完了するまで待つタスク。</returns>
        /// <remarks>保持数は 2、1、0、物理シーン数は 1、1、0。Unity のメインスレッドで Bootstrap のデモとは別に実行すること。</remarks>
        public static async Task RunAsync(SceneCatalogAsset catalog, Action<SceneSnapshot> show)
        {
            await using var host = new UnitySceneHost(catalog.Build());
            var world = host.Runtime.Root.CreateChild("World");
            var map = host.Runtime.Root.CreateChild("Map");

            var east = await world.AcquireAsync("East", SceneMode.Run, "プレイヤーの現在地");
            var west = await map.AcquireAsync("West", SceneMode.Run, "地図で西港を表示");
            show(host.Runtime.Explain("Terrain"));

            await east.DisposeAsync();
            show(host.Runtime.Explain("Terrain"));

            await west.DisposeAsync();
            show(host.Runtime.Explain("Terrain"));
        }
    }
}
