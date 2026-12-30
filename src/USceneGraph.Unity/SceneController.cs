using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace USceneGraph.Unity
{
    /// <summary>SceneEntry と同じルートに置き、Run に合わせてゲーム処理を開始、停止する任意のコントローラー。</summary>
    /// <remarks>ルートの Unity メッセージは Hold 中にも実行される。ライフサイクル処理内で他のシーンの追加取得を待たず、宣言済みの依存先を利用する。</remarks>
    [DisallowMultipleComponent, RequireComponent(typeof(SceneEntry))]
    public abstract class SceneController : MonoBehaviour
    {
        /// <summary>Run ごとに一度、初期化前にこのシーンで公開するオブジェクトを登録する。</summary>
        /// <param name="exports">今回の起動に対応する公開先。</param>
        [SceneLifecycle]
        public virtual void RegisterExports(SceneExports exports) { }

        /// <summary>コンテンツが無効な間に依存先を読み取り、初期状態を構築する。</summary>
        /// <param name="activation">今回の起動と宣言済みの依存先。</param>
        /// <param name="lifetime">起動の中止や稼働期間の終了を知らせるトークン。</param>
        /// <returns>コンテンツを有効にする前に完了させる初期化タスク。</returns>
        [SceneLifecycle]
        public virtual Task InitializeAsync(SceneActivation activation, CancellationToken lifetime) =>
            Task.CompletedTask;

        /// <summary>コンテンツが有効になった後に起動を完了する。この時点では公開物を外部から取得できない。</summary>
        /// <param name="activation">今回の起動情報。</param>
        /// <param name="lifetime">起動の中止や稼働期間の終了を知らせるトークン。</param>
        /// <returns>取得元にシーンを公開する前に完了させる起動タスク。</returns>
        [SceneLifecycle]
        public virtual Task ActivateAsync(SceneActivation activation, CancellationToken lifetime) =>
            Task.CompletedTask;

        /// <summary>外部の参照が失効した後、途中まで進んだ場合も含めて ActivateAsync の処理を片付ける。</summary>
        /// <param name="activation">停止する起動の情報。</param>
        /// <param name="cleanup">停止処理用のキャンセル要求。</param>
        /// <returns>コンテンツを無効にする前に完了させる停止タスク。</returns>
        [SceneLifecycle]
        public virtual Task DeactivateAsync(SceneActivation activation, CancellationToken cleanup) =>
            Task.CompletedTask;

        /// <summary>コンテンツを無効にした後、初期化途中で失敗した場合も含めて InitializeAsync の処理を片付ける。</summary>
        /// <param name="activation">終了する起動の情報。</param>
        /// <param name="cleanup">終了処理用のキャンセル要求。</param>
        /// <returns>この起動で初期化した状態の後処理を待つタスク。</returns>
        [SceneLifecycle]
        public virtual Task TerminateAsync(SceneActivation activation, CancellationToken cleanup) =>
            Task.CompletedTask;
    }
}
