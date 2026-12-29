using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace USceneGraph.Unity.Editor
{
    public sealed class SceneGraphWindow : EditorWindow
    {
        [SerializeField] private SceneCatalogAsset catalog;
        [SerializeField] private WorksetDraft workset = new();
        [SerializeField] private string testOnPlay;
        [SerializeField] private bool editRequested;
        [SerializeField] private string editSelection;
        private bool _enteredPlay;
        private readonly Dictionary<string, IndexedScene> _index = new(StringComparer.Ordinal);
        private readonly Queue<string> _paths = new();
        private readonly SceneIndex _reader = new();
        private LiveGraph _live;
        private Guid _preferred;
        private GraphPanel _panel;
        private bool _play;
        private bool _force;
        private bool _dirty;
        private bool _reading;
        private bool _reset;
        private double _next;
        private int _catalogRevision;
        private int _total;

        [MenuItem("Window/USceneGraph/Scene Graph")]
        public static void Open() => ShowCatalog(Selection.activeObject as SceneCatalogAsset);

        [UnityEditor.Callbacks.OnOpenAsset]
        private static bool OpenCatalog(EntityId id, int line)
        {
            var item = EditorUtility.EntityIdToObject(id);
            if (item is SceneWorkset set && set.catalog && !EditorApplication.isPlayingOrWillChangePlaymode)
            {
                ShowCatalog(set.catalog).UseWorkset(set);
                return true;
            }
            if (item is not SceneCatalogAsset asset) return false;
            ShowCatalog(asset);
            return true;
        }

        internal static SceneGraphWindow ShowCatalog(SceneCatalogAsset asset)
        {
            bool first = !HasOpenInstances<SceneGraphWindow>();
            var window = GetWindow<SceneGraphWindow>("Scene Graph");
            if (first && !window.docked)
            {
                var main = EditorGUIUtility.GetMainWindowPosition();
                var size = Vector2.Max(window.minSize, Vector2.Min(main.size * .9f, new Vector2(1460, 850)));
                window.position = new Rect(main.center - size / 2, size);
            }
            if (asset) window.UseCatalog(asset);
            if (first || asset)
            {
                window.editRequested = true;
                if (!EditorApplication.isPlayingOrWillChangePlaymode) window._panel?.Edit(true);
            }
            window.Show();
            return window;
        }

        internal static void Reveal(SceneCatalogAsset asset, string key)
        {
            var window = ShowCatalog(asset);
            window.editSelection = "scene/" + key;
            window._panel?.Select(window.editSelection);
            window._reset = true;
            window.Invalidate();
        }

        internal static void ShowAreas(SceneCatalogAsset source, SceneAsset[] scenes)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || scenes.Length == 0) return;
            var window = ShowCatalog(source);
            window.workset.UseCatalog(source);
            // Stage into the window's scratch selection, never silently edit a saved workset.
            window.workset.Load(null);
            window.workset.Set(window.workset.Scenes.Concat(scenes), scenes[0]);
            window.workset.visible = true;
            window._panel?.ShowWorkset();
            window._panel?.RefreshWorkset();
        }

        internal void UseWorkset(SceneWorkset set)
        {
            UseCatalog(set.catalog);
            workset.UseCatalog(set.catalog);
            workset.Load(set);
            workset.visible = true;
            _panel?.ShowWorkset(set);
        }

        internal void UseCatalog(SceneCatalogAsset asset)
        {
            if (asset == catalog) return;
            catalog = asset;
            editSelection = null;
            editRequested = asset;
            if (!_play)
            {
                _panel?.Mode(false, asset);
                _panel?.Display(null, true);
            }
            _reset = true;
            Invalidate();
        }

        internal void QueueTest(string key)
        {
            if (!catalog || !catalog.Build().Contains(key))
                throw new InvalidOperationException("カタログにないシーンです。");
            if (catalog.testStartScene && catalog.scenes.Any(entry =>
                entry.assetPath == AssetDatabase.GetAssetPath(catalog.testStartScene)))
                throw new InvalidOperationException("テスト起点は管理対象外の Bootstrap を選んでください。");
            TestStartScene.Apply(catalog.testStartScene);
            testOnPlay = key;
        }

        private void StartTest(string key)
        {
            if (!catalog || EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling) return;
            try { QueueTest(key); }
            catch (Exception error)
            {
                ShowNotification(new GUIContent(error.Message));
                return;
            }
            EditorApplication.EnterPlaymode();
            EditorApplication.delayCall += () =>
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode) return;
                if (this) testOnPlay = null;
                TestStartScene.RestoreIfCancelled();
            };
        }

        private void OnEnable()
        {
            titleContent = new GUIContent("Scene Graph");
            minSize = new Vector2(840, 440);
            if (!EditorApplication.isPlayingOrWillChangePlaymode) testOnPlay = null;
            EditorApplication.update += Sample;
            EditorApplication.playModeStateChanged += ChangeMode;
            EditorApplication.projectChanged += Invalidate;
            EditorBuildSettings.sceneListChanged += Invalidate;
            EditorSceneManager.sceneOpened += Opened;
            EditorSceneManager.activeSceneChangedInEditMode += ActiveChanged;
            EditorSceneManager.sceneClosed += Changed;
            EditorSceneManager.sceneSaved += Changed;
            Undo.postprocessModifications += Edited;
            EditorSceneManager.sceneDirtied += Changed;
            Undo.undoRedoPerformed += Invalidate;
        }

        private void RememberEditSelection()
        {
            if (_play || _panel?.Document == null) return;
            editRequested = _panel.Editing;
            editSelection = _panel.SelectionId;
        }

        private void OnDisable()
        {
            RememberEditSelection();
            EditorApplication.update -= Sample;
            EditorApplication.playModeStateChanged -= ChangeMode;
            EditorApplication.projectChanged -= Invalidate;
            EditorBuildSettings.sceneListChanged -= Invalidate;
            EditorSceneManager.sceneOpened -= Opened;
            EditorSceneManager.activeSceneChangedInEditMode -= ActiveChanged;
            EditorSceneManager.sceneClosed -= Changed;
            EditorSceneManager.sceneSaved -= Changed;
            Undo.postprocessModifications -= Edited;
            EditorSceneManager.sceneDirtied -= Changed;
            Undo.undoRedoPerformed -= Invalidate;
            _live = null;
            _panel?.EndTest();
            _panel = null;
        }

        public void CreateGUI()
        {
            _panel?.EndTest();
            rootVisualElement.Clear();
            _panel = new GraphPanel(UseCatalog, id =>
            {
                _preferred = id;
                _next = 0;
            }, Refresh, workset);
            _panel.StartTest = StartTest;
            rootVisualElement.Add(_panel);
            Begin(EditorApplication.isPlaying);
        }

        private void ChangeMode(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.ExitingEditMode) RememberEditSelection();
            if (state == PlayModeStateChange.ExitingPlayMode) _panel?.EndTest();
            if (state != PlayModeStateChange.EnteredPlayMode && state != PlayModeStateChange.EnteredEditMode) return;
            _enteredPlay = state == PlayModeStateChange.EnteredPlayMode;
            if (!_enteredPlay) testOnPlay = null;
            Begin(_enteredPlay);
        }

        private void Begin(bool play)
        {
            _play = play;
            _live = play ? new LiveGraph() : null;
            _preferred = default;
            _paths.Clear();
            _index.Clear();
            _dirty = _reset = true;
            _force = false;
            _next = 0;
            _panel?.Mode(play, catalog);
            _panel?.Progress("");
            _panel?.Display(null, true);
        }

        private void Opened(Scene scene, OpenSceneMode mode) => Changed(scene);

        private void ActiveChanged(Scene previous, Scene next)
        {
            if (!_reading && !_play) _panel?.RefreshWorkset();
        }

        private void Changed(Scene scene)
        {
            if (!_reading && (!scene.IsValid() || !EditorSceneManager.IsPreviewScene(scene))) Invalidate();
        }

        private UndoPropertyModification[] Edited(UndoPropertyModification[] changes)
        {
            if (_play || _reading) return changes;
            foreach (var change in changes)
            {
                var target = change.currentValue?.target;
                if (target == catalog || (workset.File && target == workset.File))
                {
                    _catalogRevision = int.MinValue;
                    _next = 0;
                }
                else if (target is Component component && component && component.gameObject.scene.IsValid())
                {
                    Invalidate();
                    break;
                }
            }
            return changes;
        }

        private void Invalidate()
        {
            if (_play) return;
            _dirty = true;
            _next = 0;
        }

        private void Refresh()
        {
            _force = _dirty = true;
            _next = 0;
        }

        private void Sample()
        {
            if (_panel == null || EditorApplication.isCompiling || EditorApplication.isUpdating ||
                EditorApplication.isPlayingOrWillChangePlaymode != EditorApplication.isPlaying) return;
            if (_play != EditorApplication.isPlaying) Begin(EditorApplication.isPlaying);
            double now = EditorApplication.timeSinceStartup;
            if (_paths.Count == 0 && now < _next) return;
            _next = now + .2;

            if (_play)
            {
                if (_enteredPlay && !string.IsNullOrWhiteSpace(testOnPlay))
                {
                    string key = testOnPlay;
                    testOnPlay = null;
                    _panel.BeginTest(catalog, key);
                }
                if (_panel.Frozen) return;
                bool changed = _live.Poll(_preferred, _force);
                if (changed || _dirty)
                {
                    var doc = _live.Document;
                    var id = doc?.Sample.RuntimeId ?? default;
                    _panel.Hosts(_live.RuntimeIds, id);
                    _panel.Display(doc, _reset || id != _panel.Document?.Sample.RuntimeId);
                    _preferred = id;
                    _dirty = _force = _reset = false;
                }
                _panel.ShowActivities(_live.Navigation, _live.World);
                _panel.Tick(now - _live.CapturedAt);
                return;
            }

            if (_dirty || _catalogRevision != (catalog ? EditorUtility.GetDirtyCount(catalog) : -1))
            {
                bool rescan = _dirty || _force || _reset;
                _dirty = false;
                if (!catalog)
                {
                    catalog = AssetDatabase.FindAssets("t:SceneCatalogAsset")
                        .Select(AssetDatabase.GUIDToAssetPath).OrderBy(s => s, StringComparer.Ordinal)
                        .Select(AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>).FirstOrDefault();
                    _reset = true;
                }
                _catalogRevision = catalog ? EditorUtility.GetDirtyCount(catalog) : -1;
                _panel.Mode(false, catalog);
                if (_reset && catalog && editRequested && !_panel.Editing) _panel.Edit(true);
                _paths.Clear();
                // A layout, port or estimate edit must not reopen every scene in a large world.
                if (rescan) _index.Clear();
                if (catalog && catalog.scenes != null)
                    foreach (var path in catalog.scenes.Select(e => e?.assetPath)
                        .Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.Ordinal))
                        if (!_index.ContainsKey(path)) _paths.Enqueue(path);
                _total = _paths.Count;
                if (_total == 0) FinishIndex();
            }
            if (_paths.Count == 0) return;

            // Keep interaction available between scene imports. Never save a user's open scenes.
            string next = _paths.Dequeue();
            _reading = true;
            try { _index[next] = _reader.Read(next, _force); }
            catch (Exception error)
            {
                _index[next] = new IndexedScene { Path = next, Errors = { "検査失敗  " + error.Message } };
            }
            finally { _reading = false; }
            _panel.Progress($"検査 {_total - _paths.Count}/{_total}");
            if (_paths.Count == 0) FinishIndex();
        }

        private void FinishIndex()
        {
            _panel.Display(catalog ? GraphDocument.Authoring(catalog, _index) : null, _reset, editSelection);
            _panel.Progress("");
            _force = _reset = false;
        }
    }
}
