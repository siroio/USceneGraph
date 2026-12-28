using System;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph
{
    public enum SceneMode { None, Hold, Run }
    public enum ScenePhase { Absent, Loading, Held, Starting, Active, Stopping, Unloading, Quarantined }

    /// <summary>Identity of one physical load attempt. Keep this with the native instance for loss reports.</summary>
    public readonly struct SceneInstanceId : IEquatable<SceneInstanceId>
    {
        public Guid RuntimeId { get; }
        public SceneKey Key { get; }
        public long Generation { get; }

        internal SceneInstanceId(Guid runtime, SceneKey key, long generation)
        {
            RuntimeId = runtime;
            Key = key;
            Generation = generation;
        }

        public bool Equals(SceneInstanceId other) =>
            RuntimeId == other.RuntimeId && Key == other.Key && Generation == other.Generation;
        public static bool operator ==(SceneInstanceId a, SceneInstanceId b) => a.Equals(b);
        public static bool operator !=(SceneInstanceId a, SceneInstanceId b) => !a.Equals(b);
        public override bool Equals(object? obj) => obj is SceneInstanceId other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(RuntimeId, Key, Generation);
        public override string ToString() => $"{RuntimeId:N}/{Key}@{Generation}";
    }

    public sealed class SceneLoadRequest
    {
        internal SceneLoadRequest(SceneDefinition definition, SceneInstanceId id, long operationId)
        {
            Definition = definition;
            InstanceId = id;
            OperationId = operationId;
        }

        public SceneDefinition Definition { get; }
        public SceneInstanceId InstanceId { get; }
        public long OperationId { get; }
    }

    public interface ISceneLoader
    {
        /// <summary>
        /// Return a fresh, inactive physical instance. A thrown exception means no instance remains.
        /// A caller withdrawing a request does not cancel this shared operation.
        /// </summary>
        Task<ISceneInstance> LoadAsync(SceneLoadRequest request, CancellationToken token);
    }

    public interface ISceneInstance
    {
        /// <summary>Check the local entry before granting even a Hold. Failure still permits UnloadAsync.</summary>
        void Validate();

        /// <summary>Start one activation. The token lives until shutdown of this activation.</summary>
        Task ActivateAsync(SceneActivation activation, CancellationToken lifetime);

        /// <summary>Stop a full or partial activation. Must be safe after an exception in ActivateAsync.</summary>
        Task DeactivateAsync(CancellationToken cleanup);

        /// <summary>Release only this instance and complete after removal is confirmed.</summary>
        Task UnloadAsync(CancellationToken cleanup);
    }

    public sealed class SceneRuntimeOptions
    {
        public int MaxConcurrentLoads { get; set; } = 1;
        /// <summary>Record distinct successful dependency reads for the lifetime of each activation.</summary>
        public bool TrackDependencyReads { get; set; }
        public int HistoryCapacity { get; set; } = 128;
        public TimeSpan OperationTimeout { get; set; } = TimeSpan.FromMinutes(1);
        public TimeSpan CancellationGracePeriod { get; set; } = TimeSpan.FromSeconds(5);

        /// <summary>Supply the host main thread context to marshal operations and notifications.</summary>
        public SynchronizationContext? SynchronizationContext { get; set; }
    }
}
