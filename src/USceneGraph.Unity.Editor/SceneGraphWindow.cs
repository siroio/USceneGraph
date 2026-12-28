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
        public static void Open() => GetWindow<SceneGraphWindow>("Scene Graph").Show();

        private void OnEnable()
        {
            titleContent = new GUIContent("Scene Graph");
            minSize = new Vector2(840, 440);
            EditorApplication.update += Sample;
            EditorApplication.playModeStateChanged += ChangeMode;
            EditorApplication.projectChanged += Invalidate;
            EditorBuildSettings.sceneListChanged += Invalidate;
            EditorSceneManager.sceneClosed += Changed;
            EditorSceneManager.sceneSaved += Changed;
            Undo.postprocessModifications += Edited;
            EditorSceneManager.sceneDirtied += Changed;
            Undo.undoRedoPerformed += Invalidate;
        }

        private void OnDisable()
        {
            EditorApplication.update -= Sample;
            EditorApplication.playModeStateChanged -= ChangeMode;
            EditorApplication.projectChanged -= Invalidate;
            EditorBuildSettings.sceneListChanged -= Invalidate;
            EditorSceneManager.sceneClosed -= Changed;
            EditorSceneManager.sceneSaved -= Changed;
            Undo.postprocessModifications -= Edited;
            EditorSceneManager.sceneDirtied -= Changed;
            Undo.undoRedoPerformed -= Invalidate;
            _live = null;
            _panel = null;
        }

        public void CreateGUI()
        {
            rootVisualElement.Clear();
            _panel = new GraphPanel(asset =>
            {
                catalog = asset;
                _reset = true;
                Invalidate();
            }, id =>
            {
                _preferred = id;
                _next = 0;
            }, Refresh);
            rootVisualElement.Add(_panel);
            Begin(EditorApplication.isPlaying);
        }

        private void ChangeMode(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.EnteredPlayMode || state == PlayModeStateChange.EnteredEditMode)
                Begin(state == PlayModeStateChange.EnteredPlayMode);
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
                if (target == catalog || (target is Component component && component && component.gameObject.scene.IsValid()))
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
                _panel.Tick(now - _live.CapturedAt);
                return;
            }

            if (_dirty || _catalogRevision != (catalog ? EditorUtility.GetDirtyCount(catalog) : -1))
            {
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
                _paths.Clear();
                _index.Clear();
                if (catalog && catalog.scenes != null)
                    foreach (var path in catalog.scenes.Select(e => e?.assetPath)
                        .Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.Ordinal))
                        _paths.Enqueue(path);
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
            _panel.Display(catalog ? GraphDocument.Authoring(catalog, _index) : null, _reset);
            _panel.Progress("");
            _force = _reset = false;
        }
    }
}
