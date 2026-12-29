using System;
using System.Collections.Generic;

namespace USceneGraph
{
    internal static class GraphPath
    {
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
