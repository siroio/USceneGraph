using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using USceneGraph.Navigation;
using Spec = USceneGraph.Unity.NavigationCatalogAsset.ScreenSpec;
using Link = USceneGraph.Unity.NavigationCatalogAsset.Link;

namespace USceneGraph.Unity.Editor
{
    /// <summary>画面、セッション、経路の選択内容を表示する詳細欄。グラフと同じ検証を通して変更を保存する。</summary>
    internal sealed class NavigationDetails : ScrollView
    {
        /// <summary>編集中の画面遷移カタログ。</summary>
        private readonly NavigationCatalogAsset _asset;

        /// <summary>必要なシーンとサービスの提供元を引くシーンカタログ。</summary>
        private readonly SceneCatalogAsset _catalog;

        /// <summary>選択と編集結果を同期する画面遷移グラフ。</summary>
        private readonly NavigationCanvas _graph;

        /// <summary>セッションの詳細へ移る操作。</summary>
        private readonly Action<string> _selectSession;

        /// <summary>接続先の画面へ移る操作。</summary>
        private readonly Action<string> _selectScreen;

        /// <summary>指定した画面のビューファイルを作成する操作。</summary>
        private readonly Action<string> _createView;

        /// <summary>既存のビューを外部エディターで開く操作。</summary>
        private readonly Action<string> _openView;

        /// <summary>画面に対応するスクリプトを解決する処理。</summary>
        private readonly Func<string, MonoScript> _viewScript;

        /// <summary>選択内容に応じた入力欄または診断ラベルを収める領域。</summary>
        private readonly VisualElement _fields = new();

        /// <summary>選択変更や再描画をまたいで保持する開閉状態。</summary>
        private readonly Dictionary<string, bool> _foldouts;

        /// <summary>選択画面の入力権と先読み状況の表示先。</summary>
        private Label _state;

        /// <summary>必要なシーンの保持元と依存元の表示先。</summary>
        private Label _owners;

        /// <summary>実行中の要求 ID、スコープ ID、計測値の表示先。</summary>
        private Label _trace;

        /// <summary>直近の遷移結果を表示する欄。</summary>
        private Label _history;

        /// <summary>最新の遷移の拒否や失敗を知らせるラベル。</summary>
        private Label _alert;

        /// <summary>保持理由がある場合に表示する見出し。</summary>
        private Label _ownerTitle;

        /// <summary>識別子と計測結果の折りたたみ領域。</summary>
        private Foldout _identifiers;

        /// <summary>直近の遷移を表示する折りたたみ領域。</summary>
        private Foldout _recent;

        /// <summary>カタログとグラフに、画面の選択、ビューの作成、ファイルを開く操作を接続する。</summary>
        internal NavigationDetails(NavigationCatalogAsset asset, SceneCatalogAsset catalog, NavigationCanvas graph,
            Action<string> selectSession, Action<string> selectScreen, Action<string> createView = null,
            Func<string, MonoScript> viewScript = null, Action<string> openView = null,
            Dictionary<string, bool> foldouts = null)
        {
            name = "navigation-details";
            var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(
                "Packages/com.siroio.uscenegraph/USceneGraph.Unity.Editor/SceneGraph.uss");
            if (sheet) styleSheets.Add(sheet);
            _asset = asset;
            _catalog = catalog;
            _graph = graph;
            _selectSession = selectSession;
            _selectScreen = selectScreen;
            _createView = createView;
            _viewScript = viewScript;
            _openView = openView;
            _foldouts = foldouts ?? new Dictionary<string, bool>();
            style.minWidth = 264;
            Add(_fields);
        }

        /// <summary>選択対象と再生状態に応じて編集欄または診断情報を組み立てる。</summary>
        internal void Show(object selected)
        {
            _fields.Clear();
            if (EditorApplication.isPlayingOrWillChangePlaymode) Inspect(selected);
            else if (selected is Spec screen) Screen(screen);
            else if (selected is Link link) Route(link);
            else if (selected is string id && _asset.sessions.Any(s => s.id == id)) Session(id);
            else Settings();
        }

