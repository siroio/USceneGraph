using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph.Navigation
{
    /// <summary>自動先読みで各経路を候補に含めるかを決める。容量や件数の上限はホストが適用する。</summary>
    public interface IPreloadStrategy
    {
        /// <summary>遷移先の優先度を計算する。同一の遷移でも複数回呼ばれるため副作用を持たせない。</summary>
        /// <param name="current">探索の起点となる画面。</param>
        /// <param name="candidate">評価する経路。</param>
        /// <param name="depth">起点から何段目の経路か。最初の一段は 1。</param>
        /// <returns>同じ深さでは大きい値を優先し、null の経路は除外する。</returns>
        int? Priority(ScreenDefinition current, Route candidate, int depth);
    }

    /// <summary>ホストの生成から現在までに自動先読みした物理シーンの集計。</summary>
    public readonly struct NavigationPreloadStats
    {
        /// <summary>取得を開始した件数。処理中のものも含む。</summary>
        public int Started { get; }

        /// <summary>実際の表示に利用して先読み用の保持を返した件数。</summary>
        public int Used { get; }

        /// <summary>表示に利用せずに返した件数。</summary>
        public int Unused { get; }

        /// <summary>取得に失敗したか、保持中に失われた件数。</summary>
        public int Failed { get; }

        /// <summary>終了した先読みについて、開始から終了までの経過時間を合計した値。</summary>
        public TimeSpan TotalLifetime { get; }

        /// <summary>シーン先読みの開始件数、使用結果、合計保持時間を一時点の値にまとめる。</summary>
        internal NavigationPreloadStats(int started, int used, int unused, int failed, TimeSpan age)
        {
            Started = started;
            Used = used;
            Unused = unused;
            Failed = failed;
            TotalLifetime = age;
        }
    }

    public sealed partial class NavigationHost
    {
        /// <summary>一つのシーンに対して複数の遷移候補が共有する実際の先読み。</summary>
        private sealed class Speculation
        {
            /// <summary>このシーンの保持を他の要求と独立して解除するためのスコープ。</summary>
            internal readonly SceneScope Scope;

            /// <summary>取得したシーン参照が失効した場合の通知登録。</summary>
            internal CancellationTokenRegistration Lifetime;

            /// <summary>先読みの開始から解放までの時間を測る時計。</summary>
            internal readonly Stopwatch Age = Stopwatch.StartNew();

            /// <summary>先読み専用のスコープを保持して計測を開始する。</summary>
            internal Speculation(SceneScope scope) => Scope = scope;
        }

        /// <summary>シーンキーごとに共有する実際の先読みの索引。</summary>
        private readonly Dictionary<SceneKey, Speculation> _preloads = new();

        /// <summary>画面がシーンを先読みする理由。同じシーンに複数の画面が対応することがある。</summary>
        private readonly struct RetainedScene
        {
            /// <summary>シーンを必要とする遷移先の画面。</summary>
            internal readonly ScreenDefinition Screen;

            /// <summary>保持するシーンの識別子。</summary>
            internal readonly SceneKey Key;

            /// <summary>この画面で既に使用したシーンを引き続き保持しているか。</summary>
            internal readonly bool Used;

            /// <summary>現在地から対象画面までの経路長。</summary>
            internal readonly int Distance;

            /// <summary>経路の選択に使った優先度。</summary>
            internal readonly int? Priority;

            /// <summary>この先読みを要求した経路の起点。</summary>
            internal readonly string? RequestedBy;

            /// <summary>遷移先と共有シーンの対応に、距離と採用理由を添える。</summary>
            internal RetainedScene(ScreenDefinition screen, SceneKey key, bool used, int distance, int? priority = null,
                string? requestedBy = null)
            {
                Screen = screen;
                Key = key;
                Used = used;
                Distance = distance;
                Priority = priority;
                RequestedBy = requestedBy;
            }
        }

        /// <summary>計画に残った画面とシーンの組。物理的な保持が一つでも理由は複数残す。</summary>
        private List<RetainedScene> _retained = new();

        /// <summary>次の先読み計画に適用する件数と容量の上限。</summary>
        private ScenePreloadLimits _limits;

        /// <summary>経路上の候補を絞り込むアプリ側の戦略。</summary>
        private IPreloadStrategy? _strategy;

        /// <summary>ロック内で保持中のシーンを各候補に対応付け、スコープごとの保持理由を返す。</summary>
        private NavigationPreloadInfo[] PreloadReasons()
        {
            var reasons = new List<NavigationPreloadInfo>();
            foreach (var item in _retained)
                if (_preloads.TryGetValue(item.Key, out var hold))
                    reasons.Add(new NavigationPreloadInfo(item.Screen.Id, item.Key, hold.Scope.ScopeId,
                        item.Distance, item.Priority, item.Used, item.RequestedBy));
            return reasons.ToArray();
        }

        /// <summary>シーン単位で先読みを開始した回数。</summary>
        private int _started;

        /// <summary>実際に使われてから解除された先読みの件数。</summary>
        private int _used;

        /// <summary>使われずに解除された先読みの件数。</summary>
        private int _unused;

        /// <summary>取得に失敗したか、予期せず失効した先読みの件数。</summary>
        private int _failed;

        /// <summary>終了した先読みの保持時間の合計。</summary>
        private TimeSpan _lifetime;

        /// <summary>自動先読みの開始、利用、未使用、失敗の累積値。</summary>
        public NavigationPreloadStats PreloadStats
        {
            get { lock (_gate) return new NavigationPreloadStats(_started, _used, _unused, _failed, _lifetime); }
        }

        /// <summary>自動先読みの上限を変更し、現在の画面から再計画する。</summary>
        /// <param name="limits">探索深度、件数と容量の上限。</param>
        /// <param name="token">再計画のキャンセル要求。</param>
        /// <returns>上限変更と再計画の結果。</returns>
        public Task<NavigationResult> SetPreloadLimitsAsync(ScenePreloadLimits limits, CancellationToken token = default) =>
            Start(new Change(NavigationAction.Replan, token, value: limits ?? throw new ArgumentNullException(nameof(limits))));

        /// <summary>戦略を差し替えて再計画する。同じインスタンスでも優先度を再評価する。</summary>
        /// <param name="strategy">優先度を計算する戦略。null で経路上の設定に戻す。</param>
        /// <param name="token">再計画のキャンセル要求。</param>
        /// <returns>戦略変更と再計画の結果。</returns>
        public Task<NavigationResult> SetPreloadStrategyAsync(IPreloadStrategy? strategy, CancellationToken token = default) =>
            Start(new Change(NavigationAction.Replan, token, value: strategy));

        /// <summary>旧画面を先に手放す場合に残る依存と新画面の必要量を合わせて予算内か判定する。</summary>
        private bool CanFitAfterRelease(Slot? old, ScreenDefinition target)
        {
            if (_budget == long.MaxValue || Fits(target)) return true;
            var retiring = new HashSet<SceneScope>();
            if (old != null)
            {
                retiring.Add(old.Scope);
                foreach (var section in old.Sessions)
                    if (Volatile.Read(ref section.References) == 1) retiring.Add(section.Scope);
            }
            long data = target.Preparation?.EstimatedMiB ?? 0;
            lock (_gate)
            {
                foreach (var item in _preloads.Values) retiring.Add(item.Scope);
                foreach (var item in _resources.Values)
                    if (item.Screen != target && (item.Pins > 0 || item.Users > (old?.Resource == item ? 1 : 0)))
                        data += item.Screen.Preparation?.EstimatedMiB ?? 0;
            }
            var roots = _runtime.RequiredAfterRelease(retiring);
            var required = new HashSet<SceneKey>();
            _runtime.Catalog.AddRequired(required, roots.Concat(target.Required));
            return _runtime.Catalog.EstimatedSize(required) <= _budget - data;
        }

        /// <summary>現在の常駐分を維持したまま次の画面とその依存を追加できるか調べる。</summary>
        private bool Fits(ScreenDefinition screen)
        {
            var resident = new HashSet<SceneKey>();
            _runtime.Catalog.AddRequired(resident, screen.Required);
            return _runtime.ResidentMiB(resident) <= _budget - DataSize(screen);
        }

        /// <summary>予算が足りなければ先読みの保持を減らし、表示に必要な分が収まるか再判定する。</summary>
        private async Task<bool> FitsAsync(Change op, ScreenDefinition screen)
        {
            if (_budget == long.MaxValue || Fits(screen)) return true;
            var required = new HashSet<SceneKey>();
            _runtime.Catalog.AddRequired(required, screen.Required);
            foreach (var item in PreparedItems().Where(i => i.Auto && i.Screen != screen && i.Pins == 0 && i.Users == 0)
                         .OrderByDescending(i => i.Distance))
            {
                await RelinquishAsync(item, Interest.Auto);
                if (Fits(screen)) return true;
            }
            foreach (var key in PreloadKeys().Reverse())
            {
                if (required.Contains(key)) continue;
                await DropAsync(op, key, false);
                if (Fits(screen)) return true;
            }
            return false;
        }

        /// <summary>現在の先読みを終了処理からも列挙できるようキーを複製する。</summary>
        private SceneKey[] PreloadKeys()
        {
            lock (_gate) return _preloads.Keys.ToArray();
        }

        /// <summary>使用済みのシーンのうち、新しい現在地からも近いものを選び直す。</summary>
        private async Task RetainAdjacentAsync(Change op, ScreenDefinition start)
        {
            if (_adjacentDepth == 0 || !_retained.Any(r => r.Used) || _stopping) return;
            var plan = Plan(start, _limits, _strategy);
            foreach (var key in plan.Scenes)
                if (_retained.Any(r => r.Used && r.Key == key)) await StartHoldAsync(op, key);
        }

        /// <summary>計画と現在の保持の差分から、シーンと準備データの取得または解放を行う。</summary>
        private async Task ReplanAsync(Change op, ScenePreloadLimits limits, IPreloadStrategy? strategy)
        {
            var screen = _current?.Entry.Screen;
            if (screen == null)
            {
                lock (_gate)
                {
                    _limits = limits;
                    _strategy = strategy;
                }
                return;
            }
            var plan = Plan(screen, limits, strategy);
            if (!op.Committed) op.Abort.Token.ThrowIfCancellationRequested();
            var prepared = PreparedItems();
            lock (_gate)
            {
                _limits = limits;
                _strategy = strategy;
                foreach (var item in prepared)
                    item.Distance = plan.Distance.TryGetValue(item.Screen, out var hops) ? hops : -1;
                _retained = plan.Reasons;
            }
            foreach (var held in PreparedItems())
                if (held.Auto && !plan.Data.Contains(held.Screen)) await RelinquishAsync(held, Interest.Auto);
            foreach (var target in plan.Data)
            {
                if (_stopping) return;
                var retained = Retain(target, Interest.Auto);
                if (retained != null) lock (_gate) retained.Distance = plan.Distance[target];
            }
            var used = new HashSet<SceneKey>();
            _runtime.Catalog.AddRequired(used, screen.Required);
            foreach (var key in PreloadKeys())
                if (!plan.Scenes.Contains(key)) await DropAsync(op, key, used.Contains(key));
            foreach (var key in plan.Scenes) _ = StartHoldAsync(op, key);
        }

        /// <summary>同じキーの先読みがなければ専用スコープを登録し、保持を開始する。</summary>
        private Task StartHoldAsync(Change op, SceneKey key)
        {
            if (!_scope.IsOpen || _stopping) return Task.CompletedTask;
            lock (_gate)
                if (_preloads.ContainsKey(key)) return Task.CompletedTask;
            var item = new Speculation(_scope.CreateChild("Preload"));
            lock (_gate)
            {
                _preloads.Add(key, item);
                _started++;
            }
            return PreloadAsync(op, key, item);
        }

        /// <summary>先読み用の参照を取得して失効通知を登録し、失敗時は同じ世代の要求だけを片付ける。</summary>
        private async Task PreloadAsync(Change op, SceneKey key, Speculation item)
        {
            try
            {
                using var priority = _beginLoading?.Invoke(NavigationLoad.Speculative);
                var lease = await item.Scope.AcquireAsync(key, SceneMode.Hold, "UI preload");
                var registration = lease.Lifetime.Register(() => PreloadLost(key, item));
                lock (_gate)
                {
                    if (_preloads.TryGetValue(key, out var current) && current == item && lease.IsValid)
                    {
                        item.Lifetime = registration;
                        return;
                    }
                }
                registration.Dispose();
                PreloadLost(key, item);
                return;
            }
            catch (Exception error)
            {
                lock (_gate)
                {
                    if (!_preloads.TryGetValue(key, out var current) || current != item) return;
                    _preloads.Remove(key);
                    _failed++;
                    _lifetime += item.Age.Elapsed;
                }
                Log(op, NavigationStatus.Failed, error);
            }
            await ReleaseScopeAsync(op, item.Scope);
        }

        /// <summary>失効した保持を索引から外し、再取得済みの同じキーを巻き込まずに後処理へ渡す。</summary>
        private void PreloadLost(SceneKey key, Speculation item)
        {
            lock (_gate)
            {
                if (!_preloads.TryGetValue(key, out var current) || current != item) return;
                _preloads.Remove(key);
                _failed++;
                _lifetime += item.Age.Elapsed;
            }
            _ = CloseLostAsync(key, item);
        }

        /// <summary>失効したスコープを閉じ、先読みの失敗を診断に記録する。</summary>
        private async Task CloseLostAsync(SceneKey key, Speculation item)
        {
            var failure = new Change(NavigationAction.Replan, default) { Destination = key.Value };
            try
            {
                Log(failure, NavigationStatus.DependencyLost);
                await ReleaseScopeAsync(failure, item.Scope);
            }
            finally { failure.Abort.Dispose(); }
        }

        /// <summary>計画に基づくシーンと準備データの自動保持を解除する。</summary>
        private async Task DropPreloadsAsync(Change op)
        {
            lock (_gate) _retained.Clear();
            foreach (var key in PreloadKeys()) await DropAsync(op, key, false);
            foreach (var item in PreparedItems())
                if (item.Auto) await RelinquishAsync(item, Interest.Auto);
        }

        /// <summary>一件の保持を解除し、使用の有無と保持時間を統計へ反映する。</summary>
        private async Task DropAsync(Change op, SceneKey key, bool used)
        {
            Speculation item;
            lock (_gate)
            {
                if (!_preloads.TryGetValue(key, out item!)) return;
                _preloads.Remove(key);
                if (used) _used++;
                else _unused++;
                _lifetime += item.Age.Elapsed;
            }
            item.Lifetime.Dispose();
            await ReleaseScopeAsync(op, item.Scope);
        }
    }
}
