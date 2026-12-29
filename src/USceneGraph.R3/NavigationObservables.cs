using System;
using global::R3;

namespace USceneGraph.Navigation
{
    /// <summary>Cold event subscriptions. They end at host shutdown or when the subscription is disposed.</summary>
    public static class NavigationObservables
    {
        public static Observable<NavigationEvent> Transitions(this NavigationHost host)
        {
            if (host == null) throw new ArgumentNullException(nameof(host));
            return Observable.FromEvent<NavigationEvent>(
                handler => host.Transition += handler, handler => host.Transition -= handler, host.Lifetime);
        }

        public static Observable<NodeEvent> NodeEvents(this NavigationHost host)
        {
            if (host == null) throw new ArgumentNullException(nameof(host));
            return Observable.FromEvent<NodeEvent>(
                handler => host.Lifecycle += handler, handler => host.Lifecycle -= handler, host.Lifetime);
        }
    }
}