        /// <summary>再生中の選択に合わせて状態、保持理由、履歴、関連項目への移動先を用意する。</summary>
        private void Inspect(object selected)
        {
            Title(selected switch
            {
                Spec screen => (screen.Modal ? "モーダル　" : "画面　") + screen.id,
                Link link => link.from + " → " + link.to,
                string id => "セッション　" + _graph.SessionPath(id),
                _ => "画面一覧"
            });
            _alert = _fields.Line("");
            _state = _fields.Line("");
            _state.name = "navigation-state";
            _ownerTitle = Title("保持の理由");
            _owners = _fields.Line("");
            _owners.name = "navigation-owners";
            _identifiers = Fold("navigation-trace", "識別子と計測値");
            _trace = _identifiers.Line("");
            _recent = Fold("navigation-history", "直近の遷移");
            _history = _recent.Line("");
            Status(null, null, null);

            if (selected is Spec page)
            {
                InspectScreen(page);
                return;
            }
            if (selected is Link route)
            {
                Links(_fields, new[] { route.from, route.to }, id => id, _selectScreen);
                return;
            }

            var pages = selected is string group
                ? _asset.screens.Where(screen => screen.session == group).ToArray()
                : _asset.screens;
            Links(_fields, pages, screen => screen.id, screen => _selectScreen(screen.id));
        }

        /// <summary>画面のビューとセッションに加えて、親セッションや利用サービスから必要になるシーンへの導線を表示する。</summary>
        private void InspectScreen(Spec page)
        {
            ViewSource(page.id, _fields);
            var path = _graph.SessionPath(page.session);
            if (!string.IsNullOrEmpty(path))
                _fields.Add(new Button(() => _selectSession(page.session)) { text = "セッション　" + path });

            var (keys, services) = RequiredScenes(page);
            if (keys.Count > 0)
            {
                Title("Scene Graph で保持元を確認");
                foreach (var key in keys.OrderBy(k => k))
                {
                    if (_catalog) _fields.Add(new Button(() => SceneGraphWindow.Reveal(_catalog, key)) { text = key });
                    else _fields.Line(key);
                }
            }
            if (services.Count > 0) _fields.Line("サービス　" + string.Join(", ", services));
        }

        /// <summary>選択画面の親をたどり、シーンの直接指定とサービスの提供元を重複なく集める。</summary>
        private (HashSet<string> Keys, HashSet<string> Services) RequiredScenes(Spec page)
        {
            var keys = new HashSet<string>(page.scenes);
            var services = new HashSet<string>(page.requiredServices);
            var seen = new HashSet<string>();
            var id = page.session;
            while (!string.IsNullOrEmpty(id) && seen.Add(id))
            {
                var section = _asset.sessions.FirstOrDefault(s => s.id == id);
                if (section == null) break;
                keys.UnionWith(section.scenes);
                services.UnionWith(section.requiredServices);
                id = section.parent;
            }
            foreach (var service in services)
            {
                var provider = _catalog ? _catalog.services.FirstOrDefault(s => s.name == service)?.provider : null;
                if (!string.IsNullOrEmpty(provider)) keys.Add(provider);
            }
            return (keys, services);
        }

        /// <summary>選択中の項目とランタイムの最新情報から診断ラベルと各欄の表示を更新する。</summary>
        internal void Status(NavigationSnapshot snapshot, SceneRuntime runtime, object selected)
        {
            var data = NavigationTracking.Describe(snapshot, runtime, selected);
            static void ShowLine(Label label, string text, VisualElement container = null)
            {
                label.text = text ?? "";
                (container ?? label).style.display = string.IsNullOrEmpty(text) ? DisplayStyle.None : DisplayStyle.Flex;
            }
            ShowLine(_alert, data.Alert);
            ShowLine(_state, data.State);
            ShowLine(_owners, data.Owners);
            _ownerTitle.style.display = _owners.style.display;
            ShowLine(_trace, data.Trace, _identifiers);
            ShowLine(_history, data.History, _recent);
        }

        /// <summary>詳細欄の項目を区切る見出しを追加する。</summary>
        private Label Title(string text)
        {
            var title = _fields.Line(text);
            title.AddToClassList(_fields.childCount == 1 ? "heading" : "section-name");
            return title;
        }

