using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph
{
    public sealed partial class SceneLease
    {
        public SceneHandle<T> Require<T>(SceneRef<T> reference) where T : class =>
            InstanceId.Key == reference.Key ? Require<T>(reference.ExportId) :
                throw new ArgumentException("The reference belongs to another scene.", nameof(reference));

        public SceneHandle<T> Require<T>(string id) where T : class =>
            Owner.Runtime.ResolveLease<T>(this, id);
    }

    public sealed partial class SceneScope
    {
        internal readonly HashSet<SceneObserver> Observers = new();

        public bool TryResolve<T>(SceneRef<T> reference, out SceneHandle<T> handle) where T : class =>
            Runtime.TryBorrow(this, reference, out handle);

        /// <summary>The subscription never loads a scene or keeps it alive.</summary>
        public IDisposable Observe<T>(SceneRef<T> reference, Action<SceneHandle<T>> available, Action lost)
            where T : class
        {
            if (available == null) throw new ArgumentNullException(nameof(available));
            if (lost == null) throw new ArgumentNullException(nameof(lost));
            var observer = new SceneObserver<T>(this, reference, available, lost);
            Runtime.Subscribe(observer);
            return observer;
        }
    }

    public sealed partial class SceneRuntime
    {
        internal void LivenessFailed(SceneInstanceId id, Exception error) =>
            Trace(SceneEventKind.CallbackFailed, id, ScenePhase.Active, error: error);

        internal void CheckAccess()
        {
            if (_context != null && SynchronizationContext.Current != _context)
                throw new InvalidOperationException("Read exports on the configured host context.");
        }

        internal void Stage(SceneActivation activation, SceneExport candidate)
        {
            lock (_gate)
            {
                var node = _nodes[activation.InstanceId.Key];
                if (node.Activation != activation || !activation.Staging || _blocked.Contains(node))
                    throw new InvalidOperationException("Exports may only be staged during activation.");
                if (!activation.Exports.TryAdd(candidate.Id, candidate))
                    throw new InvalidOperationException($"Duplicate export '{candidate.Id}' in {activation.InstanceId}.");
            }
        }

        private void ValidateExports(SceneActivation activation)
        {
            SceneExport[] staged;
            lock (_gate)
            {
                activation.Staging = false;
                foreach (var service in _catalog.ProvidedBy(activation.InstanceId.Key))
                {
                    if (!activation.Exports.TryGetValue(service.ExportId, out var provided) ||
                        provided.Contract.FullName != service.Contract || !provided.Required)
                        throw new InvalidOperationException("USG007 Missing required service: " + service.Name +
                            " (" + service.ExportId + " / " + service.Contract + ")");
                }
                staged = activation.Exports.Values.ToArray();
            }
            foreach (var export in staged)
            {
                if (export.Alive()) continue;
                if (export.Required) throw new InvalidOperationException("Missing required export: " + export.Id);
                lock (_gate)
                {
                    activation.Exports.Remove(export.Id);
                    export.Clear();
                }
            }
        }

        private static SceneExport<T>? Lookup<T>(Node node, string id) where T : class
        {
            if (node.Phase == ScenePhase.Active && node.Activation != null &&
                node.Activation.Exports.TryGetValue(id, out var export))
                return export as SceneExport<T>;
            return null;
        }

        private static SceneHandle<T> RequireLive<T>(SceneHandle<T> handle, SceneKey key, string id) where T : class
        {
            if (!handle.TryGet(out _))
                throw new KeyNotFoundException($"No active export {key}/{id} with contract {typeof(T).FullName}.");
            return handle;
        }

        internal SceneHandle<T> ResolveLease<T>(SceneLease lease, string id) where T : class
        {
            SceneHandle<T> handle = default;
            lock (_gate)
            {
                var node = _nodes[lease.InstanceId.Key];
                if (!lease.IsValid || lease.Mode != SceneMode.Run || node.Id != lease.InstanceId ||
                    node.ActivationId != lease.ActivationId || !node.Leases.Contains(lease))
                    throw new InvalidOperationException("An active Run lease is required.");
                var export = Lookup<T>(node, id);
                if (export != null) handle = new SceneHandle<T>(export, () => lease.IsValid);
            }
            return RequireLive(handle, lease.InstanceId.Key, id);
        }

        internal SceneHandle<T> Dependency<T>(SceneActivation activation, SceneKey key, string id) where T : class
        {
            SceneHandle<T> handle = default;
            lock (_gate)
            {
                var node = _nodes[activation.InstanceId.Key];
                if (node.Activation != activation || activation.Ended ||
                    !_nodes.TryGetValue(key, out var target) || !target.Parents.Contains(node))
                    throw new InvalidOperationException("Only a direct dependency of this activation can be accessed.");
                var export = Lookup<T>(target, id);
                if (export != null) handle = new SceneHandle<T>(export, () => !activation.Ended);
            }
            var live = RequireLive(handle, key, id);
            if (_trackDependencyReads)
            {
                lock (_gate)
                {
                    activation.Reads ??= new HashSet<(SceneKey, string, Type)>();
                    if (activation.Reads.Add((key, id, typeof(T)))) _revision++;
                }
            }
            return live;
        }

        internal bool TryBorrow<T>(SceneScope owner, SceneRef<T> reference, out SceneHandle<T> handle)
            where T : class
        {
            handle = default;
            lock (_gate)
            {
                if (!owner.IsOpen || !_nodes.TryGetValue(reference.Key, out var node)) return false;
                var export = Lookup<T>(node, reference.ExportId);
                if (export == null) return false;
                handle = new SceneHandle<T>(export, () => owner.IsOpen);
            }
            return handle.TryGet(out _);
        }

        internal Task<bool> WithdrawAsync(SceneActivation activation, string id)
        {
            if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("Missing export ID.", nameof(id));
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Post(() =>
            {
                var node = _nodes[activation.InstanceId.Key];
                if (node.Activation != activation ||
                    node.Phase is not (ScenePhase.Starting or ScenePhase.Active) ||
                    !activation.Exports.TryGetValue(id, out var export))
                {
                    completion.TrySetResult(false);
                    return;
                }
                if (node.Phase == ScenePhase.Starting)
                {
                    // No observer has seen the candidate. Losing a required object fails
                    // only this attempted start and leaves existing Hold leases intact.
                    activation.Exports.Remove(id);
                    export.Clear();
                    if (export.Required)
                    {
                        var op = node.Work!;
                        op.StagingFailure ??= new InvalidOperationException("Lost required export: " + id);
                        _effects.Enqueue(() => SignalCancellation(op.Source, op.InstanceId, op.Phase));
                    }
                }
                else if (export.Required)
                    Invalidate(node, node.Phase, new InvalidOperationException("Lost required export: " + id));
                else
                {
                    activation.Exports.Remove(id);
                    Withdraw(node, export);
                }
                _effects.Enqueue(() => completion.TrySetResult(true));
            });
            return completion.Task;
        }

        private void Unpublish(Node node)
        {
            if (node.Activation == null) return;
            var activation = node.Activation;
            activation.Staging = false;
            foreach (var export in activation.Exports.Values) Withdraw(node, export);
            activation.Exports.Clear();
        }

        private void EndActivation(Node node)
        {
            Unpublish(node);
            if (node.Activation != null) node.Activation.Ended = true;
            node.Activation = null;
        }
    }
}
