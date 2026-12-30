using System;
using System.Collections.Generic;
using System.Linq;

namespace USceneGraph.Streaming
{
    /// <summary>ワールドの水平面上にある有限の座標。</summary>
    public readonly struct WorldPoint
    {
        /// <summary>X 軸方向の位置。</summary>
        public double X { get; }

        /// <summary>Z 軸方向の位置。</summary>
        public double Z { get; }

        /// <summary>XZ 平面の座標を作る。</summary>
        /// <param name="x">X 座標。</param>
        /// <param name="z">Z 座標。</param>
        /// <exception cref="ArgumentOutOfRangeException">いずれかの値が無限大または非数の場合。</exception>
        public WorldPoint(double x, double z)
        {
            if (!Finite(x) || !Finite(z)) throw new ArgumentOutOfRangeException(nameof(x));
            X = x;
            Z = z;
        }

        /// <summary>空間検索に使える有限の数かを調べる。</summary>
        internal static bool Finite(double n) => !double.IsNaN(n) && !double.IsInfinity(n);
    }

    /// <summary>一つのシーンに対応する XZ 平面上の長方形。最小側の境界を含み、最大側の境界は含まない。</summary>
    public sealed class WorldArea
    {
        /// <summary>この区画に対応するシーンキー。</summary>
        public SceneKey Key { get; }

        /// <summary>区画の最小座標。境界上の点を含む。</summary>
        public WorldPoint Min { get; }

        /// <summary>区画の最大座標。境界上の点を含まない。</summary>
        public WorldPoint Max { get; }

        /// <summary>同じ稼働条件の区画を取得するときの優先度。大きいほど先に取得する。</summary>
        public int Priority { get; }

        /// <summary>一つのシーンに正の幅と奥行きを持つ範囲を割り当てる。</summary>
        /// <param name="key">対象のシーン。</param>
        /// <param name="minX">X 軸の下限。</param>
        /// <param name="minZ">Z 軸の下限。</param>
        /// <param name="maxX">X 軸の上限。</param>
        /// <param name="maxZ">Z 軸の上限。</param>
        /// <param name="priority">取得時の優先度。</param>
        public WorldArea(SceneKey key, double minX, double minZ, double maxX, double maxZ, int priority = 0)
        {
            if (key == default || minX >= maxX || minZ >= maxZ)
                throw new ArgumentException("A world area requires a scene and positive XZ bounds.");
            Key = key;
            Min = new WorldPoint(minX, minZ);
            Max = new WorldPoint(maxX, maxZ);
            Priority = priority;
        }

        /// <summary>指定した点が区画に属するか、両軸の上限を除いて判定する。</summary>
        /// <param name="point">調べる位置。</param>
        /// <returns>点が両軸で下限以上かつ上限未満なら true。</returns>
        public bool Contains(WorldPoint point) => Min.X <= point.X && point.X < Max.X &&
            Min.Z <= point.Z && point.Z < Max.Z;

        /// <summary>点から長方形までの最短距離の二乗を返す。</summary>
        /// <param name="point">基準となる位置。</param>
        /// <returns>区画内または境界上では 0。</returns>
        public double DistanceSquared(WorldPoint point)
        {
            var dx = Math.Max(0, Math.Max(Min.X - point.X, point.X - Max.X));
            var dz = Math.Max(0, Math.Max(Min.Z - point.Z, point.Z - Max.Z));
            return dx * dx + dz * dz;
        }
    }

    /// <summary>固定サイズの格子を使い、全区画を走査せずに近傍の候補を探す空間索引。</summary>
    public sealed class WorldIndex
    {
        /// <summary>シーンキーを起点にした区画の索引。</summary>
        private readonly Dictionary<SceneKey, WorldArea> _areas = new();

        /// <summary>各セルと交差する候補の一覧。複数セルにまたがる区画は検索時に重複を除く。</summary>
        private readonly Dictionary<(int X, int Z), List<WorldArea>> _grid = new();

