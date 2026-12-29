using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Experimental.GraphView;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace USceneGraph.Unity.Editor
{
    public sealed class NavigationGraphWindow : EditorWindow
    {
        [SerializeField] private NavigationCatalogAsset asset;
        private NavigationCanvas _canvas;
        private Label _message;
        private ToolbarToggle _tracking;
        private ToolbarButton _current;
        private readonly List<UnitySceneHost> _hosts = new();
        private int _revision;
        private bool _playing;
        private string _last;
        private double _next;

        [MenuItem("Window/USceneGraph/Navigation Graph")]
        private static void OpenSelection() => Open(Selection.activeObject as NavigationCatalogAsset);

        [UnityEditor.Callbacks.OnOpenAsset]
        private static bool OpenAsset(EntityId id, int line)
        {
            if (EditorUtility.EntityIdToObject(id) is not NavigationCatalogAsset data) return false;
            Open(data);
            return true;
        }

        public static NavigationGraphWindow Open(NavigationCatalogAsset data)
        {
            var window = GetWindow<NavigationGraphWindow>("Navigation Graph");
            if (data) window.Use(data);
            return window;
        }

        internal void Use(NavigationCatalogAsset data)
        {
            asset = data;
            CreateGUI();
        }

        private void OnEnable()
        {
            minSize = new Vector2(660, 300);
            Undo.undoRedoPerformed += Invalidate;
        }
        private void OnDisable() => Undo.undoRedoPerformed -= Invalidate;
        private void Invalidate() => _revision = -1;

        public void CreateGUI()
        {
            rootVisualElement.Clear();
            _canvas = null;
            _last = null;
            _playing = EditorApplication.isPlayingOrWillChangePlaymode;
            var bar = rootVisualElement.Append(new Toolbar());
            var field = bar.Append(new ObjectField { objectType = typeof(NavigationCatalogAsset),
                allowSceneObjects = false, value = asset });
            field.style.width = 192;
            field.RegisterValueChangedCallback(e => Use((NavigationCatalogAsset)e.newValue));
            if (!asset)
            {
                rootVisualElement.Append(new HelpBox("Navigation Catalog を選択してください。新規作成は Assets > Create > USceneGraph > Navigation Catalog。",
                    HelpBoxMessageType.Info));
                return;
            }
            bar.Append(new ToolbarButton(() => Selection.activeObject = asset)
                { text = "設定", tooltip = "Inspector で型、シーン、セッション、先読み予算を編集" });
            bar.Append(new ToolbarButton(() => _canvas?.FrameAll()) { text = "全体表示" });
            if (!_playing)
            {
                bar.Append(new ToolbarButton(() => _canvas.Apply(edit => edit.Save())) { text = "保存" });
                var id = bar.Append(new TextField { tooltip = "新しい画面の ID" });
                id.style.width = 125;
                id.textEdition.placeholder = "画面 ID";
                var modal = bar.Append(new ToolbarToggle { text = "モーダル" });
                bar.Append(new ToolbarButton(() =>
                {
                    var parent = _canvas.selection.OfType<Node>().FirstOrDefault(n =>
                        n.userData is NavigationCatalogAsset.ScreenSpec spec && !spec.Modal);
                    if (_canvas.Apply(edit => edit.Add(id.value?.Trim(), parent?.name, modal.value))) id.value = "";
                }) { text = "＋ 追加", tooltip = "選択画面から接続します。未選択なら起点を作成します。" });
            }
            else
            {
                _tracking = bar.Append(new ToolbarToggle { text = "追跡", value = true });
                _tracking.RegisterValueChangedCallback(_ => _last = null);
                _current = bar.Append(new ToolbarButton(() => _canvas?.SelectScreen(_last, true)));
            }
            _message = rootVisualElement.Line("");
            _message.style.whiteSpace = WhiteSpace.Normal;
            Render();
        }

        private void Report(string message)
        {
            _message.text = message ?? "";
            _message.style.display = string.IsNullOrEmpty(message) ? DisplayStyle.None : DisplayStyle.Flex;
        }

        private void Render()
        {
            var position = _canvas?.contentViewContainer.resolvedStyle.translate ?? Vector3.zero;
            var scale = _canvas?.contentViewContainer.resolvedStyle.scale.value ?? Vector3.one;
            var selected = _canvas?.selection.OfType<Node>().FirstOrDefault()?.name;
            _canvas?.RemoveFromHierarchy();
            _revision = EditorUtility.GetDirtyCount(asset);
            _canvas = rootVisualElement.Append(new NavigationCanvas(asset, Report));
            _canvas.UpdateViewTransform(position, scale);
            _canvas.SelectScreen(selected);
            try
            {
                asset.ValidateTopology();
                Report("");
            }
            catch (ArgumentException error) { Report(error.Message); }
        }

        private void Update()
        {
            if (_playing != EditorApplication.isPlayingOrWillChangePlaymode) { CreateGUI(); return; }
            if (!asset || _canvas == null) return;
            if (EditorUtility.GetDirtyCount(asset) != _revision) Render();
            if (!_playing || _next > EditorApplication.timeSinceStartup) return;
            _next = EditorApplication.timeSinceStartup + .2;
            try
            {
                UnitySceneLoader.CollectHosts(_hosts);
                var sources = _hosts.Select(h => h.Navigation).Where(n => n != null && asset.Created(n.Map)).ToArray();
                var current = sources.Length == 1 ? sources[0].Inspect().Entries.FirstOrDefault(e => e.HasInput)?.Screen : null;
                _current.text = current ?? (sources.Length > 1 ? "複数のホスト" : "入力なし");
                _current.SetEnabled(current != null);
                if (_tracking.value && _last != current) _canvas.SelectScreen(current, current != null);
                _last = current;
            }
            finally { _hosts.Clear(); }
        }
    }

    [CustomEditor(typeof(NavigationCatalogAsset))]
    internal sealed class NavigationCatalogInspector : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            var asset = (NavigationCatalogAsset)target;
            if (GUILayout.Button("Navigation Graph を開く")) NavigationGraphWindow.Open(asset);
            using (new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode)) DrawDefaultInspector();
            try { asset.ValidateTopology(); }
            catch (ArgumentException error) { EditorGUILayout.HelpBox(error.Message, MessageType.Error); }
        }
    }
}
