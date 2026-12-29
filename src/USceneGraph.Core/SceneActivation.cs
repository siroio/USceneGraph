using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace USceneGraph
{
    /// <summary>Marks a host lifecycle method for validation by the scene analyzer.</summary>
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class SceneLifecycleAttribute : Attribute { }

    /// <summary>One run of a physical scene. Only declared direct dependencies can supply services.</summary>
    public sealed class SceneActivation
    {
        internal readonly SceneRuntime Runtime;
        internal readonly Dictionary<string, SceneExport> Exports = new(StringComparer.Ordinal);
        internal HashSet<(SceneKey Key, string Id, Type Contract)>? Reads;
        internal bool Staging = true;
        internal volatile bool Ended;
        private volatile SceneOperationException? _loss;

        internal SceneActivation(SceneRuntime runtime, SceneInstanceId instance, long id)
        {
            Runtime = runtime;
            InstanceId = instance;
            ActivationId = id;
        }

        public SceneInstanceId InstanceId { get; }
        public long ActivationId { get; }

        /// <summary>
        /// First fault that invalidated this activation or a required scene. Set before
        /// cancellation so cleanup can identify the lost instance even without exports.
        /// All affected activations share the source fault. See SceneLease.Loss for the caller's path.
        /// </summary>
        public SceneOperationException? Loss
        {
            get => _loss;
            internal set => _loss = value;
        }

        /// <summary>Stage a typed export. Losing a required export invalidates this scene and its dependents.</summary>
        public void Publish<T>(string id, T value, bool required = false, Func<T, bool>? isAlive = null)
            where T : class
        {
            if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("Missing export ID.", nameof(id));
            if (value == null) throw new ArgumentNullException(nameof(value));
            Runtime.Stage(this, new SceneExport<T>(this, id, value, required, isAlive));
        }

        /// <summary>Withdraw a staged or published object when the host detects its destruction.</summary>
        public Task<bool> WithdrawAsync(string id) => Runtime.WithdrawAsync(this, id);

        public SceneHandle<T> Require<T>(SceneRef<T> reference) where T : class =>
            Require<T>(reference.Key, reference.ExportId);

        public SceneHandle<T> Require<T>(SceneKey key, string id) where T : class =>
            Runtime.Dependency<T>(this, key, id);
    }
}
