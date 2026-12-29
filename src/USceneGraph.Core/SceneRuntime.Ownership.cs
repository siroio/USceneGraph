using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph
{
    public sealed partial class SceneRuntime
    {
        internal sealed class Request
        {
            internal readonly TaskCompletionSource<SceneLease> Completion =
                new(TaskCreationOptions.RunContinuationsAsynchronously);
            internal readonly SceneScope Scope;
            internal readonly SceneKey Key;
            internal readonly SceneMode Mode;
            internal readonly string Reason;
            internal readonly CancellationToken Token;
            internal CancellationTokenRegistration Registration;
            internal long Id;
            internal ScenePreload? JoinedPreload;

            internal Request(SceneScope scope, SceneKey key, SceneMode mode, string reason, CancellationToken token)
            {
                Scope = scope;
                Key = key;
                Mode = mode;
                Reason = reason;
                Token = token;
            }
        }

        internal SceneScope CreateChild(SceneScope parent, string name)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Contains("/"))
                throw new ArgumentException("A scope name must be a single path component.", nameof(name));
            lock (_gate)
            {
                if (!parent.IsOpen) throw new ObjectDisposedException(parent.Path);
                var child = new SceneScope(this, parent, name, ++_lastScope);
                parent.Children.Add(child);
                return child;
            }
        }

        internal Task<SceneLease> AcquireAsync(SceneScope owner, SceneKey key, SceneMode mode, string reason,
            CancellationToken token)
        {
            EnsureOutsideHook();
            if (!_nodes.ContainsKey(key)) throw new ArgumentException("Unknown scene " + key, nameof(key));
            if (mode != SceneMode.Hold && mode != SceneMode.Run) throw new ArgumentOutOfRangeException(nameof(mode));
            if (string.IsNullOrWhiteSpace(reason)) throw new ArgumentException("Supply an acquisition reason.", nameof(reason));
            if (token.IsCancellationRequested) return Task.FromCanceled<SceneLease>(token);
            var request = new Request(owner, key, mode, reason, token);
            Post(() =>
            {
                if (!owner.IsOpen)
                {
                    request.Completion.TrySetException(new ObjectDisposedException(owner.Path));
                    return;
                }
                if (token.IsCancellationRequested)
                {
                    request.Completion.TrySetCanceled(token);
                    return;
                }

                var node = _nodes[key];
                if (FindBlocker(node) is Node blocker)
                {
                    request.Completion.TrySetException(new SceneUnavailableException(key, blocker.Id));
                    return;
                }
                Accept(node, request);
            });
            return request.Completion.Task;
        }

        private void Accept(Node node, Request request)
        {
            // A caller may join an issued load before the origin closes. Keep that
            // provenance with this request even if the speculative claim expires first.
            if (request.Mode == SceneMode.Run && node.Phase is ScenePhase.Loading or ScenePhase.Held or ScenePhase.Starting)
            {
                var item = _preloads?.Describe(request.Key);
                if (item?.State is ScenePreloadState.Loading or ScenePreloadState.Held) request.JoinedPreload = item;
            }
            request.Id = ++_lastRequest;
            Trace(SceneEventKind.Requested, node.Id, node.Phase, request: request);
            request.Scope.Waiting.Add(request);
            node.Pending.Add(request);
            if (request.Token.CanBeCanceled)
                request.Registration = request.Token.Register(() => Post(() => Cancel(request)));
            ChangeDemand(node, SceneMode.None, request.Mode, null);
        }

        private static void Detach(Node node, Request request)
        {
            node.Pending.Remove(request);
            request.Scope.Waiting.Remove(request);
        }

        private void Grant(Node node, Request request)
        {
            if (!request.Scope.IsOpen)
            {
                Cancel(request);
                return;
            }
            // The demand is transferred, never subtracted and re-added.
            Detach(node, request);
            var lease = new SceneLease(request.Scope, node.Id, request.Id, ++_lastLease,
                request.Mode == SceneMode.Run ? node.ActivationId : 0, request.Mode, request.Reason);
            Trace(SceneEventKind.Granted, node.Id, node.Phase, lease: lease);
            node.Leases.Add(lease);
            request.Scope.Leases.Add(lease);
            if (_preloads != null)
            {
                if (lease.Mode == SceneMode.Run) _preloads.Enter(node.Id.Key, request.JoinedPreload);
                if (request.Scope == _preloads.Owner)
                {
                    _preloads.SetState(request.Key, ScenePreloadState.Held);
                    return;
                }
            }
            _effects.Enqueue(() =>
            {
                request.Registration.Dispose();
                request.Completion.TrySetResult(lease);
            });
        }

        private void Cancel(Request request, Exception? failure = null)
        {
            var node = _nodes[request.Key];
            if (!node.Pending.Contains(request)) return;
            Detach(node, request);
            Trace(failure == null ? SceneEventKind.Cancelled : SceneEventKind.Rejected, node.Id, node.Phase,
                request: request, error: failure);
            if (request.Scope == _preloads?.Owner)
            {
                // Internal requests have no external waiter and no cancellation registration.
                if (failure != null) _preloads.SetState(request.Key, ScenePreloadState.Failed);
                Drop(node, request.Mode, request.Scope, null);
                return;
            }
            _effects.Enqueue(() =>
            {
                request.Registration.Dispose();
                if (failure != null) request.Completion.TrySetException(failure);
                else request.Completion.TrySetCanceled(request.Token.IsCancellationRequested
                    ? request.Token : new CancellationToken(true));
            });
            Drop(node, request.Mode, request.Scope, null);
        }

        internal void Release(SceneLease lease) => Post(() => Return(lease));

        private void Return(SceneLease lease)
        {
            if (!lease.Owner.Leases.Remove(lease)) return;
            lease.Invalidate();
            var node = _nodes[lease.InstanceId.Key];
            node.Leases.Remove(lease);
            Trace(lease.Loss == null ? SceneEventKind.Released : SceneEventKind.Lost, lease.InstanceId,
                node.Phase, lease: lease, error: lease.Loss);
            _effects.Enqueue(() => CancelLifetime(lease.Source, lease.InstanceId, node.Phase));
            if (lease.Mode == SceneMode.Run && _preloads != null && !node.Leases.Any(l => l.Mode == SceneMode.Run))
                _preloads.Leave(node.Id.Key);
            bool automatic = lease.Owner == _preloads?.Owner;
            if (automatic && lease.Loss != null) _preloads!.SetState(node.Id.Key, ScenePreloadState.Failed);
            Drop(node, lease.Mode, lease.Owner, automatic ? null : lease.Completion);
        }

        internal void Close(SceneScope scope) => Post(() =>
        {
            var descendants = new System.Collections.Generic.Stack<SceneScope>();
            descendants.Push(scope);
            while (descendants.Count > 0)
            {
                var current = descendants.Pop();
                if (current.Closing) continue;
                current.Invalidate();
                current.Closing = true;
                // Dispatch outside the ledger lock. A listener may release its own independent scope.
                _effects.Enqueue(() => CancelLifetime(current.End, default, ScenePhase.Absent));
                foreach (var child in current.Children) descendants.Push(child);
                foreach (var observer in current.Observers.ToArray()) DetachObserver(observer);
                foreach (var request in current.Waiting.ToArray()) Cancel(request);
                _closing.Enqueue(current);
            }
        });

        private void ContinueClose(SceneScope scope)
        {
            if (scope.Children.Count > 0 || scope.Closed) return;
            if (!scope.Releasing)
            {
                scope.Releasing = true;
                foreach (var lease in scope.Leases.ToArray()) Return(lease);
            }
            if (scope.Returning > 0) return;
            if (scope.Parent != null)
            {
                scope.Parent.Children.Remove(scope);
                if (scope.Parent.Closing)
                {
                    scope.Parent.Failures.AddRange(scope.Failures);
                    _closing.Enqueue(scope.Parent);
                }
            }
            if (scope == Root)
            {
                foreach (var blocked in _blocked)
                    if (blocked.Phase == ScenePhase.Quarantined && blocked.LastFailure != null &&
                        !scope.Failures.Any(f => f.InstanceId == blocked.Id))
                        scope.Failures.Add(blocked.LastFailure);
            }
            scope.Closed = true;
            _effects.Enqueue(() => CompleteCleanup(scope.Completion, scope.Failures));
        }
    }
}
