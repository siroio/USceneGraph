using System;
using System.Collections.Generic;
using System.Linq;

namespace USceneGraph.Streaming
{
    public readonly struct WorldPoint
    {
        public double X { get; }
        public double Z { get; }
        public WorldPoint(double x, double z)
        {
            if (!Finite(x) || !Finite(z)) throw new ArgumentOutOfRangeException(nameof(x));
            X = x;
            Z = z;
        }
        internal static bool Finite(double n) => !double.IsNaN(n) && !double.IsInfinity(n);
    }

    public sealed class WorldArea
    {
        public SceneKey Key { get; }
        public WorldPoint Min { get; }
        public WorldPoint Max { get; }
        public int Priority { get; }

        public WorldArea(SceneKey key, double minX, double minZ, double maxX, double maxZ, int priority = 0)
        {
            if (key == default || minX >= maxX || minZ >= maxZ)
                throw new ArgumentException("A world area requires a scene and positive XZ bounds.");
            Key = key;
            Min = new WorldPoint(minX, minZ);
            Max = new WorldPoint(maxX, maxZ);
            Priority = priority;
        }

        public bool Contains(WorldPoint point) => Min.X <= point.X && point.X < Max.X &&
            Min.Z <= point.Z && point.Z < Max.Z;

        public double DistanceSquared(WorldPoint point)
        {
            var dx = Math.Max(0, Math.Max(Min.X - point.X, point.X - Max.X));
            var dz = Math.Max(0, Math.Max(Min.Z - point.Z, point.Z - Max.Z));
            return dx * dx + dz * dz;
        }
    }

    /// <summary>Fixed XZ grid. Queries enumerate touched cells only, including across the origin.</summary>
    public sealed class WorldIndex
    {
        private readonly Dictionary<SceneKey, WorldArea> _areas = new();
        private readonly Dictionary<(int X, int Z), List<WorldArea>> _grid = new();
        private readonly double _cell;
        public IReadOnlyList<WorldArea> Areas { get; }
        public WorldArea this[SceneKey key] => _areas[key];

        public WorldIndex(IEnumerable<WorldArea> areas, double cellSize = 100)
        {
            if (!WorldPoint.Finite(cellSize) || cellSize <= 0) throw new ArgumentOutOfRangeException(nameof(cellSize));
            _cell = cellSize;
            foreach (var area in areas)
            {
                if (area == null || !_areas.TryAdd(area.Key, area))
                    throw new ArgumentException("Duplicate or missing area " + area?.Key, nameof(areas));
                var (left, right, bottom, top) = Cells(area.Min, area.Max);
                for (long x = left; x <= right; x++)
                for (long z = bottom; z <= top; z++)
                {
                    var cell = ((int)x, (int)z);
                    if (!_grid.TryGetValue(cell, out var list)) _grid[cell] = list = new List<WorldArea>();
                    list.Add(area);
                }
            }
            Areas = Array.AsReadOnly(_areas.Values.ToArray());
        }

        private int Cell(double value) => checked((int)Math.Floor(value / _cell));

        private (int, int, int, int) Cells(WorldPoint min, WorldPoint max)
        {
            int left = Cell(min.X), right = Cell(max.X), bottom = Cell(min.Z), top = Cell(max.Z);
            if (((double)right - left + 1) * ((double)top - bottom + 1) > 1_000_000)
                throw new ArgumentOutOfRangeException(nameof(max), "The grid is too fine for this query.");
            return (left, right, bottom, top);
        }

        // The immutable grid stores an area at most once per bucket. Point readiness only
        // needs this bucket and the half-open bounds check, even at negative coordinates.
        internal IReadOnlyList<WorldArea> At(WorldPoint point) =>
            _grid.TryGetValue((Cell(point.X), Cell(point.Z)), out var bucket) ? bucket : Array.Empty<WorldArea>();

        public IReadOnlyList<WorldArea> Around(WorldPoint point, double radius)
        {
            var result = new List<WorldArea>();
            Query(point, radius, result, new HashSet<SceneKey>());
            return result;
        }

        internal int Query(WorldPoint point, double radius, List<WorldArea> result, HashSet<SceneKey> seen)
        {
            if (!WorldPoint.Finite(radius) || radius < 0) throw new ArgumentOutOfRangeException(nameof(radius));
            var min = new WorldPoint(point.X - radius, point.Z - radius);
            var max = new WorldPoint(point.X + radius, point.Z + radius);
            var (left, right, bottom, top) = Cells(min, max);
            result.Clear();
            seen.Clear();
            for (long x = left; x <= right; x++)
            for (long z = bottom; z <= top; z++)
                if (_grid.TryGetValue(((int)x, (int)z), out var list))
                    foreach (var area in list)
                        if (seen.Add(area.Key) && area.DistanceSquared(point) <= radius * radius)
                            result.Add(area);
            return seen.Count;
        }

        public bool Contains(SceneKey key) => _areas.ContainsKey(key);
    }
}
