using System;
using System.Threading;

namespace USceneGraph
{
    internal abstract class SceneObserver : IDisposable
    {
        internal readonly SceneScope Owner;
        internal readonly SceneKey Key;
        internal readonly string Id;
        private int _disposed;

        protected SceneObserver(SceneScope owner, SceneKey key, string id)
        {
            Owner = owner;
            Key = key;
            Id = id;
        }

        internal bool Open => Volatile.Read(ref _disposed) == 0 && Owner.IsOpen;
        internal abstract Type Contract { get; }
        internal abstract void Available(SceneExport export);
        internal abstract void Lost(SceneExport export);
        internal void Close() => Interlocked.Exchange(ref _disposed, 1);

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) Owner.Runtime.Unsubscribe(this);
        }
    }

    internal sealed class SceneObserver<T> : SceneObserver where T : class
    {
        private readonly Action<SceneHandle<T>> _available;
        private readonly Action _lost;
        private SceneExport? _current;

        internal SceneObserver(SceneScope owner, SceneRef<T> reference, Action<SceneHandle<T>> available, Action lost)
            : base(owner, reference.Key, reference.ExportId)
        {
            _available = available;
            _lost = lost;
        }

        internal override Type Contract => typeof(T);
        internal override void Available(SceneExport export)
        {
            if (!Open || _current != null || !(export is SceneExport<T> typed)) return;
            var handle = new SceneHandle<T>(typed, () => Open);
            if (!handle.TryGet(out _)) return;
            _current = export;
            _available(handle);
        }

        internal override void Lost(SceneExport export)
        {
            if (!Open || export != _current) return;
            _current = null;
            _lost();
        }
    }

    public sealed partial class SceneRuntime
    {
        internal void Subscribe(SceneObserver observer)
        {
            if (!observer.Owner.IsOpen) throw new ObjectDisposedException(observer.Owner.Path);
            if (!_nodes.TryGetValue(observer.Key, out var node))
                throw new ArgumentException("Unknown scene " + observer.Key, nameof(observer));
            Post(() =>
            {
                if (!observer.Open) return;
                node.Observers.Add(observer);
                observer.Owner.Observers.Add(observer);
                if (node.Phase == ScenePhase.Active && node.Activation != null &&
                    node.Activation.Exports.TryGetValue(observer.Id, out var export))
                    Notify(observer, export, true);
            });
        }

        internal void Unsubscribe(SceneObserver observer) => Post(() => DetachObserver(observer));

        private void DetachObserver(SceneObserver observer)
        {
            observer.Close();
            observer.Owner.Observers.Remove(observer);
            _nodes[observer.Key].Observers.Remove(observer);
        }

        private void Publish(Node node)
        {
            foreach (var observer in node.Observers)
                if (node.Activation!.Exports.TryGetValue(observer.Id, out var export))
                    Notify(observer, export, true);
        }

        private void Withdraw(Node node, SceneExport export)
        {
            export.Clear();
            foreach (var observer in node.Observers)
                if (observer.Id == export.Id) Notify(observer, export, false);
        }

        private void Notify(SceneObserver observer, SceneExport export, bool available)
        {
            _effects.Enqueue(() =>
            {
                try
                {
                    if (available) observer.Available(export);
                    else observer.Lost(export);
                }
                catch (Exception error)
                {
                    Trace(SceneEventKind.CallbackFailed, export.Activation.InstanceId,
                        _nodes[observer.Key].Phase, error: error);
                }
            });
        }
    }
}
