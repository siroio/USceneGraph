using System;
using global::R3;

namespace USceneGraph.Navigation
{
    /// <summary>R3 で遷移とノードのイベントを購読する拡張。購読を破棄するかホストが終了すると通知が止まる。</summary>
    public static class NavigationObservables
    {
        /// <summary>購読ごとに遷移イベントの受信を開始する。</summary>
        /// <param name="host">監視するホスト。</param>
        /// <returns>購読後に発生した遷移イベントの列。</returns>
        public static Observable<NavigationEvent> Transitions(this NavigationHost host)
        {
            if (host == null) throw new ArgumentNullException(nameof(host));
            return Observable.FromEvent<NavigationEvent>(
                handler => host.Transition += handler, handler => host.Transition -= handler, host.Lifetime);
        }

        /// <summary>画面とセッションのライフサイクルを購読する。</summary>
        /// <param name="host">監視するホスト。</param>
        /// <returns>購読後に発生した各処理の開始と終了の通知。</returns>
        public static Observable<NodeEvent> NodeEvents(this NavigationHost host)
        {
            if (host == null) throw new ArgumentNullException(nameof(host));
            return Observable.FromEvent<NodeEvent>(
                handler => host.Lifecycle += handler, handler => host.Lifecycle -= handler, host.Lifetime);
        }
    }
}
