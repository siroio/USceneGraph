using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace USceneGraph
{
    public sealed partial class SceneRuntime
    {
        private readonly PreloadSession? _preloads;
        private ScenePreloadLimits _preloadLimits;

        // This session lives entirely in the existing serialized coordinator. A pending
        // request changes to a Hold on grant. Withdrawing either cannot touch another owner.
        private sealed class PreloadSession
        {
            internal readonly SceneScope Owner;
            internal readonly HashSet<SceneKey> Roots = new();
            internal Dictionary<SceneKey, ScenePreload> Decisions = new();
            private readonly Dictionary<SceneKey, ScenePreload> _consumed = new();
            internal bool Dirty;

            internal PreloadSession(SceneScope owner) => Owner = owner;

            internal void Enter(SceneKey key, ScenePreload? joined)
            {
                if (!Roots.Add(key)) return;
                Dirty = true;
                if (joined != null) _consumed[key] = joined.WithState(ScenePreloadState.Consumed);
                else if (Decisions.TryGetValue(key, out var entry) &&
                    entry.State is ScenePreloadState.Held or ScenePreloadState.Loading)
                    _consumed[key] = entry.WithState(ScenePreloadState.Consumed);
            }

            internal void Leave(SceneKey key)
            {
                _consumed.Remove(key);
                if (Roots.Remove(key)) Dirty = true;
            }

            internal void SetState(SceneKey key, ScenePreloadState state)
            {
                if (Decisions.TryGetValue(key, out var current))
                    Decisions[key] = current.WithState(state);
            }

            internal ScenePreload? Describe(SceneKey key) =>
                _consumed.TryGetValue(key, out var hit) ? hit :
                Decisions.TryGetValue(key, out var entry) ? entry : null;
        }

        /// <summary>Apply limits to this runtime only. WhenIdleAsync also waits for resulting native work.</summary>
        public Task SetPreloadLimitsAsync(ScenePreloadLimits limits)
        {
            EnsureOutsideHook();
            if (limits == null) throw new ArgumentNullException(nameof(limits));
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Post(() =>
            {
                if (!Root.IsOpen)
                {
                    done.TrySetException(new ObjectDisposedException(nameof(SceneRuntime)));
                    return;
                }
                _preloadLimits = limits;
                if (_preloads != null) _preloads.Dirty = true;
                _effects.Enqueue(() => done.TrySetResult(true));
            });
            return done.Task;
        }

        private void Replan(PreloadSession session)
        {
            session.Dirty = false;
            var owner = session.Owner;
            if (!owner.IsOpen)
            {
                session.Decisions.Clear();
                return;
            }

            var previous = session.Decisions;
            var next = session.Decisions = new Dictionary<SceneKey, ScenePreload>();
            foreach (var candidate in _catalog.PlanPreloads(session.Roots, _preloadLimits))
            {
                var key = candidate.Key;
                if (candidate.State != ScenePreloadState.Selected)
                {
                    next.Add(key, candidate);
                    continue;
                }
                if (previous.TryGetValue(key, out var prior) &&
                    prior.State is ScenePreloadState.Held or ScenePreloadState.Loading or ScenePreloadState.Failed)
                {
                    // A changed shortest path does not reissue the same physical request.
                    // Failed speculative work stays failed until it leaves this plan.
                    next.Add(key, candidate.WithState(prior.State));
                    continue;
                }

                var node = _nodes[key];
                if (FindBlocker(node) != null)
                {
                    next.Add(key, candidate.WithState(ScenePreloadState.Failed));
                    continue;
                }
                next.Add(key, candidate.WithState(ScenePreloadState.Loading));
                Accept(node, new Request(owner, key, SceneMode.Hold, "AutoPreload", default));
            }

            // Install new claims first to keep shared dependencies alive across plan changes.
            bool Keep(SceneKey key) => next.TryGetValue(key, out var entry) &&
                entry.State is ScenePreloadState.Loading or ScenePreloadState.Held;
            foreach (var request in owner.Waiting.ToArray())
                if (!Keep(request.Key)) Cancel(request);
            foreach (var lease in owner.Leases.ToArray())
                if (!Keep(lease.InstanceId.Key)) Return(lease);
        }
    }
}
