using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;

[assembly: InternalsVisibleTo("USceneGraph.Navigation")]
[assembly: InternalsVisibleTo("USceneGraph.Streaming")]
[assembly: InternalsVisibleTo("USceneGraph.Multiplayer")]

namespace USceneGraph
{
    public sealed partial class SceneRuntime
    {
        /// <summary>UI やワールドの管理者をランタイム内で型ごとに一つだけ保持する索引。</summary>
        private readonly Dictionary<Type, object> _features = new();

        /// <summary>物理的な解放を確認するまで、取得中と解放中も含めて予算に算入するキーの集合。</summary>
        private readonly HashSet<SceneKey> _resident = new();

        /// <summary>このランタイムで使用している検証済みのシーン定義。</summary>
        public SceneCatalog Catalog => _catalog;

        /// <summary>このランタイムで処理の実行先に指定された同期コンテキスト。</summary>
        internal SynchronizationContext? Context => _context;

        /// <summary>同じランタイムに登録された指定型の管理者を探す。</summary>
        internal T? Feature<T>() where T : class
        {
            lock (_gate) return _features.TryGetValue(typeof(T), out var value) ? (T)value : null;
        }

        /// <summary>同じ型の管理者の重複を防ぎ、実行環境に登録する。</summary>
        internal void Attach<T>(T instance) where T : class
        {
            lock (_gate)
            {
                if (!Root.IsOpen) throw new ObjectDisposedException(nameof(SceneRuntime));
                if (!_features.TryAdd(typeof(T), instance))
                    throw new InvalidOperationException($"This runtime already owns a {typeof(T).Name}.");
            }
        }

        /// <summary>呼び出し元が現在の登録と一致する場合だけ管理者を外す。</summary>
        internal void Detach<T>(T instance) where T : class
        {
            lock (_gate)
                if (ReferenceEquals(instance, Feature<T>())) _features.Remove(typeof(T));
        }

        /// <summary>常駐シーンと計画中のシーンの和集合が予算内か、共有する依存先を一度だけ数えて調べる。</summary>
        internal bool WithinResidentBudget(long budget, HashSet<SceneKey>? planned = null) =>
            budget == long.MaxValue || ResidentMiB(planned) <= budget;

        /// <summary>現在の常駐対象に追加予定のシーンを合わせた容量を、集合の複製を作らずに求める。</summary>
        internal long ResidentMiB(HashSet<SceneKey>? planned = null)
        {
            lock (_gate) return _catalog.EstimatedSize(_resident, planned);
        }

        /// <summary>指定スコープを閉じた後にも直接の所有者が残るシーンを集める。依存先は呼び出し側で一度だけ展開する。</summary>
        internal HashSet<SceneKey> RequiredAfterRelease(HashSet<SceneScope> retiring)
        {
            bool Survives(SceneScope scope)
            {
                for (SceneScope? current = scope; current != null; current = current.Parent)
                    if (retiring.Contains(current)) return false;
                return true;
            }

            bool StillRequired(Node node)
            {
                if (node.Leases != null)
                    foreach (var lease in node.Leases)
                        if (Survives(lease.Owner)) return true;
                if (node.Pending != null)
                    foreach (var request in node.Pending)
                        if (Survives(request.Scope)) return true;
                return false;
            }

            var roots = new HashSet<SceneKey>();
            lock (_gate)
            {
                foreach (var key in _resident)
                {
                    if (StillRequired(_nodes[key])) roots.Add(key);
                }
            }
            return roots;
        }

        /// <summary>現在の常駐対象を、呼び出し側が計画計算に使えるよう複製する。</summary>
        internal HashSet<SceneKey> ResidentKeys()
        {
            lock (_gate) return new HashSet<SceneKey>(_resident);
        }
    }

    public sealed partial class SceneCatalog
    {
        /// <summary>取得対象とその全必須依存を重複のないロード順で返す。</summary>
        /// <param name="roots">取得するシーン。先読みの辺はたどらない。</param>
        /// <returns>依存先が利用側より先に並ぶシーンキーの一覧。</returns>
        public IReadOnlyList<SceneKey> RequiredScenes(IEnumerable<SceneKey> roots)
        {
            var keys = new HashSet<SceneKey>();
            AddRequired(keys, roots);
            var result = new List<SceneKey>(keys.Count);
            foreach (var key in LoadOrder)
                if (keys.Contains(key)) result.Add(key);
            return result.AsReadOnly();
        }

        /// <summary>指定した起点から必須依存をたどり、到達するキーを集合に追加する。</summary>
        internal void AddRequired(HashSet<SceneKey> keys, IEnumerable<SceneKey> roots)
        {
            ExpandRequired(keys, new Stack<SceneKey>(roots));
        }

        /// <summary>作業用スタックを空になるまで展開する。繰り返しの予算検査で同じ領域を利用できる。</summary>
        internal void ExpandRequired(HashSet<SceneKey> keys, Stack<SceneKey> pending)
        {
            while (pending.Count > 0)
            {
                var key = pending.Pop();
                if (!keys.Add(key)) continue;
                var dependencies = this[key].Requires;
                for (int i = 0; i < dependencies.Count; i++) pending.Push(dependencies[i]);
            }
        }

        /// <summary>二つの集合の容量を重複なく合計する。容量未設定の項目があれば有限の予算に収めない。</summary>
        internal long EstimatedSize(HashSet<SceneKey> keys, HashSet<SceneKey>? extra = null)
        {
            long total = Sum(keys, null);
            if (extra == null || total == long.MaxValue) return total;
            long added = Sum(extra, keys);
            return added == long.MaxValue ? added : total + added;
        }

        /// <summary>指定したキーのうち、集計済みの集合にないシーンの容量を足す。</summary>
        private long Sum(HashSet<SceneKey> keys, HashSet<SceneKey>? counted)
        {
            long total = 0;
            foreach (var key in keys)
            {
                if (counted != null && counted.Contains(key)) continue;
                int size = this[key].EstimatedMiB;
                if (size < 1) return long.MaxValue;
                total += size;
            }
            return total;
        }
    }
}
