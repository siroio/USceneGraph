using System;
using System.Collections.Generic;
using System.Threading;

namespace USceneGraph
{
    /// <summary>操作間に循環待機を作る要求を登録しようとしたときの例外。</summary>
    public sealed class SceneWaitCycleException : InvalidOperationException
    {
        /// <summary>待機元へ戻る経路を診断に記録する。</summary>
        internal SceneWaitCycleException(List<string> path)
            : base("USG008 " + string.Join(" -> ", path))
        {
            Path = path.AsReadOnly();
        }

        /// <summary>実行中の待機経路に循環を検出したことを表す USG008。</summary>
        public string Code => "USG008";

        /// <summary>循環を形成する操作名の列。どの待機を外すべきか調べるために使う。</summary>
        public IReadOnlyList<string> Path { get; }
    }

    /// <summary>非同期処理の待機関係を管理し、新しい待機で閉路ができるのを防ぐ。</summary>
    public sealed class OperationWaitGraph
    {
        /// <summary>待機元と待機先の組ごとに同時に存在する登録の数を保持する。</summary>
        private readonly Dictionary<string, SortedDictionary<string, int>> _edges = new(StringComparer.Ordinal);

        /// <summary>待機を登録し、終了時にその登録だけを取り消せるハンドルを返す。</summary>
        /// <param name="from">待機する側の操作名。</param>
        /// <param name="to">完了を待たれる側の操作名。</param>
        /// <returns>待機区間を囲む using で破棄するハンドル。</returns>
        /// <exception cref="SceneWaitCycleException">追加すると待機先から待機元に戻る経路ができる場合。</exception>
        public IDisposable Enter(string from, string to)
        {
            if (string.IsNullOrWhiteSpace(from)) throw new ArgumentException("Missing source operation.", nameof(from));
            if (string.IsNullOrWhiteSpace(to)) throw new ArgumentException("Missing target operation.", nameof(to));
            lock (_edges)
            {
                var path = GraphPath.Find(to, from, Targets);
                if (path != null)
                {
                    path.Insert(0, from);
                    throw new SceneWaitCycleException(path);
                }
                if (!_edges.TryGetValue(from, out var targets))
                    _edges.Add(from, targets = new SortedDictionary<string, int>(StringComparer.Ordinal));
                targets.TryGetValue(to, out int count);
                targets[to] = count + 1;
                return new Registration(() => Remove(from, to));
            }
        }

        /// <summary>指定した操作が直接待つ操作を列挙する。</summary>
        private IEnumerable<string> Targets(string from) =>
            _edges.TryGetValue(from, out var targets) ? targets.Keys : Array.Empty<string>();

        /// <summary>一件の登録を外し、その組の最後の登録がなくなれば辺を消す。</summary>
        private void Remove(string from, string to)
        {
            lock (_edges)
            {
                var targets = _edges[from];
                if (--targets[to] == 0) targets.Remove(to);
                if (targets.Count == 0) _edges.Remove(from);
            }
        }

        /// <summary>登録中の待機元と待機先を複製する。返した一覧は以降の更新に追従しない。</summary>
        /// <returns>取得時点の待機関係を表す有向辺の一覧。</returns>
        public IReadOnlyList<(string From, string To)> Snapshot()
        {
            lock (_edges)
            {
                var snapshot = new List<(string, string)>();
                foreach (var source in _edges)
                    foreach (var target in source.Value)
                        for (int i = 0; i < target.Value; ++i) snapshot.Add((source.Key, target.Key));
                return snapshot.AsReadOnly();
            }
        }
    }

    /// <summary>一件の待機登録を一度だけ解除するためのハンドル。</summary>
    internal sealed class Registration : IDisposable
    {
        /// <summary>解除するまで保持する処理。解除時に取り出して保持を終了する。</summary>
        private Action? _release;

        /// <summary>登録解除の処理を受け取る。</summary>
        internal Registration(Action release) => _release = release;

        /// <summary>対応する待機登録だけを解除する。</summary>
        public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
    }
}
