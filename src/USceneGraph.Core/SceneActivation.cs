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
        internal bool Staging = true;
        internal volatile bool Ended;

        internal SceneActivation(SceneRuntime runtime, SceneInstanceId instance, long id)
        {
            Runtime = runtime;
            InstanceId = instance;
            ActivationId = id;
        }

        public SceneInstanceId InstanceId { get; }
        public long ActivationId { get; }

        /// <summary>Stage a typed export. Losing a required export invalidates this scene and its dependents.</summary>
        public void Publish<T>(string id, T value, bool required = false, Func<T, bool>? isAlive = null)
            where T : class
        {
            if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("Missing export ID.", nameof(id));
            if (value == null) throw new ArgumentNullException(nameof(value));
            Runtime.Stage(this, new SceneExport<T>(this, id, value, required, isAlive));
        }

        /// <summary>Withdraw a previously published object, for example on destruction of a dynamic object.</summary>
        public Task<bool> WithdrawAsync(string id) => Runtime.WithdrawAsync(this, id);

        public SceneHandle<T> Require<T>(SceneKey key, string id) where T : class =>
            Runtime.Dependency<T>(this, key, id);
    }
}
