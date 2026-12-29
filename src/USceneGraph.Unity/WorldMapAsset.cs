using System;
using System.Linq;
using UnityEngine;
using USceneGraph.Streaming;

namespace USceneGraph.Unity
{
    [CreateAssetMenu(menuName = "USceneGraph/World Map", fileName = "WorldMap")]
    public sealed class WorldMapAsset : ScriptableObject
    {
        [Serializable]
        public sealed class Area
        {
            public string key = "";
            [Tooltip("ワールド座標の X、Z、幅、奥行き")] public Rect bounds = new(0, 0, 100, 100);
            public int priority;
        }

        public Area[] areas = Array.Empty<Area>();
        [Min(.01f)] public float cellSize = 100;
        [Min(0)] public float enterRadius = 100;
        [Min(0)] public float exitRadius = 140;
        [Min(0)] public float exitGraceSeconds = 3;
        [Min(0)] public float preloadRadius;
        [Min(0)] public int maxResidentMiB;
        [Min(1)] public int concurrentRequests = 4;

        public void Validate(SceneCatalog catalog)
        {
            Options().Validate();
            foreach (var area in Build().Areas)
                if (!catalog.Contains(area.Key)) throw new ArgumentException("Unknown world area " + area.Key);
        }

        public WorldIndex Build() => new(areas.Select(a => new WorldArea(a.key,
            a.bounds.xMin, a.bounds.yMin, a.bounds.xMax, a.bounds.yMax, a.priority)), cellSize);

        public WorldOptions Options() => new()
        {
            EnterRadius = enterRadius,
            ExitRadius = exitRadius,
            ExitGraceSeconds = exitGraceSeconds,
            PreloadRadius = preloadRadius,
            ConcurrentRequests = concurrentRequests,
            MaxResidentMiB = maxResidentMiB == 0 ? long.MaxValue : maxResidentMiB
        };

        public static WorldPoint Point(Vector3 position) => new(position.x, position.z);
    }
}
