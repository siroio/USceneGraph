using System;
using System.Collections.Generic;

namespace USceneGraph
{
    /// <summary>依存や待機のグラフから、診断に必要な経路を取り出す。</summary>
    internal static class GraphPath
    {
        /// <summary>幅優先探索で始点と終点を含む最短経路を復元する。到達できない場合は null を返す。</summary>
        internal static List<T>? Find<T>(T start, T end, Func<T, IEnumerable<T>> edges) where T : notnull
        {
            var visited = new Dictionary<T, T> { [start] = start };
            var queue = new Queue<T>();
            queue.Enqueue(start);
            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                if (EqualityComparer<T>.Default.Equals(current, end))
                {
                    var path = new List<T> { current };
                    while (!EqualityComparer<T>.Default.Equals(current, start))
                    {
                        current = visited[current];
                        path.Add(current);
                    }
                    path.Reverse();
                    return path;
                }
                foreach (var next in edges(current))
                {
                    if (visited.ContainsKey(next)) continue;
                    visited.Add(next, current);
                    queue.Enqueue(next);
                }
            }
            return null;
        }
    }
}
