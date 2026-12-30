using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace USceneGraph
{
    public sealed partial class SceneRuntime
    {
        /// <summary>カタログに先読みの辺がある場合だけ作る実行時の管理状態。</summary>
        private readonly PreloadSession? _preloads;

        /// <summary>自動先読みに適用している距離、件数、容量の上限。</summary>
        private ScenePreloadLimits _preloadLimits;

        /// <summary>一つのランタイム内で自動先読みの予約、Hold、利用実績を追跡する。別の所有者の取得は変更しない。</summary>
        private sealed class PreloadSession
        {
            /// <summary>自動先読みの予約と取得だけを所有する専用のスコープ。</summary>
            internal readonly SceneScope Owner;

            /// <summary>自動先読みの起点になる Run 取得中のキー。</summary>
            internal readonly HashSet<SceneKey> Roots = new();

            /// <summary>現在の候補ごとの選定理由と処理状態。</summary>
            internal Dictionary<SceneKey, ScenePreload> Decisions = new();

            /// <summary>実際の Run に使われた先読みを、その Run が終わるまで記録する。</summary>
            private readonly Dictionary<SceneKey, ScenePreload> _consumed = new();

            /// <summary>次の状態反映時に候補を再計算する必要があるか。</summary>
            internal bool Dirty;

            /// <summary>自動先読みの所有者を記録する。</summary>
            internal PreloadSession(SceneScope owner) => Owner = owner;

            /// <summary>最初の Run に対して起点を追加し、合流できた先読みがあれば利用済みとして記録する。</summary>
            internal void Enter(SceneKey key, ScenePreload? joined)
            {
                if (!Roots.Add(key)) return;
                Dirty = true;
                if (joined != null) _consumed[key] = joined.WithState(ScenePreloadState.Consumed);
                else if (Decisions.TryGetValue(key, out var entry) &&
                    entry.State is ScenePreloadState.Held or ScenePreloadState.Loading)
                    _consumed[key] = entry.WithState(ScenePreloadState.Consumed);
            }

            /// <summary>最後の Run が終わったキーを起点と利用実績から外す。</summary>
            internal void Leave(SceneKey key)
            {
                _consumed.Remove(key);
                if (Roots.Remove(key)) Dirty = true;
            }

            /// <summary>選定理由を保ち、現在の計画に含まれる候補の進行だけを更新する。</summary>
            internal void SetState(SceneKey key, ScenePreloadState state)
            {
                if (Decisions.TryGetValue(key, out var current))
                    Decisions[key] = current.WithState(state);
            }

            /// <summary>すでに利用した実績を優先し、該当しなければ最新計画での判定を返す。</summary>
            internal ScenePreload? Describe(SceneKey key) =>
                _consumed.TryGetValue(key, out var hit) ? hit :
                Decisions.TryGetValue(key, out var entry) ? entry : null;
        }

        /// <summary>この実行環境の自動先読み制限を変更し、必要な取得を再計画する。</summary>
        /// <param name="limits">以降の計画で適用する制限。</param>
        /// <returns>新しい制限に合わせて先読みの計画を更新するタスク。</returns>
        /// <remarks>変更に伴う物理操作の完了まで待つには WhenIdleAsync を使う。</remarks>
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
                CompleteAfterUnlock(done);
            });
            return done.Task;
        }

        /// <summary>新たな要求を先に登録し、不要になった先読みだけを返す。経路だけの変更では再取得せず、失敗した候補は計画から一度外れるまで再試行しない。</summary>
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

            bool Keep(SceneKey key) => next.TryGetValue(key, out var entry) &&
                entry.State is ScenePreloadState.Loading or ScenePreloadState.Held;
            if (owner.Waiting != null)
                foreach (var request in owner.Waiting.ToArray())
                    if (!Keep(request.Key)) Cancel(request);
            if (owner.Leases != null)
                foreach (var lease in owner.Leases.ToArray())
                    if (!Keep(lease.InstanceId.Key)) Return(lease);
        }
    }
}