        /// <summary>キーごとに前回の開閉状態を復元する折りたたみ欄を追加する。</summary>
        private Foldout Fold(string key, string title, bool expanded = false)
        {
            var group = new Foldout { name = key, text = title };
            group.SetValueWithoutNotify(_foldouts.TryGetValue(key, out var open) ? open : expanded);
            group.RegisterValueChangedCallback(e =>
            {
                if (e.target == group) _foldouts[key] = e.newValue;
            });
            _fields.Add(group);
            return group;
        }

        /// <summary>関連する画面や経路をクリックで選択できる一覧にする。</summary>
        private static void Links<T>(VisualElement parent, T[] data, Func<T, string> label, Action<T> select)
        {
            Button Make()
            {
                var button = new Button { enableRichText = false };
                button.AddToClassList("navigation-link");
                button.clicked += () => select((T)button.userData);
                return button;
            }
            parent.LinkRows(data, Make, (element, item) =>
            {
                var button = (Button)element;
                button.text = button.tooltip = label(item);
            });
        }

        /// <summary>入力値を検証付きの編集に渡し、変更に失敗したら表示を元の値に戻す。</summary>
        private void Field<T>(BaseField<T> field, string key, T value, Action<NavigationGraphAuthoring, T> change,
            VisualElement parent = null)
        {
            field.name = key;
            field.SetValueWithoutNotify(value);
            field.SetEnabled(_graph.Writable);
            field.RegisterValueChangedCallback(e =>
            {
                if (!_graph.Apply(edit => change(edit, e.newValue))) field.SetValueWithoutNotify(e.previousValue);
            });
            (parent ?? _fields).Add(field);
        }

        /// <summary>編集確定時に文字列を反映する入力欄を追加する。</summary>
        private void Text(string label, string key, string value, Action<NavigationGraphAuthoring, string> change,
            VisualElement parent = null) =>
            Field(new TextField(label) { isDelayed = true }, key, value ?? "", (edit, input) => change(edit, input.Trim()), parent);

        /// <summary>数値設定用の入力欄と保存処理を結び付ける。</summary>
        private void Number(string label, string name, int value, Action<NavigationGraphAuthoring, int> change,
            VisualElement parent = null) =>
            Field(new IntegerField(label) { isDelayed = true }, name, value, change, parent);

        /// <summary>現在値と未指定の選択肢を含む候補を表示し、選択結果を定義へ渡す。</summary>
        private void Choice(string label, string name, string value, IEnumerable<string> values, string none,
            Action<NavigationGraphAuthoring, string> change, VisualElement parent = null)
        {
            var choices = new List<string> { "" };
            choices.AddRange(values.Where(v => !string.IsNullOrEmpty(v)).Distinct().OrderBy(v => v, StringComparer.Ordinal));
            string Display(string id) => string.IsNullOrEmpty(id) ? none : id;
            var choice = new DropdownField(label, choices, 0, Display, Display) { tooltip = Display(value) };
            Field(choice, name, value ?? "", change, parent);
        }

        /// <summary>画面遷移カタログに共通する設定を表示する。</summary>
        private void Settings()
        {
            Title("グラフ設定");
            Field<Enum>(new EnumField("遷移手順", _asset.order), "order", _asset.order,
                (edit, v) => edit.Change("Order", data => data.order = (TransitionOrder)v));
            Field<Enum>(new EnumField("開閉演出", _asset.transition), "transition", _asset.transition,
                (edit, v) => edit.Change("Transition", data => data.transition = (TransitionMode)v));
            Number("常駐上限 MiB", "resident", _asset.maxResidentMiB,
                (edit, v) => edit.Change("Resident budget", data => data.maxResidentMiB = v));
            _fields.Line("常駐上限は 0 で無制限").style.whiteSpace = WhiteSpace.Normal;
            Title("自動先読み");
            Number("先読みの深さ", "depth", _asset.preloadDepth, (edit, v) => edit.Change("Depth", a => a.preloadDepth = v));
            Number("使用後の距離", "adjacent", _asset.unpreloadAdjacentDepth,
                (edit, v) => edit.Change("Distance", a => a.unpreloadAdjacentDepth = v));
            Number("件数上限", "count", _asset.maxPreloads, (edit, v) => edit.Change("Count", a => a.maxPreloads = v));
            Number("先読み MiB", "budget", _asset.preloadBudgetMiB,
                (edit, v) => edit.Change("Preload budget", a => a.preloadBudgetMiB = v));
            Field(new Toggle("読込優先度を調整"), "priority-control", _asset.manageLoadingPriority,
                (edit, v) => edit.Change("Priority", data => data.manageLoadingPriority = v));
            if (_asset.preloadDepth == 0 || _asset.maxPreloads == 0 || _asset.preloadBudgetMiB == 0)
                _fields.Add(new HelpBox("自動先読みは無効です。深さ、件数、MiB を 1 以上にしてください。", HelpBoxMessageType.Info));
            if (_asset.sessions.Length > 0)
            {
                var sessions = Fold("sessions", $"セッション ({_asset.sessions.Length})", true);
                Links(sessions, _asset.sessions, s => _graph.SessionPath(s.id), s => _selectSession(s.id));
            }
            if (_asset.screens.Length > 0)
            {
                var pages = Fold("screens", $"画面 ({_asset.screens.Length})");
                Links(pages, _asset.screens, s => s.id, s => _selectScreen(s.id));
            }
        }

