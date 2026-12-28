using System;
using System.Diagnostics.CodeAnalysis;
using System.Threading;

namespace USceneGraph
{
    public readonly struct SceneRef<T> where T : class
    {
        public SceneRef(SceneKey key, string exportId)
        {
            if (key == default) throw new ArgumentException("Missing scene key.", nameof(key));
            if (string.IsNullOrWhiteSpace(exportId)) throw new ArgumentException("Missing export ID.", nameof(exportId));
            Key = key;
            ExportId = exportId;
        }

        public SceneKey Key { get; }
        public string ExportId { get; }
    }

    /// <summary>A checked reference. Read it again after every asynchronous boundary.</summary>
    public readonly struct SceneHandle<T> where T : class
    {
        private readonly SceneExport<T>? _source;
        private readonly Func<bool>? _permitted;

        internal SceneHandle(SceneExport<T> source, Func<bool> permitted)
        {
            _source = source;
            _permitted = permitted;
        }

        public bool TryGet([NotNullWhen(true)] out T? value)
        {
            value = null;
            if (_source == null || !_permitted!()) return false;
            var current = _source.Read();
            if (current == null || !_permitted()) return false;
            value = current;
            return true;
        }
    }

    internal abstract class SceneExport
    {
        protected SceneExport(SceneActivation activation, string id, bool required)
        {
            Activation = activation;
            Id = id;
            Required = required;
        }

        internal SceneActivation Activation { get; }
        internal string Id { get; }
        internal bool Required { get; }
        internal abstract Type Contract { get; }
        internal abstract void Clear();
        internal abstract bool Alive();
    }

    internal sealed class SceneExport<T> : SceneExport where T : class
    {
        private T? _value;
        private Func<T, bool>? _alive;

        internal SceneExport(SceneActivation activation, string id, T value, bool required, Func<T, bool>? alive)
            : base(activation, id, required)
        {
            _value = value;
            _alive = alive;
        }

        internal override Type Contract => typeof(T);
        internal override bool Alive()
        {
            var value = Volatile.Read(ref _value);
            var alive = Volatile.Read(ref _alive);
            if (value == null) return false;
            try { return alive == null || alive(value); }
            catch (Exception error)
            {
                Activation.Runtime.LivenessFailed(Activation.InstanceId, error);
                return false;
            }
        }

        internal T? Read()
        {
            if (Volatile.Read(ref _value) == null) return null;
            Activation.Runtime.CheckAccess();
            if (Alive()) return Volatile.Read(ref _value);
            Clear();
            _ = Activation.WithdrawAsync(Id);
            return null;
        }

        internal override void Clear()
        {
            // A stale handle must not keep a retired component or its liveness delegate alive.
            Volatile.Write(ref _value, null);
            Volatile.Write(ref _alive, null);
        }
    }
}
