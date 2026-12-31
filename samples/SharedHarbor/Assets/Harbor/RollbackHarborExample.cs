using System;
using System.Threading.Tasks;
using USceneGraph;
using USceneGraph.Multiplayer;
using USceneGraph.Unity;

namespace SharedHarbor
{
    /// <summary>遅れて届いた入力で西港への移動を取り消し、確定した移動だけを Unity に反映する例。</summary>
    public static class RollbackHarborExample
    {
        /// <summary>東港で開始し、最初の予測を修正した後で西港へ移動する。デモとは別に実行する。</summary>
        /// <param name="catalog">東港と西港が同じ地形を使うカタログ。</param>
        /// <param name="inspect">各段階の名前と、実際の保持状況を確認するためのランタイムを受け取る処理。</param>
        /// <returns>確定した移動と最後の解放を終えるまでのタスク。</returns>
        public static async Task RunAsync(SceneCatalogAsset catalog, Action<string, SceneRuntime> inspect)
        {
            await using var host = catalog.CreateHost();
            await using var ports = new SceneTimeline(host.Root, name: "Ports");
            ports.Set(100, "East");
            await ports.ConfirmThroughAsync(100);
            inspect("開始", host.Runtime);

            ports.Set(101, "West");
            ports.Release(102);
            inspect("移動と退出を予測", host.Runtime);

            ports.RollbackFrom(101);
            ports.Set(101, "East");
            await ports.ConfirmThroughAsync(102);
            inspect("東港に残る入力で再計算", host.Runtime);

            ports.Set(103, "West");
            await ports.ConfirmThroughAsync(103);
            inspect("西港への移動が確定", host.Runtime);

            ports.Release(104);
            await ports.ConfirmThroughAsync(104);
            inspect("退出が確定", host.Runtime);
        }
    }
}
