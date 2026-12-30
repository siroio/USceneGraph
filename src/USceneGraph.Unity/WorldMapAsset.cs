using System;
using System.Linq;
using UnityEngine;
using USceneGraph.Streaming;

namespace USceneGraph.Unity
{
    /// <summary>ワールドの区画、距離、先読みと予算を Inspector で編集するアセット。</summary>
    [CreateAssetMenu(menuName = "USceneGraph/World Map", fileName = "WorldMap")]
    public sealed class WorldMapAsset : ScriptableObject
    {
        /// <summary>Inspector で設定する一つの区画。</summary>
        [Serializable]
        public sealed class Area
        {
            /// <summary>この区画をロードするためのシーンキー。</summary>
            public string key = "";

            /// <summary>XZ 平面の長方形。Rect の Y 軸をワールドの Z 軸として扱う。</summary>
            [Tooltip("ワールド座標の X、Z、幅、奥行き")] public Rect bounds = new(0, 0, 100, 100);

            /// <summary>条件が同じ区画の間での取得優先度。大きい値を優先する。</summary>
            public int priority;
        }

        /// <summary>シーンキーに紐付けた区画一覧。</summary>
        public Area[] areas = Array.Empty<Area>();

        /// <summary>近傍検索に使う正方形の一辺の長さ。</summary>
        [Min(.01f)] public float cellSize = 100;

        /// <summary>区画の稼働を開始する距離。</summary>
        [Min(0)] public float enterRadius = 100;

        /// <summary>稼働中の区画を維持する距離。進入半径以上を指定する。</summary>
        [Min(0)] public float exitRadius = 140;

        /// <summary>退出半径を越えた後の猶予秒数。</summary>
        [Min(0)] public float exitGraceSeconds = 3;

        /// <summary>先読みの半径。0 で無効。</summary>
        [Min(0)] public float preloadRadius;

        /// <summary>常駐シーンの推定容量上限。単位は MiB。アセット上の 0 は無制限を表す。</summary>
        [Min(0)] public int maxResidentMiB;

        /// <summary>同時に開始する区画取得の上限。</summary>
        [Min(1)] public int concurrentRequests = 4;

        /// <summary>半径や予算、区画の範囲、カタログへの登録を検証する。</summary>
        /// <param name="catalog">区画のキーを登録したカタログ。</param>
        public void Validate(SceneCatalog catalog)
        {
            Options().Validate();
            foreach (var area in Build().Areas)
                if (!catalog.Contains(area.Key)) throw new ArgumentException("Unknown world area " + area.Key);
        }

        /// <summary>区画の範囲とセルの大きさから実行時の空間索引を作る。</summary>
        /// <returns>設定した区画を座標やキーで検索できる空間索引。</returns>
        public WorldIndex Build() => new(areas.Select(a => new WorldArea(a.key,
            a.bounds.xMin, a.bounds.yMin, a.bounds.xMax, a.bounds.yMax, a.priority)), cellSize);

        /// <summary>距離、猶予、同時取得数と予算を実行時の設定に変換する。</summary>
        /// <returns>ワールドの更新と区画の選択に使う新しい設定。</returns>
        public WorldOptions Options() => new()
        {
            EnterRadius = enterRadius,
            ExitRadius = exitRadius,
            ExitGraceSeconds = exitGraceSeconds,
            PreloadRadius = preloadRadius,
            ConcurrentRequests = concurrentRequests,
            MaxResidentMiB = maxResidentMiB == 0 ? long.MaxValue : maxResidentMiB
        };

        /// <summary>Unity の位置から高さを除いて XZ 平面の位置を作る。</summary>
        /// <param name="position">Unity のワールド座標。</param>
        /// <returns>X と Z の座標を使ったワールド上の点。</returns>
        public static WorldPoint Point(Vector3 position) => new(position.x, position.z);
    }
}
