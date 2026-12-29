using System;
using System.Linq;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;
using USceneGraph.Streaming;

namespace USceneGraph.Unity.Editor
{
    [CustomEditor(typeof(WorldMapAsset))]
    internal sealed class WorldMapInspector : UnityEditor.Editor
    {
        private readonly BoxBoundsHandle _handle = new() { axes = PrimitiveBoundsHandle.Axes.X | PrimitiveBoundsHandle.Axes.Z };
        private readonly Plane[] _planes = new Plane[6];
        private SceneCatalogAsset _catalog;
        private int _selected;
        private int _revision = -1;
        private GUIContent[] _names = Array.Empty<GUIContent>();
        private float _radius;
        private string _error;

        private void OnEnable()
        {
            _catalog = AssetDatabase.FindAssets("t:SceneCatalogAsset").Select(AssetDatabase.GUIDToAssetPath)
                .OrderBy(path => path, StringComparer.Ordinal).Select(AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>)
                .FirstOrDefault(asset => asset && asset.world == target);
            _radius = ((WorldMapAsset)target).enterRadius;
            SceneView.duringSceneGui += DrawMap;
        }

        private void OnDisable()
        {
            SceneView.duringSceneGui -= DrawMap;
            SceneView.RepaintAll();
        }

        private static Bounds ToBounds(Rect rect) => new(new Vector3(rect.center.x, 0, rect.center.y),
            new Vector3(rect.width, 0, rect.height));

        internal static void Move(WorldMapAsset map, int selected, Bounds bounds)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode ||
                (EditorUtility.IsPersistent(map) && !AssetDatabase.IsOpenForEdit(map))) return;
            var next = new Rect(bounds.min.x, bounds.min.z, bounds.size.x, bounds.size.z);
            if (!(next.width > 0 && next.height > 0)) return;
            var item = map.areas[selected];
            if (item.bounds == next) return;
            _ = new WorldArea(item.key, next.xMin, next.yMin, next.xMax, next.yMax);
            Undo.RecordObject(map, "World Map Bounds");
            item.bounds = next;
            EditorUtility.SetDirty(map);
        }

        internal static SceneAsset[] Nearby(SceneCatalogAsset asset, int selected, float distance)
        {
            var catalog = asset.Build();
            var map = asset.world;
            if (!map) throw new ArgumentException("World Map を指定してください。");
            var source = map.areas[selected];
            var point = new WorldPoint(source.bounds.center.x, source.bounds.center.y);
            return map.Build().Around(point, distance).OrderByDescending(a => a.Key == source.key).ThenBy(a => a.Key)
                .Select(area =>
                {
                    var scene = AssetDatabase.LoadAssetAtPath<SceneAsset>(catalog[area.Key].AssetId);
                    return scene ? scene : throw new ArgumentException("SceneAsset が見つかりません　" + area.Key);
                }).ToArray();
        }

        public override void OnInspectorGUI()
        {
            var map = (WorldMapAsset)target;
            using (new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode))
            {
                if (map.areas.Length != 0)
                {
                    _selected = Mathf.Clamp(_selected, 0, map.areas.Length - 1);
                    EditorGUILayout.LabelField("Scene ビューで区画を編集", EditorStyles.boldLabel);
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        using (var edited = new EditorGUI.ChangeCheckScope())
                        {
                            var revision = EditorUtility.GetDirtyCount(map);
                            if (_revision != revision || _names.Length != map.areas.Length)
                            {
                                _names = map.areas.Select(a => new GUIContent(a.key)).ToArray();
                                _revision = revision;
                            }
                            _selected = EditorGUILayout.Popup(_selected, _names);
                            if (edited.changed) SceneView.RepaintAll();
                        }
                        if (GUILayout.Button("表示", GUILayout.Width(58)) && SceneView.lastActiveSceneView)
                            SceneView.lastActiveSceneView.Frame(ToBounds(map.areas[_selected].bounds), false);
                    }
                    _catalog = (SceneCatalogAsset)EditorGUILayout.ObjectField("カタログ", _catalog, typeof(SceneCatalogAsset), false);
                    _radius = Mathf.Max(0, EditorGUILayout.FloatField("中心からの範囲", _radius));
                    using (new EditorGUI.DisabledScope(!_catalog || _catalog.world != map))
                        if (GUILayout.Button("周辺区画を作業セットの下書きに追加"))
                        {
                            try
                            {
                                _error = null;
                                SceneGraphWindow.ShowAreas(_catalog, Nearby(_catalog, _selected, _radius));
                            }
                            catch (Exception error) { _error = error.Message; }
                        }
                    if (!_catalog || _catalog.world != map)
                        EditorGUILayout.HelpBox("この World Map を参照する Scene Catalog を選択してください。", MessageType.Info);
                    if (!string.IsNullOrEmpty(_error)) EditorGUILayout.HelpBox(_error, MessageType.Error);
                    EditorGUILayout.Space();
                }
                if (DrawDefaultInspector()) SceneView.RepaintAll();
            }
        }

        private void DrawMap(SceneView view)
        {
            if (!target || Selection.activeObject != target || !view.camera || EditorApplication.isPlayingOrWillChangePlaymode) return;
            var map = (WorldMapAsset)target;
            if (map.areas.Length == 0) return;
            _selected = Mathf.Clamp(_selected, 0, map.areas.Length - 1);
            GeometryUtility.CalculateFrustumPlanes(view.camera, _planes);
            for (int i = 0; i < map.areas.Length; i++)
            {
                var area = map.areas[i];
                var bounds = ToBounds(area.bounds);
                if (!GeometryUtility.TestPlanesAABB(_planes, bounds)) continue;
                var size = HandleUtility.GetHandleSize(bounds.center);
                if (i != _selected)
                {
                    Handles.DrawWireCube(bounds.center, bounds.size);
                    if (Mathf.Min(bounds.size.x, bounds.size.z) < size) continue;
                    if (Handles.Button(bounds.center, Quaternion.identity, size * .06f, size * .09f, Handles.DotHandleCap))
                    {
                        _selected = i;
                        Repaint();
                    }
                }
                Handles.Label(bounds.center + Vector3.right * (size * .12f), area.key);
            }
            var selected = map.areas[_selected];
            if (string.IsNullOrWhiteSpace(selected.key)) return;
            var current = ToBounds(selected.bounds);
            _handle.center = current.center;
            _handle.size = current.size;
            using (var change = new EditorGUI.ChangeCheckScope())
            {
                _handle.DrawHandle();
                var snap = EditorSnapSettings.move;
                var center = Handles.Slider2D(_handle.center, Vector3.up, Vector3.right, Vector3.forward,
                    HandleUtility.GetHandleSize(_handle.center) * .09f, Handles.DotHandleCap, new Vector2(snap.x, snap.z));
                if (change.changed)
                {
                    Move(map, _selected, new Bounds(center, _handle.size));
                    Repaint();
                }
            }
        }
    }
}