        /// <summary>画面の種別に合わせて表示条件、経路、所有するシーン、ビュー、演出を編集できるようにする。</summary>
        private void Screen(Spec screen)
        {
            var id = screen.id;
            Title((screen.Modal ? "モーダル　" : "画面　") + id);
            ScreenOptions(screen);
            if (!screen.Modal) RoutingOptions(screen);
            Ownership(screen.scenes, screen.requiredServices, (edit, keys, services) =>
                edit.EditScreen(id, page =>
                {
                    page.scenes = keys;
                    page.requiredServices = services;
                }));
            ViewOptions(screen);

            var preparation = Fold("preparation", "演出と準備データ",
                !string.IsNullOrEmpty(screen.effect) || screen.preparationMiB > 0);
            Text("演出 ID", "screen-effect", screen.effect, (edit, v) => edit.EditScreen(id, page => page.effect = v), preparation);
            Number("準備データ MiB", "data-size", screen.preparationMiB,
                (edit, v) => edit.EditScreen(id, page => page.preparationMiB = v), preparation);
        }

        /// <summary>所属セッション、起点やモーダルの戻る操作、単一インスタンスの設定を表示する。</summary>
        private void ScreenOptions(Spec screen)
        {
            var id = screen.id;
            var row = _fields.Append(new VisualElement());
            row.AddToClassList("session-row");
            Choice("セッション", "session", screen.session, _asset.sessions.Select(s => s.id), "なし",
                (edit, v) => edit.AssignSession(new[] { id }, v), row);
            if (!string.IsNullOrEmpty(screen.session))
                row.Add(new Button(() => _selectSession(screen.session)) { text = "表示", tooltip = _graph.SessionPath(screen.session) });

            Field(new Toggle(screen.Modal ? "戻るで閉じる" : "起点"), "root",
                screen.Modal ? screen.dismissOnBack : screen.root, (edit, v) =>
                    edit.SetOptions(id, !screen.Modal && v, screen.singleInstance, screen.Modal ? v : screen.dismissOnBack));
            Field(new Toggle("単一インスタンス"), "single", screen.singleInstance,
                (edit, v) => edit.SetOptions(id, screen.root, v, screen.dismissOnBack));
        }

