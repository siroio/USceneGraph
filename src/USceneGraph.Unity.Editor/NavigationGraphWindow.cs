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
    /// <summary>Unity の GraphView で画面とセッションを編集し、再生中は選択したホストの入力先を追跡するウィンドウ。</summary>
    public sealed class NavigationGraphWindow : EditorWindow
    {
        /// <summary>ウィンドウの再生成後も選択を維持する画面遷移カタログ。</summary>
        [SerializeField] private NavigationCatalogAsset asset;

        /// <summary>画面、経路、セッションを表示するグラフ。</summary>
        private NavigationCanvas _canvas;

        /// <summary>検証エラーと編集結果の表示先。</summary>
        private Label _message;

        /// <summary>再生中の遷移や常駐量、先読み状況を表示するラベル。</summary>
        private Label _summary;

        /// <summary>グラフで選択した項目の編集と診断を担当する詳細欄。</summary>
        private NavigationDetails _details;

        /// <summary>詳細欄を収める領域。</summary>
        private VisualElement _pane;

        /// <summary>グラフと詳細欄の間の分割位置を管理するビュー。</summary>
        private TwoPaneSplitView _split;

        /// <summary>詳細欄を開閉するツールバーのスイッチ。</summary>
        private ToolbarToggle _detailToggle;

        /// <summary>履歴と経路の扱い方を選ぶ欄。</summary>
        private DropdownField _routers;

        /// <summary>同じカタログを使う複数のランタイムから診断対象を選ぶ欄。</summary>
        private DropdownField _source;

        /// <summary>画面遷移と関連付けられたシーンカタログ。</summary>
        private SceneCatalogAsset _catalog;

        /// <summary>コードの生成先とビューの解決に使う生成設定。</summary>
        private SceneGenerationProfile _profile;

        /// <summary>詳細欄に最後に表示したノード、経路、セッション。</summary>
        private object _selection;

        /// <summary>メンバーがなくグラフ上で選べないセッションの選択を維持する ID。</summary>
        private string _emptySession;

        /// <summary>同じ画面が入力を受けている間に繰り返し画角を動かさないための記録。</summary>
        private string _follow;

        /// <summary>ユーザーが選択した追跡対象のランタイム ID。</summary>
        private string _hostId;

        /// <summary>カタログ更新後に選択する新しい画面の ID。</summary>
        private string _pending;

        /// <summary>入力を受けている画面へ選択を自動で移すスイッチ。</summary>
        private ToolbarToggle _tracking;

        /// <summary>現在の入力先を確認し、グラフ上で選択するボタン。</summary>
        private ToolbarButton _current;

        /// <summary>診断対象の実行中ホストを収集する作業用リスト。</summary>
        private readonly List<UnitySceneHost> _hosts = new();

        /// <summary>詳細欄の再構築後に各項目の開閉を復元するための記録。</summary>
        private readonly Dictionary<string, bool> _foldouts = new();

        /// <summary>最後にグラフへ反映したアセットの変更回数。</summary>
        private int _revision;

        /// <summary>再生モードへの出入りによる再構築の要否を判定するための状態。</summary>
        private bool _playing;

        /// <summary>最後の取得で入力を受け取っていた画面の ID。</summary>
        private string _last;

        /// <summary>次にランタイムの状態を取得する Editor 時刻。</summary>
        private double _next;

        /// <summary>選択中の画面遷移カタログをメニューから開く。</summary>
        [MenuItem("Window/USceneGraph/Navigation Graph")]
        private static void OpenSelection() => Open(Selection.activeObject as NavigationCatalogAsset);

        /// <summary>対象のアセットを開く操作を画面遷移カタログの場合だけ引き受ける。</summary>
        [UnityEditor.Callbacks.OnOpenAsset]
        private static bool OpenAsset(EntityId id, int line)
        {
            if (EditorUtility.EntityIdToObject(id) is not NavigationCatalogAsset data) return false;
            Open(data);
            return true;
        }

        /// <summary>ナビゲーショングラフを開く。</summary>
        /// <param name="data">表示するアセット。未指定の場合は選択欄を表示する。</param>
        /// <returns>表示したウィンドウ。</returns>
        public static NavigationGraphWindow Open(NavigationCatalogAsset data)
        {
            var window = GetWindow<NavigationGraphWindow>("Navigation Graph");
            if (data) window.Use(data);
            return window;
        }

        /// <summary>表示するカタログを切り替え、前の資産に属する選択と追跡を解除する。</summary>
        internal void Use(NavigationCatalogAsset data)
        {
            asset = data;
            CreateGUI();
        }

        /// <summary>Undo と Redo による変更を検出するための通知を登録する。</summary>
        private void OnEnable()
        {
            minSize = new Vector2(660, 300);
            Undo.undoRedoPerformed += Invalidate;
        }

        /// <summary>ウィンドウの無効化時に Undo と Redo の通知を解除する。</summary>
        private void OnDisable() => Undo.undoRedoPerformed -= Invalidate;

        /// <summary>次の更新でカタログの内容を再取得するよう印を付ける。</summary>
        private void Invalidate() => _revision = -1;

        /// <summary>Unity のウィンドウ生成時にツールバー、グラフ、選択情報を構築する。</summary>
        public void CreateGUI()
        {
            rootVisualElement.Clear();
            _canvas = null;
            _details = null;
            _split = null;
            _last = _emptySession = _pending = _follow = null;
            _playing = EditorApplication.isPlayingOrWillChangePlaymode;
            _pane = rootVisualElement.Append(new VisualElement { name = "navigation-window" });
            var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(
                "Packages/com.siroio.uscenegraph/USceneGraph.Unity.Editor/SceneGraph.uss");
            if (sheet) _pane.styleSheets.Add(sheet);
            var bar = _pane.Append(new Toolbar { name = "graph-commands" });
            AddCatalogPicker(bar);
            if (!asset)
            {
                ShowEmptyCatalog(bar);
                return;
            }

            ResolveCatalog();
            bool editable = !_playing && GraphElements.CanEdit(asset);
            AddCommands(bar, editable);
            AddActions(editable);
            _message = _pane.Line("", "graph-message");
            Render();
        }

        /// <summary>表示するナビゲーションアセットを切り替える選択欄を作る。</summary>
        private void AddCatalogPicker(Toolbar bar)
        {
            var field = bar.Append(new ObjectField { objectType = typeof(NavigationCatalogAsset),
                allowSceneObjects = false, value = asset });
            field.name = "navigation-asset";
            field.tooltip = asset ? asset.name : "Navigation Catalog";
            field.RegisterValueChangedCallback(e => Use((NavigationCatalogAsset)e.newValue));
        }

        /// <summary>未選択時に、現在のモードで利用できる作成操作と案内を表示する。</summary>
        private void ShowEmptyCatalog(Toolbar bar)
        {
            if (!_playing)
                bar.Append(new ToolbarButton(() =>
                {
                    var data = GraphElements.NewCatalog<NavigationCatalogAsset>("新しい画面遷移カタログ", "NavigationCatalog");
                    if (data) Use(data);
                }) { name = "new-catalog", text = "新規", tooltip = "Navigation Catalog を作成" });
            _pane.Line(_playing ? "表示する Navigation Catalog を選択してください。" :
                "Navigation Catalog を選ぶか「新規」で作成してください。", "empty-catalog");
        }

        /// <summary>対応する生成設定を優先し、なければ参照元のシーンカタログを探す。</summary>
        private void ResolveCatalog()
        {
            var profiles = SceneGenerationProfile.Active().Where(p => p.catalog && p.catalog.navigation == asset).ToArray();
            _profile = profiles.Length == 1 ? profiles[0] : null;
            _catalog = _profile ? _profile.catalog : AssetDatabase.FindAssets("t:SceneCatalogAsset", new[] { "Assets" })
                .Select(AssetDatabase.GUIDToAssetPath).Select(AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>)
                .FirstOrDefault(a => a && a.navigation == asset);
        }

        /// <summary>保存、コード生成、ルーターと詳細ペインの操作を組み立てる。</summary>
        private void AddCommands(Toolbar bar, bool editable)
        {
            if (editable)
            {
                bar.Append(new ToolbarButton(() => _canvas.Apply(edit => edit.Save())) { text = "保存" });
                void Settings() => SettingsService.OpenProjectSettings(SceneGraphSettings.Path);
                if (_profile)
                {
                    var menu = bar.Append(new ToolbarMenu { name = "generate", text = "C# 生成", tooltip = _profile.name });
                    menu.menu.AppendAction("登録コードと不足ビューを生成", _ => Generate(true));
                    menu.menu.AppendAction("登録コードのみ更新", _ => Generate(false));
                    menu.menu.AppendSeparator();
                    menu.menu.AppendAction("生成設定", _ => Settings());
                }
                else bar.Append(new ToolbarButton(Settings) { text = "生成設定" });
            }
            else if (!_playing) bar.Line("読み取り専用");
            _routers = bar.Append(new DropdownField(Enum.GetNames(typeof(RouterMode)).ToList(), (int)asset.router)
            {
                name = "router", tooltip = "Routes は明示した経路、Stack は自由移動、Tree は親へ戻ります。"
            });
            if (_playing) _routers.style.display = DisplayStyle.None;
            _routers.RegisterValueChangedCallback(e =>
            {
                if (!_canvas.Apply(edit => edit.SetRouter(Enum.Parse<RouterMode>(e.newValue))))
                    _routers.SetValueWithoutNotify(e.previousValue);
            });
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
        }

        /// <summary>検索と表示範囲の操作を配置し、編集または実行時の操作を追加する。</summary>
        private void AddActions(bool editable)
        {
            var actions = _pane.Append(new Toolbar { name = "graph-actions" });
            var query = actions.Append(new ToolbarSearchField { name = "search", tooltip = "画面、シーン、サービス名で検索。Enter で次、Shift + Enter で前へ" });
            _pane.BindSearch(query, previous => Find(query.value, previous));
            var input = query.Q<TextField>();
            if (input != null) input.textEdition.placeholder = "画面・シーン・サービス";
            query.RegisterCallback<KeyDownEvent>(e =>
            {
                if (e.keyCode is not (KeyCode.Return or KeyCode.KeypadEnter) || e.altKey || e.actionKey) return;
                Find(query.value, e.shiftKey);
                e.StopPropagation();
            }, TrickleDown.TrickleDown);
            actions.Append(new ToolbarButton(() => Find(query.value)) { text = "次へ" });
            actions.Append(new ToolbarButton(() => _canvas?.FrameAll()) { text = "全体" });
            actions.Append(new ToolbarButton(() => _canvas?.UpdateViewTransform(Vector3.zero, Vector3.one)) { text = "100%" });
            if (editable)
                actions.Append(new ToolbarButton(() => _canvas.Apply(edit => edit.AutoLayout()))
                    { name = "layout", text = "整列", tooltip = "セッションと遷移順に再配置します。Undo で元に戻せます。" });
            actions.Append(new ToolbarSpacer { flex = true });
            if (editable) Authoring(actions.Part("add-tools"));
            else if (_playing) AddTracking(actions);
        }

        /// <summary>再生中のホスト選択と、入力を受ける画面への追跡操作を登録する。</summary>
        private void AddTracking(Toolbar actions)
        {
            _source = actions.Append(new DropdownField
            {
                name = "host", tooltip = "表示するランタイム",
                formatSelectedValueCallback = id => id?.Length > 8 ? id.Substring(0, 8) : id
            });
            _source.style.width = 118;
            _source.RegisterValueChangedCallback(e =>
            {
                _hostId = e.newValue;
                _follow = null;
                _next = 0;
            });
            _tracking = actions.Append(new ToolbarToggle { text = "追跡", name = "follow", value = true });
            _tracking.RegisterValueChangedCallback(_ => _follow = null);
            _current = actions.Append(new ToolbarButton(() => ShowScreen(_last)) { name = "focus-input" });
            _summary = _pane.Line("", "graph-message");
        }

        /// <summary>画面またはセッションを作成し、追加後の選択を指定する操作欄を組み立てる。</summary>
        private void Authoring(VisualElement bar)
        {
            var kind = bar.Append(new DropdownField(new List<string> { "画面", "モーダル", "セッション" }, 0) { name = "kind" });
            var id = bar.Append(new TextField { tooltip = "新規 ID", name = "new-id" });
            id.textEdition.placeholder = "新規 ID";
            void Add()
            {
                var key = id.value?.Trim();
                if (string.IsNullOrEmpty(key))
                {
                    Report("新しい ID を入力してください。");
                    return;
                }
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
        }

        /// <summary>選択中の生成設定を使って定義コードと必要なビューを生成する。</summary>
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

        /// <summary>指定画面の実装に対応する MonoScript を生成設定から探す。</summary>
        private MonoScript ViewScript(string id) => _profile ? SceneGraphGenerator.FindView(_profile, id) :
            asset.screens.FirstOrDefault(s => s.id == id)?.viewScript;

        /// <summary>画面のビュースクリプトを見つけて開く。</summary>
        private void OpenView(string id)
        {
            var script = ViewScript(id);
            if (script) AssetDatabase.OpenAsset(script);
            else Report(id + " のビューがありません。C# 生成から不足ビューを作成できます。");
        }

        /// <summary>指定画面に未作成のビューファイルを用意する。</summary>
        private void CreateView(string id)
        {
            if (!_canvas.Apply(edit => edit.Save())) return;
            try { Report("ビューを作成しました。 " + SceneGraphGenerator.CreateView(_profile, id, true)); }
            catch (Exception error) { Report(error.Message); }
        }

        /// <summary>入力された検索語に合う画面を選択する。</summary>
        internal void Find(string text, bool previous = false)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            text = text.Trim();
            bool Matches(string value) => value?.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0;
            var hits = asset.screens.Where(s => Matches(s.id) || Matches(s.session) ||
                s.scenes.Any(Matches) || s.requiredServices.Any(Matches)).Select(s => s.id).ToList();
            if (hits.Count == 0)
            {
                Report("一致する画面がありません。");
                return;
            }
            int current = hits.IndexOf((_selection as NavigationCatalogAsset.ScreenSpec)?.id);
            int index = GraphElements.NextMatch(current, hits.Count, previous);
            if (_playing) _tracking.value = false;
            ShowScreen(hits[index]);
            Report(hits.Count > 1 ? $"{index + 1} / {hits.Count}" : "");
        }

        /// <summary>指定した画面を選択し、詳細欄とグラフの表示位置を合わせる。</summary>
        internal void ShowScreen(string id)
        {
            _emptySession = null;
            _canvas.SelectScreen(id, true);
            RefreshSelection(true);
        }

        /// <summary>対象画面の遷移先の一覧を展開する。</summary>
        private void ShowRoutes(string id)
        {
            _detailToggle.value = true;
            _canvas.SelectScreen(id);
            RefreshSelection(true);
            var details = _details;
            var routes = details.Q<Foldout>("routes");
            routes.value = true;
            details.schedule.Execute(() => details.ScrollTo(routes));
        }

        /// <summary>空のセッションを含めて指定したセッションを詳細欄に表示する。</summary>
        private void ShowSession(string id)
        {
            _canvas.SelectSession(id);
            _emptySession = id;
            RefreshSelection(true);
        }

        /// <summary>操作の結果や失敗の理由をメッセージ欄に表示する。</summary>
        private void Report(string message)
        {
            _message.text = message ?? "";
            _message.style.display = string.IsNullOrEmpty(message) ? DisplayStyle.None : DisplayStyle.Flex;
        }

        /// <summary>最新の定義からグラフを描画し直し、保留中の選択を復元する。</summary>
        private void Render()
        {
            var position = _canvas?.contentViewContainer.resolvedStyle.translate ?? Vector3.zero;
            var scale = _canvas?.contentViewContainer.resolvedStyle.scale.value ?? Vector3.one;
            var selected = _canvas?.selection.LastOrDefault() as GraphElement;
            var before = selected?.userData;
            var scroll = _details?.scrollOffset ?? Vector2.zero;
            _split?.RemoveFromHierarchy();
            _revision = EditorUtility.GetDirtyCount(asset);
            _split = _pane.DetailSplit("NavigationGraph.Split", 320, 620);
            _canvas = _split.Append(new NavigationCanvas(asset, Report,
                _profile || asset.screens.Any(s => s.viewScript) ? OpenView : null, ShowRoutes));
            _details = _split.Append(new NavigationDetails(asset, _catalog, _canvas, ShowSession, ShowScreen,
                _profile ? CreateView : null, ViewScript, OpenView, _foldouts));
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
                Report(_canvas.Writable && asset.screens.Length == 0 ? "新規 ID を入力して最初の画面を追加してください。" : "");
            }
            catch (ArgumentException error) { Report(error.Message); }
        }

        /// <summary>グラフの選択が変化したときに詳細欄を選択対象と同期する。</summary>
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

        /// <summary>アセットと再生状態の変更を調べ、必要な再構築と定期的な追跡を行う。</summary>
        private void Update()
        {
            if (_playing != EditorApplication.isPlayingOrWillChangePlaymode)
            {
                CreateGUI();
                return;
            }
            if (!asset || _canvas == null) return;
            if (EditorUtility.GetDirtyCount(asset) != _revision) Render();
            RefreshSelection();
            if (!_playing || _next > EditorApplication.timeSinceStartup) return;
            _next = EditorApplication.timeSinceStartup + .2;
            Track();
        }

        /// <summary>実行中のホストを選び、入力先、保持状況、直近の遷移を表示する。</summary>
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
                _current.tooltip = _current.text = current == null ? "入力なし" : "入力先　" + current;
                _current.SetEnabled(current != null);
                _canvas.UpdateTracking(snapshot, host?.Runtime);
                _summary.text = NavigationTracking.Summary(snapshot);
                if (_tracking.value && current != null && _follow != current) ShowScreen(current);
                if (_tracking.value && current != null) _follow = current;
                _last = current;
                _details.Status(snapshot, host?.Runtime, _selection);
            }
            finally { _hosts.Clear(); }
        }
    }

    /// <summary>画面遷移カタログを Inspector から専用のグラフで開くための編集画面。</summary>
    [CustomEditor(typeof(NavigationCatalogAsset))]
    internal sealed class NavigationCatalogInspector : UnityEditor.Editor
    {
        /// <summary>画面遷移グラフへの操作とカタログの情報を表示する。</summary>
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