        /// <summary>一つの格子の辺の長さ。</summary>
        private readonly double _cell;

        /// <summary>登録した区画の読み取り専用一覧。</summary>
        public IReadOnlyList<WorldArea> Areas { get; }

        /// <summary>シーンキーから対応する区画を取得する。</summary>
        /// <param name="key">登録済みのシーンキー。</param>
        public WorldArea this[SceneKey key] => _areas[key];

        /// <summary>区画を登録して検索用の格子を作る。</summary>
        /// <param name="areas">シーンキーの重複がない区画一覧。</param>
        /// <param name="cellSize">一辺の長さ。ワールド座標と同じ単位の正の値を指定する。</param>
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

        /// <summary>負の座標を含む位置を切り下げてセル番号に変換する。</summary>
        private int Cell(double value) => checked((int)Math.Floor(value / _cell));

        /// <summary>検索範囲をセルの上下限に変換し、走査するセル数を制限する。</summary>
        private (int, int, int, int) Cells(WorldPoint min, WorldPoint max)
        {
            int left = Cell(min.X), right = Cell(max.X), bottom = Cell(min.Z), top = Cell(max.Z);
            if (((double)right - left + 1) * ((double)top - bottom + 1) > 1_000_000)
                throw new ArgumentOutOfRangeException(nameof(max), "The grid is too fine for this query.");
            return (left, right, bottom, top);
        }

        /// <summary>点を含む一つのセルの候補を返す。最終的な所属判定には WorldArea.Contains を使う。</summary>
        internal IReadOnlyList<WorldArea> At(WorldPoint point) =>
            _grid.TryGetValue((Cell(point.X), Cell(point.Z)), out var bucket) ? bucket : Array.Empty<WorldArea>();

        /// <summary>指定した半径内にある区画を重複なく取得する。</summary>
        /// <param name="point">検索の中心。</param>
        /// <param name="radius">長方形までの最大距離。0 以上の有限値。</param>
        /// <returns>境界を含む最短距離が半径以下の区画。</returns>
        public IReadOnlyList<WorldArea> Around(WorldPoint point, double radius)
        {
            var result = new List<WorldArea>();
            Query(point, radius, result, new HashSet<SceneKey>());
            return result;
        }

        /// <summary>観測半径の妥当性と検索セル数を検査する。移動前の確認では候補の走査を行わない。</summary>
        internal (int, int, int, int) QueryBounds(WorldPoint point, double radius)
        {
            if (!WorldPoint.Finite(radius) || radius < 0) throw new ArgumentOutOfRangeException(nameof(radius));
            var min = new WorldPoint(point.X - radius, point.Z - radius);
            var max = new WorldPoint(point.X + radius, point.Z + radius);
            return Cells(min, max);
        }

        /// <summary>作業用のリストと集合を再利用して半径内の区画を抽出し、距離を調べた候補数を返す。</summary>
        internal int Query(WorldPoint point, double radius, List<WorldArea> result, HashSet<SceneKey> seen)
        {
            var (left, right, bottom, top) = QueryBounds(point, radius);
            result.Clear();
            seen.Clear();
            var radiusSquared = radius * radius;
            for (long x = left; x <= right; x++)
            {
                for (long z = bottom; z <= top; z++)
                {
                    if (!_grid.TryGetValue(((int)x, (int)z), out var bucket)) continue;
                    foreach (var area in bucket)
                    {
                        if (!seen.Add(area.Key)) continue;
                        if (area.DistanceSquared(point) <= radiusSquared) result.Add(area);
                    }
                }
            }
            return seen.Count;
        }

        /// <summary>指定したシーンに対応する区画が登録されているかを調べる。</summary>
        /// <param name="key">対象のシーンキー。</param>
        /// <returns>キーに対応する区画が存在する場合に true。</returns>
        public bool Contains(SceneKey key) => _areas.ContainsKey(key);
    }
}