        /// <summary>通常画面の戻り先、ツリー上の親、ショートカット、先読み対象を編集する。</summary>
        private void RoutingOptions(Spec screen)
        {
            var id = screen.id;
            Field(new Toggle("戻り先にする"), "back-target", !screen.skipBack,
                (edit, v) => edit.EditScreen(id, page => page.skipBack = !v));
            var incoming = _asset.routes.Where(link => link.to == id).Select(link => link.from).ToArray();
            if (!screen.root && (_asset.router == RouterMode.Tree || incoming.Length > 1))
                Choice("Tree の親", "tree-parent", screen.treeParent, incoming,
                    incoming.Length == 1 ? "自動 " + incoming[0] : "選択してください",
                    (edit, v) => edit.EditScreen(id, page => page.treeParent = v));
            if (_asset.router == RouterMode.Tree && !screen.root)
            {
                Field<Enum>(new EnumField("ショートカット", screen.shortcut), "shortcut", screen.shortcut,
                    (edit, v) => edit.SetRouting(id, !screen.skipBack, screen.treeParent, (Shortcut)v,
                        string.IsNullOrEmpty(screen.shortcutScope) ? incoming.FirstOrDefault() : screen.shortcutScope));
                if (screen.shortcut == Shortcut.Scoped)
                    Choice("起点の範囲", "shortcut-scope", screen.shortcutScope,
                        _asset.screens.Where(s => !s.Modal).Select(s => s.id), "未指定",
                        (edit, v) => edit.EditScreen(id, page => page.shortcutScope = v));
            }

            var outgoing = _asset.routes.Where(r => r.from == id).ToArray();
            var routes = Fold("routes", outgoing.Length > 0 ? $"遷移先 ({outgoing.Length})" : "遷移先と先読み",
                outgoing.Length > 0 && outgoing.Length <= GraphElements.VisibleLinks);
            Field(new Toggle("全遷移先を先読み"), "preload-all", screen.preloadAll,
                (edit, v) => edit.EditScreen(id, page => page.preloadAll = v), routes);
            Links(routes, outgoing, link => "→ " + link.to +
                (link.preload || screen.preloadAll ? $"　先読み {link.priority}" : ""),
                link => _graph.SelectRoute(id, link.to));
        }

        /// <summary>ビューの実装と引数型を選び、通常画面の戻り値またはモーダルの回答型を設定する。</summary>
        private void ViewOptions(Spec screen)
        {
            var id = screen.id;
            var options = Fold("view-options", "ビューと型");
            Field<UnityEngine.Object>(new ObjectField("ビューの C#")
            {
                objectType = typeof(MonoScript), allowSceneObjects = false,
                tooltip = "既存の NavigationView を共有する場合に指定します。未指定なら生成したビューを使います。"
            }, "view-script", screen.viewScript, (edit, value) => edit.SetView(id, (MonoScript)value), options);
            Field(new Toggle("引数型を生成"), "generate-arguments", screen.generateArguments,
                (edit, v) => edit.EditScreen(id, page => page.generateArguments = v), options);
            if (!screen.generateArguments)
                Text("引数の型", "arguments", screen.arguments, (edit, v) => edit.EditScreen(id, page => page.arguments = v), options);
            if (screen.Modal)
                Text("回答の型", "answer", screen.result, (edit, v) =>
                {
                    if (v.Length == 0) throw new ArgumentException("モーダルの回答型を指定してください。");
                    edit.EditScreen(id, page => page.result = v);
                }, options);
            else
                Text("戻り値の型", "result", screen.backResult, (edit, v) => edit.EditScreen(id, page => page.backResult = v), options);
            ViewSource(id, options);
        }

        /// <summary>ビューの実装を探して、既存ファイルを開くか新規作成する操作を表示する。</summary>
        private void ViewSource(string id, VisualElement parent)
        {
            var script = _viewScript?.Invoke(id);
            if (script && _openView != null)
                parent.Add(new Button(() => _openView(id))
                {
                    name = "open-view", text = "ビューを開く", tooltip = AssetDatabase.GetAssetPath(script)
                });
            else if (_createView != null && _graph.Writable)
                parent.Add(new Button(() => _createView(id))
                {
                    name = "new-view", text = "ビューの雛形を作成",
                    tooltip = "登録コードを更新し、プロファイルと同じフォルダーに作成します。"
                });
        }

        /// <summary>親セッション、画面の所属、保持するシーンとサービスを表示する。</summary>
        private void Session(string id)
        {
            var session = _asset.sessions.Single(s => s.id == id);
            Title("セッション　" + _graph.SessionPath(id));
            Choice("親セッション", "session-parent", session.parent, _asset.sessions.Where(s => s.id != id).Select(s => s.id),
                "なし", (edit, parent) => edit.SetSessionParent(id, parent));
            Text("引数の型", "session-arguments", session.arguments,
                (edit, v) => edit.EditSession(id, data => data.arguments = v));
            Field<Enum>(new EnumField("入場手順", session.order), "session-order", session.order,
                (edit, v) => edit.EditSession(id, data => data.order = (TransitionOrder)v));
            Text("演出 ID", "session-effect", session.effect, (edit, v) => edit.EditSession(id, data => data.effect = v));
            Ownership(session.scenes, session.requiredServices, (edit, keys, services) =>
                edit.EditSession(id, data =>
                {
                    data.scenes = keys;
                    data.requiredServices = services;
                }));
            var pages = _asset.screens.Where(s => s.session == id).ToArray();
            if (pages.Length > 0)
            {
                var members = Fold("members", $"所属画面 ({pages.Length})", true);
                Links(members, pages, s => s.id, s => _selectScreen(s.id));
            }
            if (_graph.Writable)
                _fields.Add(new Button(() => _graph.Apply(edit => edit.RemoveSession(id)))
                    { text = "セッションを外して親へ戻す", tooltip = "画面と子セッションは保持されます。Undo で元に戻せます。" });
        }

