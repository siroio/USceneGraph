using System;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using USceneGraph.Fixtures;
using USceneGraph.Unity;
using USceneGraph.Unity.Editor;

namespace USceneGraph.Tests
{
    public sealed class JourneyDemo : EditorWindow
    {
        private JourneySession _demo;
        private bool _busy;
        private int _generation;
        private Action _refresh;

        [MenuItem("Tools/USceneGraph Demo/Journey")]
        public static void Open() => GetWindow<JourneyDemo>("Journey");

        private void OnEnable() => EditorApplication.playModeStateChanged += Change;
        private void OnDisable()
        {
            EditorApplication.playModeStateChanged -= Change;
            Shutdown();
        }

        private void Change(PlayModeStateChange change)
        {
            if (change == PlayModeStateChange.ExitingPlayMode) Shutdown();
            if (change is PlayModeStateChange.EnteredPlayMode or PlayModeStateChange.EnteredEditMode) CreateGUI();
        }

        public void CreateGUI()
        {
            if (_demo != null) Shutdown();
            _refresh = null;
            var root = rootVisualElement;
            root.Clear();
            if (!EditorApplication.isPlaying)
            {
                root.Add(new HelpBox("Bootstrap シーンで再生すると開始できます。", HelpBoxMessageType.Info));
                return;
            }

            var body = new VisualElement();
            var status = new Label("Scene Graph の右側で「画面」と「ワールド」を切り替えられます。");
            status.style.whiteSpace = WhiteSpace.Normal;
            root.Add(status);
            root.Add(new Button(SceneGraphWindow.Open) { text = "Scene Graph を開く" });
            Button Command(string text, Func<Task> action)
            {
                var button = new Button(() => Perform(action)) { text = text };
                root.Add(button);
                return button;
            }
            var start = Command("デモ開始", async () =>
            {
                if (_demo != null) return;
                var asset = AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>(Paths.JourneyCatalog);
                var session = _demo = new JourneySession(asset, body);
                try { await session.StartAsync(); }
                catch
                {
                    if (_demo == session) await StopAsync();
                    throw;
                }
            });
            var east = Command("東区画へ", () => _demo.TravelAsync(JourneySession.East));
            var west = Command("西区画へ", () => _demo.TravelAsync(JourneySession.West));
            var stop = Command("終了して解放", StopAsync);
            root.Add(body);
            void Refresh()
            {
                start.SetEnabled(!_busy && _demo == null);
                east.SetEnabled(!_busy && _demo != null);
                west.SetEnabled(!_busy && _demo != null);
                stop.SetEnabled(!_busy && _demo != null);
            }
            _refresh = Refresh;
            Refresh();
        }

        private async void Perform(Func<Task> action)
        {
            if (_busy) return;
            int generation = _generation;
            _busy = true;
            _refresh?.Invoke();
            try { await action(); }
            catch (Exception error) { if (generation == _generation) Debug.LogException(error); }
            finally
            {
                if (generation == _generation)
                {
                    _busy = false;
                    _refresh?.Invoke();
                }
            }
        }

        private async void Shutdown()
        {
            // Closing the window must release the host even during a load or transfer.
            _refresh = null;
            int generation = ++_generation;
            _busy = true;
            try { await StopAsync(); }
            catch (Exception error) { Debug.LogException(error); }
            finally
            {
                if (generation == _generation)
                {
                    _busy = false;
                    _refresh?.Invoke();
                }
            }
        }

        private async Task StopAsync()
        {
            var previous = _demo;
            _demo = null;
            if (previous != null) await previous.DisposeAsync();
        }
    }
}
