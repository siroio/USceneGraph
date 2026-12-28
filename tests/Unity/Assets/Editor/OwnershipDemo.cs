using System;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using USceneGraph.Fixtures;
using USceneGraph.Unity;
using USceneGraph.Unity.Editor;

namespace USceneGraph.Tests
{
    // Only in the integration project. The graph itself is always a read-only observer.
    [InitializeOnLoad]
    internal static class OwnershipDemo
    {
        private const string Prefix = "Tools/USceneGraph Demo/";
        private const string StartCommand = Prefix + "1 Start";
        private const string WorldCommand = Prefix + "2 Release World";
        private const string MapCommand = Prefix + "3 Release Map";
        private const string QuestCommand = Prefix + "4 Release Quest";
        private const string StopCommand = Prefix + "5 Stop";

        private static UnitySceneHost _host;
        private static SceneScope _world, _map, _quest;

        static OwnershipDemo()
        {
            EditorApplication.playModeStateChanged += change =>
            {
                if (change == PlayModeStateChange.ExitingPlayMode) Reset();
            };
        }

        private static void Reset()
        {
            _world = _map = _quest = null;
            _host = null;
        }

        [MenuItem(StartCommand, true)]
        private static bool CanStart() => Application.isPlaying && _host == null;
        [MenuItem(WorldCommand, true)]
        private static bool CanReleaseWorld() => _world?.IsOpen == true;
        [MenuItem(MapCommand, true)]
        private static bool CanReleaseMap() => _map?.IsOpen == true;
        [MenuItem(QuestCommand, true)]
        private static bool CanReleaseQuest() => _quest?.IsOpen == true;
        [MenuItem(StopCommand, true)]
        private static bool CanStop() => _host != null && _host.Runtime.Root.IsOpen;

        [MenuItem(StartCommand)]
        private static async void Start()
        {
            if (!CanStart()) return;
            var asset = AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>(Paths.GraphCatalog);
            var host = _host = new UnitySceneHost(asset.Build());
            try
            {
                if (!Application.isBatchMode) SceneGraphWindow.Open();
                var app = host.Runtime.Root;
                _world = app.CreateChild("World");
                _quest = app.CreateChild("Quest");
                _map = app.CreateChild("Map");
                app.CreateChild("HUD").Observe(new SceneRef<GameObject>("A", "Door"), _ => { }, () => { });
                await Task.WhenAll(
                    _world.AcquireAsync("A", SceneMode.Run, "プレイヤーの現在地"),
                    _quest.AcquireAsync("A", SceneMode.Hold, "クエスト 42 の帰還地点"),
                    _map.AcquireAsync("B", SceneMode.Run, "マップを表示中"),
                    app.AcquireAsync("Audio", SceneMode.Run, "BGM"));
            }
            catch (Exception error)
            {
                if (_host != host || !CanStop()) return;
                Debug.LogException(error);
                Stop();
            }
        }

        [MenuItem(WorldCommand)]
        private static void World() => Release(_world);
        [MenuItem(MapCommand)]
        private static void Map() => Release(_map);
        [MenuItem(QuestCommand)]
        private static void Quest() => Release(_quest);

        private static async void Release(SceneScope scope)
        {
            if (scope == null) return;
            try { await scope.DisposeAsync(); }
            catch (Exception error) { Debug.LogException(error); }
        }

        [MenuItem(StopCommand)]
        private static async void Stop()
        {
            var host = _host;
            if (host == null) return;
            try { await host.DisposeAsync(); }
            catch (Exception error) { Debug.LogException(error); }
            finally { if (host == _host) Reset(); }
        }
    }
}
