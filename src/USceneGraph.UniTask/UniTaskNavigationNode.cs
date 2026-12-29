using System.Threading;
using System.Threading.Tasks;
using Cysharp.Threading.Tasks;

namespace USceneGraph.Navigation
{
    /// <summary>Game hooks can await UniTask directly. The host still supervises their lifetime and exceptions.</summary>
    public abstract class UniTaskNavigationNode : NavigationNode
    {
        protected virtual UniTask OnLoadAsync(CancellationToken token) => UniTask.CompletedTask;
        protected virtual UniTask OnInitializeAsync(CancellationToken token) => UniTask.CompletedTask;
        protected virtual UniTask OnUnloadAsync() => UniTask.CompletedTask;
        public sealed override Task LoadAsync(CancellationToken token) => OnLoadAsync(token).AsTask();
        public sealed override Task InitializeAsync(CancellationToken token) => OnInitializeAsync(token).AsTask();
        public sealed override Task UnloadAsync() => OnUnloadAsync().AsTask();
    }

    public abstract class UniTaskNavigationView : NavigationView
    {
        protected virtual UniTask OnOpenAsync(CancellationToken token) => UniTask.CompletedTask;
        protected virtual UniTask OnCloseAsync(CancellationToken token) => UniTask.CompletedTask;
        public sealed override Task OpenAsync(CancellationToken token) => OnOpenAsync(token).AsTask();
        public sealed override Task CloseAsync(CancellationToken token) => OnCloseAsync(token).AsTask();
    }
}
