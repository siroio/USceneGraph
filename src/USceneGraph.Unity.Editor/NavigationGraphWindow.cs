using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Experimental.GraphView;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using USceneGraph.Navigation;

namespace USceneGraph.Unity.Editor
{
    public sealed class NavigationGraphWindow : EditorWindow
    {
        [SerializeField] private NavigationCatalogAsset asset;
        private NavigationCanvas _canvas;
        private Label _message, _summary;
        private NavigationDetails _details;
        private VisualElement _body;
        private TwoPaneSplitView _split;
        private ToolbarToggle _detailToggle;
        private DropdownField _routers, _source;
        private SceneCatalogAsset _catalog;
        private SceneGenerationProfile _profile;
        private object _selection;
        private string _emptySession, _follow, _hostId, _pending;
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
            _last = _emptySession = _pending = _follow = null;
            _playing = EditorApplication.isPlayingOrWillChangePlaymode;
            var bar = rootVisualElement.Append(new Toolbar());
            var field = bar.Append(new ObjectField { objectType = typeof(NavigationCatalogAsset),
                allowSceneObjects = false, value = asset });
            field.style.width = 165;
            field.RegisterValueChangedCallback(e => Use((NavigationCatalogAsset)e.newValue));
            if (!asset)
            {
                rootVisualElement.Append(new HelpBox("Navigation Catalog を選択してください。新規作成は Assets > Create > USceneGraph > Navigation Catalog。",
                    HelpBoxMessageType.Info));
                return;
            }
            var profiles = SceneGenerationProfile.Active().Where(p => p.catalog && p.catalog.navigation == asset).ToArray();
            _profile = profiles.Length == 1 ? profiles[0] : null;
            _catalog = _profile ? _profile.catalog : AssetDatabase.FindAssets("t:SceneCatalogAsset", new[] { "Assets" })
                .Select(AssetDatabase.GUIDToAssetPath).Select(AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>)
                .FirstOrDefault(a => a && a.navigation == asset);
            if (!_playing)
            {
                bar.Append(new ToolbarButton(() => _canvas.Apply(edit => edit.Save())) { text = "保存" });
                if (_profile)
                {
                    var menu = bar.Append(new ToolbarMenu { name = "generate", text = "C# 生成", tooltip = _profile.name });
                    menu.menu.AppendAction("登録コードと不足ビューを生成", _ => Generate(true));
                    menu.menu.AppendAction("登録コードのみ更新", _ => Generate(false));
                }
                bar.Append(new ToolbarButton(() => _canvas.Apply(edit => edit.AutoLayout()))
                    { name = "layout", text = "整列", tooltip = "セッションと遷移順に再配置します。Undo で元に戻せます。" });
                bar.Append(new ToolbarButton(() => SettingsService.OpenProjectSettings(SceneGraphSettings.Path))
                    { text = "生成設定", tooltip = "Project Settings で Generation Profile を確認" });
            }
            _routers = bar.Append(new DropdownField(Enum.GetNames(typeof(RouterMode)).ToList(), (int)asset.router)
            {
                name = "router", tooltip = "Routes は明示した経路、Stack は自由移動、Tree は親へ戻ります。"
            });
            _routers.style.width = 88;
            _routers.RegisterValueChangedCallback(e =>
            {
                if (!_canvas.Apply(edit => edit.SetRouter(Enum.Parse<RouterMode>(e.newValue))))
                    _routers.SetValueWithoutNotify(e.previousValue);
            });
            bar.Append(new ToolbarButton(() => _canvas?.FrameAll()) { text = "全体" });
            bar.Append(new ToolbarButton(() => _canvas?.UpdateViewTransform(Vector3.zero, Vector3.one)) { text = "100%" });
            bar.Append(new ToolbarSpacer { flex = true });
            bar.Append(new ToolbarButton(() =>
            {
                _emptySession = null;
                _canvas.ClearSelection();
                _detailToggle.value = true;
                RefreshSelection(true);
            }) { text = _playing ? "画面一覧" : "グラフ設定" });
            _detailToggle = bar.Append(new ToolbarToggle { text = "詳細", value = true, name = "show-details" });
            _detailToggle.RegisterValueChangedCallback(_ =>
            {
                if (_detailToggle.value) _split.UnCollapse();
                else _split.CollapseChild(1);
            });
            var actions = rootVisualElement.Append(new Toolbar());
            var query = actions.Append(new ToolbarSearchField { name = "search", tooltip = "画面、シーン、サービス名で検索。Enter で次へ" });
            query.style.width = 178;
            query.RegisterCallback<KeyDownEvent>(e =>
            {
                if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter) Find(query.value);
            });
            actions.Append(new ToolbarButton(() => Find(query.value)) { text = "次へ" });
            actions.Append(new ToolbarSpacer { flex = true });
            if (!_playing) Authoring(actions);
            else
            {
                _source = actions.Append(new DropdownField
                {
                    name = "host", tooltip = "表示するランタイム",
                    formatSelectedValueCallback = id => id?.Length > 8 ? id.Substring(0, 8) : id
                });
                _source.style.width = 118;
                _source.RegisterValueChangedCallback(e => { _hostId = e.newValue; _follow = null; _next = 0; });
                _tracking = actions.Append(new ToolbarToggle { text = "追跡", value = true });
                _tracking.RegisterValueChangedCallback(_ => _follow = null);
                _current = actions.Append(new ToolbarButton(() => ShowScreen(_last)));
                _summary = rootVisualElement.Line("");
                _summary.style.whiteSpace = WhiteSpace.Normal;
            }
            _message = rootVisualElement.Line("");
            _message.style.whiteSpace = WhiteSpace.Normal;
            _body = rootVisualElement.Append(new VisualElement());
            _body.style.flexGrow = 1;
            _body.style.minHeight = 0;
            Render();
        }

        private void Authoring(Toolbar bar)
        {
            var kind = bar.Append(new DropdownField(new List<string> { "画面", "モーダル", "セッション" }, 0) { name = "kind" });
            kind.style.width = 100;
            var id = bar.Append(new TextField { tooltip = "新規 ID", name = "new-id" });
            id.style.width = 125;
            id.textEdition.placeholder = "新規 ID";
            void Add()
            {
                var key = id.value?.Trim();
                if (string.IsNullOrEmpty(key)) { Report("新しい ID を入力してください。"); return; }
                var selected = _canvas.selection.OfType<Node>().ToList();
                bool session = kind.index == 2;
                var parent = selected.FirstOrDefault(n => n.userData is NavigationCatalogAsset.ScreenSpec page && !page.Modal);
                var section = _canvas.selection.OfType<Group>().FirstOrDefault()?.userData as string ?? _emptySession ?? "";
                if (!_canvas.Apply(edit =>
                {
                    if (session) edit.AddSession(key, section, selected.Select(n => n.name));
                    else
                    {
                        if (section.Length == 0 && parent?.userData is NavigationCatalogAsset.ScreenSpec source)
                            section = source.session;
                        edit.Add(key, parent?.name, kind.index == 1, section);
                    }
                })) return;
                id.value = "";
                _pending = session ? null : key;
                _emptySession = session ? key : null;
                _canvas.ClearSelection();
                _detailToggle.value = true;
            }
            id.RegisterCallback<KeyDownEvent>(e =>
            {
                if (e.keyCode != KeyCode.Return && e.keyCode != KeyCode.KeypadEnter) return;
                e.StopPropagation();
                Add();
            });
            bar.Append(new ToolbarButton(Add) { text = "＋ 追加", name = "add",
                tooltip = "選択中の画面から接続し、同じセッションに追加します。セッションだけを選んでいる場合はその中に作ります。" });
            id.RegisterCallback<KeyDownEvent>(e => { if (e.keyCode == KeyCode.Return) Add(); });
        }

        private void Generate(bool views)
        {
            if (!_profile || !_canvas.Apply(edit => edit.Save())) return;
            try
            {
                if (!views)
                    Report(SceneGraphGenerator.Generate(_profile) ? "C# を更新しました。" : "生成済みの C# は最新です。");
                else
                {
                    int count = SceneGraphGenerator.CreateMissingViews(_profile, true).Length;
                    Report($"登録コードを確認し、ビューを {count} 件作成しました。既存のビューは変更していません。");
                }
            }
            catch (Exception error) { Report(error.Message); }
        }

        private MonoScript ViewScript(string id) => _profile ? SceneGraphGenerator.FindView(_profile, id) :
            asset.screens.FirstOrDefault(s => s.id == id)?.viewScript;

        private void OpenView(string id)
        {
            var script = ViewScript(id);
            if (script) AssetDatabase.OpenAsset(script);
            else Report(id + " のビューがありません。C# 生成から不足ビューを作成できます。");
        }

        private void CreateView(string id)
        {
            if (!_canvas.Apply(edit => edit.Save())) return;
            try { Report("ビューを作成しました。 " + SceneGraphGenerator.CreateView(_profile, id, true)); }
            catch (Exception error) { Report(error.Message); }
        }

        private void Find(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            bool Matches(string value) => value?.IndexOf(text.Trim(), StringComparison.OrdinalIgnoreCase) >= 0;
            var hits = asset.screens.Where(s => Matches(s.id) || Matches(s.session) ||
                s.scenes.Any(Matches) || s.requiredServices.Any(Matches)).Select(s => s.id).ToList();
            if (hits.Count == 0) { Report("一致する画面がありません。"); return; }
            var index = (hits.IndexOf((_selection as NavigationCatalogAsset.ScreenSpec)?.id) + 1) % hits.Count;
            if (_playing) _tracking.value = false;
            ShowScreen(hits[index]);
            Report(hits.Count > 1 ? $"{index + 1} / {hits.Count}" : "");
        }

        internal void ShowScreen(string id)
        {
            _emptySession = null;
            _canvas.SelectScreen(id, true);
            RefreshSelection(true);
        }

        private void ShowSession(string id)
        {
            _canvas.SelectSession(id);
            _emptySession = id;
            RefreshSelection(true);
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
            var selected = _canvas?.selection.LastOrDefault() as GraphElement;
            var before = selected?.userData;
            var scroll = _details?.scrollOffset ?? Vector2.zero;
            _body.Clear();
            _revision = EditorUtility.GetDirtyCount(asset);
            _split = _body.Append(new TwoPaneSplitView(1, 292, TwoPaneSplitViewOrientation.Horizontal));
            _split.style.flexGrow = 1;
            _canvas = _split.Append(new NavigationCanvas(asset, Report,
                _profile || asset.screens.Any(s => s.viewScript) ? OpenView : null));
            _details = _split.Append(new NavigationDetails(asset, _catalog, _canvas, ShowSession, ShowScreen,
                _profile ? CreateView : null, ViewScript, OpenView));
            _routers.SetValueWithoutNotify(asset.router.ToString());
            _routers.SetEnabled(_canvas.Writable);
            _canvas.UpdateViewTransform(position, scale);
            if (_pending != null) _canvas.SelectScreen(_pending);
            else if (before is NavigationCatalogAsset.ScreenSpec spec) _canvas.SelectScreen(spec.id);
            else if (before is NavigationCatalogAsset.Link link) _canvas.SelectRoute(link.from, link.to);
            else if (before is string session) _canvas.SelectSession(session);
            else if (_emptySession != null) _canvas.SelectSession(_emptySession);
            _pending = null;
            RefreshSelection(true);
            var details = _details;
            details.schedule.Execute(() => details.scrollOffset = scroll);
            if (!_detailToggle.value) _split.CollapseChild(1);
            try
            {
                asset.ValidateTopology(draft: true);
                Report(asset.screens.Length == 0 ? "新規 ID を入力して最初の画面を追加してください。" : "");
            }
            catch (ArgumentException error) { Report(error.Message); }
        }

        private void RefreshSelection(bool force = false)
        {
            var selected = (_canvas.selection.LastOrDefault() as GraphElement)?.userData;
            if (selected != null || !asset.sessions.Any(s => s.id == _emptySession)) _emptySession = null;
            selected ??= _emptySession;
            if (!force && selected == _selection) return;
            _selection = selected;
            _details.Show(selected);
            _details.scrollOffset = Vector2.zero;
            _next = 0;
        }

        private void Update()
        {
            if (_playing != EditorApplication.isPlayingOrWillChangePlaymode) { CreateGUI(); return; }
            if (!asset || _canvas == null) return;
            if (EditorUtility.GetDirtyCount(asset) != _revision) Render();
            RefreshSelection();
            if (!_playing || _next > EditorApplication.timeSinceStartup) return;
            _next = EditorApplication.timeSinceStartup + .2;
            Track();
        }

        internal void Track()
        {
            try
            {
                UnitySceneLoader.CollectHosts(_hosts);
                var sources = _hosts.Where(h => h.Navigation != null && asset.Created(h.Navigation.Map))
                    .ToDictionary(h => h.Runtime.RuntimeId.ToString("N"), StringComparer.Ordinal);
                var ids = sources.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
                if (_source.choices == null || !_source.choices.SequenceEqual(ids)) _source.choices = ids;
                _source.style.display = ids.Count > 1 ? DisplayStyle.Flex : DisplayStyle.None;
                if (_hostId == null || !sources.ContainsKey(_hostId)) _hostId = ids.FirstOrDefault();
                _source.SetValueWithoutNotify(_hostId ?? "");
                _source.tooltip = _hostId ?? "表示するランタイム";
                var host = _hostId == null ? null : sources[_hostId];
                var snapshot = host?.Navigation?.Inspect();
                var current = snapshot?.Entries.FirstOrDefault(e => e.HasInput)?.Screen;
                _current.text = current ?? "入力なし";
                _current.SetEnabled(current != null);
                _canvas.UpdateTracking(snapshot, host?.Runtime);
                _summary.text = NavigationTracking.Summary(snapshot);
                if (_tracking.value && current != null && _follow != current) ShowScreen(current);
                if (_tracking.value && current != null) _follow = current;
                _last = current;
                _details.Status(NavigationTracking.Describe(snapshot, host?.Runtime, _selection));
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
