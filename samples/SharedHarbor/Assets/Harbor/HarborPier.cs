using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using USceneGraph;
using USceneGraph.Unity;

namespace SharedHarbor
{
    /// <summary>東西の港を、共通地形が公開するそれぞれの係留地点に配置する。</summary>
    public sealed class HarborPier : SceneController
    {
        /// <summary>Terrain が公開した DockE または DockW への型付き参照。</summary>
        [SerializeField] private SerializedSceneRef<GameObject> berth = new();

        /// <summary>必須依存の位置を読み、港のコンテンツを表示前に移動する。</summary>
        /// <param name="activation">今回の起動で使用可能な必須依存の参照元。</param>
        /// <param name="lifetime">港が停止するときに取り消されるトークン。</param>
        /// <returns>表示を有効にする前の配置処理を表すタスク。</returns>
        /// <exception cref="MissingReferenceException">係留地点のハンドルが無効になった場合。</exception>
        public override Task InitializeAsync(SceneActivation activation, CancellationToken lifetime)
        {
            var handle = activation.Require(berth.Value);
            if (!handle.TryGet(out var anchor))
                throw new MissingReferenceException(berth.ExportId);

            var content = GetComponent<SceneEntry>().ContentRoot;
            content.transform.position = anchor.transform.position;
            return Task.CompletedTask;
        }
    }
}
