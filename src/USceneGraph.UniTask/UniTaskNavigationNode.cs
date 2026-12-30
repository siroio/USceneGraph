using System.Threading;
using System.Threading.Tasks;
using Cysharp.Threading.Tasks;

namespace USceneGraph.Navigation
{
    /// <summary>画面やセッションの非同期処理を UniTask で実装できる基底クラス。処理の寿命と例外はホストが管理する。</summary>
    public abstract class UniTaskNavigationNode : NavigationNode
    {
        /// <summary>利用する資源のロードを実装する。</summary>
        /// <param name="token">ロードの中止または資源の利用終了を知らせるトークン。</param>
        /// <returns>初期化に先立って待機するロード処理。</returns>
        protected virtual UniTask OnLoadAsync(CancellationToken token) => UniTask.CompletedTask;

        /// <summary>ロード完了後の初期化を実装する。</summary>
        /// <param name="token">初期化の中止または終了を知らせるトークン。</param>
        /// <returns>ノードを有効にする前に完了させる初期化処理。</returns>
        protected virtual UniTask OnInitializeAsync(CancellationToken token) => UniTask.CompletedTask;

        /// <summary>ロードした資源の解放を実装する。</summary>
        /// <returns>取得した資源の後処理。</returns>
        protected virtual UniTask OnUnloadAsync() => UniTask.CompletedTask;

        /// <summary>OnLoadAsync の完了と失敗をホストに伝える。</summary>
        /// <param name="token">ロードの有効期間。</param>
        /// <returns>ホストが待機できる形式に変換した読み込みタスク。</returns>
        public sealed override Task LoadAsync(CancellationToken token) => OnLoadAsync(token).AsTask();

        /// <summary>OnInitializeAsync の完了と失敗をホストに伝える。</summary>
        /// <param name="token">初期化した状態の有効期間。</param>
        /// <returns>ホストが待機できる形式に変換した初期化タスク。</returns>
        public sealed override Task InitializeAsync(CancellationToken token) => OnInitializeAsync(token).AsTask();

        /// <summary>OnUnloadAsync の完了と失敗をホストに伝える。</summary>
        /// <returns>ホストが待機できる形式に変換した解放タスク。</returns>
        public sealed override Task UnloadAsync() => OnUnloadAsync().AsTask();
    }

    /// <summary>画面の開閉演出を UniTask で実装するための基底ビュー。</summary>
    public abstract class UniTaskNavigationView : NavigationView
    {
        /// <summary>開く演出を実装する。</summary>
        /// <param name="token">演出のキャンセル要求。</param>
        /// <returns>ビューの表示開始時に完了を待つ演出。</returns>
        protected virtual UniTask OnOpenAsync(CancellationToken token) => UniTask.CompletedTask;

        /// <summary>閉じる演出を実装する。</summary>
        /// <param name="token">演出のキャンセル要求。</param>
        /// <returns>ビューを閉じる前に完了を待つ演出。</returns>
        protected virtual UniTask OnCloseAsync(CancellationToken token) => UniTask.CompletedTask;

        /// <summary>開く演出の完了と失敗をホストに伝える。</summary>
        /// <param name="token">演出のキャンセル要求。</param>
        /// <returns>ホストが待機できる形式に変換した開始演出のタスク。</returns>
        public sealed override Task OpenAsync(CancellationToken token) => OnOpenAsync(token).AsTask();

        /// <summary>閉じる演出の完了と失敗をホストに伝える。</summary>
        /// <param name="token">演出のキャンセル要求。</param>
        /// <returns>ホストが待機できる形式に変換した終了演出のタスク。</returns>
        public sealed override Task CloseAsync(CancellationToken token) => OnCloseAsync(token).AsTask();
    }
}