        /// <summary>遷移元と遷移先に対応する経路の先読みや演出の設定を表示する。</summary>
        private void Route(Link link)
        {
            Title(link.from + " → " + link.to);
            Field<Enum>(new EnumField("遷移手順", link.order), "route-order", link.order,
                (edit, v) => edit.EditRoute(link.from, link.to, item => item.order = (TransitionOrder)v));
            Text("演出 ID", "route-effect", link.effect, (edit, v) => edit.EditRoute(link.from, link.to, item => item.effect = v));
            bool inherited = _asset.screens.Any(page => page.id == link.from && page.preloadAll);
            var preload = new Toggle("先読み");
            Field(preload, "route-preload", inherited || link.preload,
                (edit, v) => edit.SetPreload(link.from, link.to, v, link.priority));
            if (inherited)
            {
                preload.SetEnabled(false);
                _fields.Line(link.from + " の「全遷移先を先読み」が有効です。");
            }
            if (inherited || link.preload)
                Number("優先度", "route-priority", link.priority, (edit, v) => edit.SetPreload(link.from, link.to, link.preload, v));
            Links(_fields, new[] { link.from, link.to }, id => id, _selectScreen);
        }

        /// <summary>シーンキーとサービス名を一緒に編集し、所属する画面またはセッションへ反映する。</summary>
        private void Ownership(string[] scenes, string[] services, Action<NavigationGraphAuthoring, string[], string[]> save)
        {
            var count = scenes.Length + services.Length;
            var group = Fold("requirements", "シーンとサービス" + (count > 0 ? $" ({count})" : ""), count > 0);
            void Keys(string title, string[] keys, IEnumerable<string> choices, bool scene)
            {
                foreach (var key in keys)
                {
                    var row = group.Append(new VisualElement());
                    row.style.flexDirection = FlexDirection.Row;
                    if (_catalog && scene)
                    {
                        var button = new Button(() => SceneGraphWindow.Reveal(_catalog, key))
                        {
                            text = key,
                            tooltip = "Scene Graph で保持元を表示"
                        };
                        row.Append(button).style.flexGrow = 1;
                    }
                    else
                    {
                        row.Line(key).style.flexGrow = 1;
                    }
                    if (_graph.Writable) row.Add(new Button(() => Change(keys.Where(k => k != key).ToArray())) { text = "−" });
                }
                void Change(string[] updated) => _graph.Apply(edit => save(edit, scene ? updated : scenes, scene ? services : updated));
                if (!_graph.Writable) return;
                if (_catalog)
                {
                    var available = choices.Except(keys).ToArray();
                    if (available.Length == 0) return;
                    Choice(title + "を追加", scene ? "add-scene" : "add-service", "", available, "選択",
                        (edit, id) =>
                        {
                            if (string.IsNullOrEmpty(id)) return;
                            var updated = keys.Append(id).ToArray();
                            save(edit, scene ? updated : scenes, scene ? services : updated);
                        }, group);
                }
                else
                {
                    var field = group.Append(new TextField(title + "を追加") { isDelayed = true });
                    field.RegisterValueChangedCallback(e =>
                    {
                        var id = e.newValue.Trim();
                        if (id.Length != 0 && !keys.Contains(id)) Change(keys.Append(id).ToArray());
                    });
                }
            }
            Keys("シーン", scenes, _catalog ? _catalog.scenes.Select(s => s.key) : Array.Empty<string>(), true);
            Keys("サービス", services, _catalog ? _catalog.services.Select(s => s.name) : Array.Empty<string>(), false);
            if (group.childCount == 0)
                group.Line(_graph.Writable ? "Scene Catalog にシーンかサービスを登録してください。" : "指定なし");
        }
    }
}
