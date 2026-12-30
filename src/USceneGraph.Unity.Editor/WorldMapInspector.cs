using System;
using System.Linq;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;
using USceneGraph.Streaming;

namespace USceneGraph.Unity.Editor
{
    /// <summary>ワールドの区画を Inspector と Scene ビューで編集し、周辺のシーンを作業セットに渡す。</summary>
    [CustomEditor(typeof(WorldMapAsset))]
    internal sealed class WorldMapInspector : UnityEditor.Editor
    {
        /// <summary>XZ 平面で区画の範囲を調整する Unity 標準の境界ハンドル。</summary>
        private readonly BoxBoundsHandle _handle = new() { axes = PrimitiveBoundsHandle.Axes.X | PrimitiveBoundsHandle.Axes.Z };

        /// <summary>Scene ビューのカメラから見える区画を絞るための視錐台の各面。</summary>
        private readonly Plane[] _planes = new Plane[6];

        /// <summary>区画キーからシーンアセットを解決するためのカタログ。</summary>
        private SceneCatalogAsset _catalog;

        /// <summary>現在編集する区画の配列内の位置。</summary>
        private int _selected;

        /// <summary>区画一覧の表示名を作り直す必要があるか調べる変更回数。</summary>
        private int _revision = -1;

        /// <summary>一覧で選択できる区画名と補足表示。</summary>
        private GUIContent[] _names = Array.Empty<GUIContent>();

        /// <summary>作業セットへ周辺のシーンを取り込むときの検索半径。</summary>
        private float _radius;

        /// <summary>境界やシーンを解決できなかった場合に表示するメッセージ。</summary>
        private string _error;

        /// <summary>区画の表示と操作を Scene ビューへ登録する。</summary>
        private void OnEnable()
        {
            _catalog = AssetDatabase.FindAssets("t:SceneCatalogAsset").Select(AssetDatabase.GUIDToAssetPath)
                .OrderBy(path => path, StringComparer.Ordinal).Select(AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>)
                .FirstOrDefault(asset => asset && asset.world == target);
            _radius = ((WorldMapAsset)target).enterRadius;
            SceneView.duringSceneGui += DrawMap;
        }

        /// <summary>Inspector を閉じたときに Scene ビューの描画通知を解除する。</summary>
        private void OnDisable()
        {
            SceneView.duringSceneGui -= DrawMap;
            SceneView.RepaintAll();
        }

        /// <summary>ワールド定義の矩形を Unity の XZ 平面上の境界へ変換する。</summary>
        private static Bounds ToBounds(Rect rect) => new(new Vector3(rect.center.x, 0, rect.center.y),
            new Vector3(rect.width, 0, rect.height));

        /// <summary>有効な寸法へ変更した場合だけ Undo を記録して選択区画の境界を更新する。</summary>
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

        /// <summary>選択区画を先頭に、指定距離以内の区画を編集用のシーンアセットへ解決する。</summary>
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

        /// <summary>対象区画と検索半径を選択し、周囲のシーンを作業セットで確認する操作を表示する。</summary>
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

        /// <summary>Scene ビューで見える区画の境界を描き、選択中のものをハンドルで調整する。</summary>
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
