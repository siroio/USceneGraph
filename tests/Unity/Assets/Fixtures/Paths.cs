namespace USceneGraph.Fixtures
{
    public static class Paths
    {
        public const string GraphCatalog = "Assets/Scenes/Town.asset";
        public const string PreloadCatalog = "Assets/Scenes/World.asset";
        public const string Profile = "Assets/Fixtures/SceneGeneration.asset";
        public const string JourneyCatalog = "Assets/Scenes/ZoneDemo.asset";
        public const string Navigation = "Assets/Scenes/Navigation.asset";
        public const string WorldMap = "Assets/Scenes/WorldMap.asset";
        public const string WorldWorkset = "Assets/Scenes/WorldEditing.asset";
        public const string Bootstrap = "Assets/Scenes/Bootstrap.unity";
        public const string Terrain = "Assets/Scenes/Terrain.unity";
        public const string East = "Assets/Scenes/East/Area.unity";
        public const string West = "Assets/Scenes/West/Area.unity";
        public const string Audio = "Assets/Scenes/Audio.unity";
        public const string Debug = "Assets/Scenes/DebugOverlay.unity";
        public const string Plain = "Assets/Scenes/Plain.unity";
        public const string Missing = "Assets/Scenes/MissingEntry.unity";
        public const string Duplicate = "Assets/Scenes/DuplicateEntry.unity";

        public static SceneCatalog Catalog() => new SceneCatalog(new[]
        {
            SceneDefinition.ForAsset("Terrain", Terrain),
            SceneDefinition.ForAsset("A", East, "Terrain"),
            SceneDefinition.ForAsset("B", West, "Terrain"),
            SceneDefinition.ForAsset("Audio", Audio),
            SceneDefinition.ForAsset("Plain", Plain),
            SceneDefinition.ForAsset("NoEntry", Missing),
            SceneDefinition.ForAsset("TwoEntries", Duplicate)
        });
    }
}
