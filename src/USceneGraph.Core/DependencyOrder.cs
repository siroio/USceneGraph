using System;
using System.Collections.Generic;
using System.Linq;

namespace USceneGraph
{
    /// <summary>Core と Roslyn が共用する依存順序と循環経路の計算。キーと隣接リストは整列済みのものを受け取る。</summary>
    internal static class DependencyOrder
    {
        /// <summary>Kosaraju 法で強連結成分を識別し、複数の頂点を含む成分ごとに一つの循環を報告する。閉路がなければ最初の走査結果がロード順になる。</summary>
        internal static List<T> Compute<T>(T[] keys, Dictionary<T, List<T>> children, IComparer<T> comparer,
            Action<T[]> onCycle) where T : notnull
        {
            var parents = keys.ToDictionary(key => key, _ => new List<T>());
            foreach (var pair in children)
                foreach (var child in pair.Value) parents[child].Add(pair.Key);
            var cycles = new List<T[]>();
            var order = Postorder(keys, children);
            var seen = new HashSet<T>();
            var component = new HashSet<T>();
            var stack = new Stack<T>();
            for (int i = order.Count - 1; i >= 0; i--)
            {
                if (!seen.Add(order[i])) continue;
                component.Clear();
                stack.Push(order[i]);
                while (stack.Count > 0)
                {
                    var key = stack.Pop();
                    component.Add(key);
                    foreach (var parent in parents[key])
                        if (seen.Add(parent)) stack.Push(parent);
                }
                if (component.Count < 2) continue;
                var first = component.OrderBy(value => value, comparer).First();
                var next = children[first].First(component.Contains);
                var path = GraphPath.Find(next, first, key => children[key].Where(component.Contains))!;
                path.Insert(0, first);
                cycles.Add(path.ToArray());
            }
            foreach (var cycle in cycles.OrderBy(path => path[0], comparer)) onCycle(cycle);
            return order;
        }

        /// <summary>再帰を使わず、すべての依存先を訪れた後にその要求元を記録する。</summary>
        private static List<T> Postorder<T>(T[] keys, Dictionary<T, List<T>> children) where T : notnull
        {
            var order = new List<T>(keys.Length);
            var seen = new HashSet<T>();
            var stack = new Stack<(T Key, bool Exit)>();
            foreach (var key in keys)
            {
                stack.Push((key, false));
                while (stack.Count > 0)
                {
                    var visit = stack.Pop();
                    if (visit.Exit)
                    {
                        order.Add(visit.Key);
                        continue;
                    }
                    if (!seen.Add(visit.Key)) continue;
                    stack.Push((visit.Key, true));
                    var edges = children[visit.Key];
                    for (int i = edges.Count - 1; i >= 0; i--) stack.Push((edges[i], false));
                }
            }
            return order;
        }
    }
}
