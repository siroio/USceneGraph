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
    // A native inspector for the current GraphView selection. Changes go through the same
    // validate-before-Undo path as port gestures and group drops.
    internal sealed class NavigationDetails : ScrollView
    {
        private readonly NavigationCatalogAsset _asset;
        private readonly SceneCatalogAsset _catalog;
        private readonly NavigationCanvas _graph;
        private readonly Action<string> _selectSession;
        private readonly Action<string> _selectScreen, _createView, _openView;
        private readonly Func<string, MonoScript> _viewScript;
        private readonly VisualElement _fields = new();
        private readonly Label _live;

        internal NavigationDetails(NavigationCatalogAsset asset, SceneCatalogAsset catalog, NavigationCanvas graph,
            Action<string> selectSession, Action<string> selectScreen, Action<string> createView = null,
            Func<string, MonoScript> viewScript = null, Action<string> openView = null)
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
            style.minWidth = 245;
            contentContainer.style.paddingLeft = contentContainer.style.paddingRight = 7;
            contentContainer.style.paddingBottom = 12;
            _live = this.Line("");
            _live.style.whiteSpace = WhiteSpace.Normal;
            _live.style.display = DisplayStyle.None;
            Add(_fields);
        }

        internal void Show(object selected)
        {
            _fields.Clear();
            if (EditorApplication.isPlayingOrWillChangePlaymode) Inspect(selected);
            else if (selected is Spec screen) Screen(screen);
            else if (selected is Link link) Route(link);
            else if (selected is string id && _asset.sessions.Any(s => s.id == id)) Session(id);
            else Settings();
        }

        private void Inspect(object selected)
        {
            if (selected is Spec page)
            {
                ViewSource(page.id);
                var path = _graph.SessionPath(page.session);
                if (!string.IsNullOrEmpty(path))
                {
                    Title("セッション");
                    _fields.Add(new Button(() => _selectSession(page.session)) { text = path });
                }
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
            if (selected is Link route) Title(route.from + " → " + route.to);
            else if (selected is string session) Title(_graph.SessionPath(session));
            else Title("画面");
            foreach (var screen in _asset.screens)
            {
                if (selected is string group && screen.session != group) continue;
                _fields.Add(new Button(() => _selectScreen(screen.id)) { text = screen.id });
            }
        }

        internal void Status(string message)
        {
            _live.text = message ?? "";
            _live.style.display = string.IsNullOrEmpty(message) ? DisplayStyle.None : DisplayStyle.Flex;
        }

        private void Title(string text)
        {
            var title = _fields.Line(text);
            title.style.whiteSpace = WhiteSpace.Normal;
            title.style.unityFontStyleAndWeight = FontStyle.Bold;
            title.style.marginTop = 9;
            title.style.marginBottom = 4;
        }

        private void Field<T>(BaseField<T> field, string key, T value, Action<NavigationGraphAuthoring, T> change)
        {
            field.name = key;
            field.SetValueWithoutNotify(value);
            field.labelElement.style.minWidth = field.labelElement.style.width = 120;
            field.style.marginBottom = 3;
            field.SetEnabled(_graph.Writable);
            field.RegisterValueChangedCallback(e =>
            {
                if (!_graph.Apply(edit => change(edit, e.newValue))) field.SetValueWithoutNotify(e.previousValue);
            });
            _fields.Add(field);
        }

        private void Text(string label, string key, string value, Action<NavigationGraphAuthoring, string> change) =>
            Field(new TextField(label) { isDelayed = true }, key, value ?? "", (edit, input) => change(edit, input.Trim()));

        private void Number(string label, string name, int value, Action<NavigationGraphAuthoring, int> change) =>
            Field(new IntegerField(label) { isDelayed = true }, name, value, change);

        private void Choice(string label, string name, string value, IEnumerable<string> values, string none,
            Action<NavigationGraphAuthoring, string> change)
        {
            var choices = new List<string> { "" };
            choices.AddRange(values.Where(v => !string.IsNullOrEmpty(v)).Distinct().OrderBy(v => v, StringComparer.Ordinal));
            string Display(string id) => string.IsNullOrEmpty(id) ? none : id;
            Field(new DropdownField(label, choices, 0, Display, Display), name, value ?? "", change);
        }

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
            Title("セッション");
            foreach (var section in _asset.sessions)
                _fields.Add(new Button(() => _selectSession(section.id)) { text = _graph.SessionPath(section.id) });
            if (_asset.sessions.Length == 0) _fields.Line("上の追加欄から作成できます。");
            Title("画面");
            foreach (var page in _asset.screens)
                _fields.Add(new Button(() => _selectScreen(page.id)) { text = page.id });
        }

        private void Screen(Spec screen)
        {
            var id = screen.id;
            Title((screen.Modal ? "モーダル　" : "画面　") + id);
            Choice("セッション", "session", screen.session, _asset.sessions.Select(s => s.id), "なし",
                (edit, v) => edit.AssignSession(new[] { id }, v));
            if (!string.IsNullOrEmpty(screen.session))
                _fields.Add(new Button(() => _selectSession(screen.session)) { text = _graph.SessionPath(screen.session) });
            Field<UnityEngine.Object>(new ObjectField("ビューの C#")
            {
                objectType = typeof(MonoScript), allowSceneObjects = false,
                tooltip = "既存の NavigationView を共有する場合に指定します。未指定なら生成したビューを使います。"
            }, "view-script", screen.viewScript, (edit, value) => edit.SetView(id, (MonoScript)value));
            Field(new Toggle("引数型を生成"), "generate-arguments", screen.generateArguments,
                (edit, v) => edit.EditScreen(id, page => page.generateArguments = v));
            if (!screen.generateArguments)
                Text("引数の型", "arguments", screen.arguments, (edit, v) => edit.EditScreen(id, page => page.arguments = v));
            if (screen.Modal)
                Text("回答の型", "answer", screen.result, (edit, v) =>
                {
                    if (v.Length == 0) throw new ArgumentException("モーダルの回答型を指定してください。");
                    edit.EditScreen(id, page => page.result = v);
                });
            else
            {
                Text("戻り値の型", "result", screen.backResult, (edit, v) => edit.EditScreen(id, page => page.backResult = v));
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
                Field(new Toggle("全遷移先を先読み"), "preload-all", screen.preloadAll,
                    (edit, v) => edit.EditScreen(id, page => page.preloadAll = v));
            }
            Number("準備データ MiB", "data-size", screen.preparationMiB,
                (edit, v) => edit.EditScreen(id, page => page.preparationMiB = v));
            Text("演出 ID", "screen-effect", screen.effect, (edit, v) => edit.EditScreen(id, page => page.effect = v));
            Ownership(screen.scenes, screen.requiredServices, (edit, keys, services) =>
                edit.EditScreen(id, page => { page.scenes = keys; page.requiredServices = services; }));
            ViewSource(id);
            if (screen.Modal) return;
            Title("遷移先");
            foreach (var link in _asset.routes.Where(r => r.from == id))
                _fields.Add(new Button(() => _graph.SelectRoute(id, link.to)) { text = "→ " + link.to });
        }

        private void ViewSource(string id)
        {
            var script = _viewScript?.Invoke(id);
            if (script && _openView != null)
                _fields.Add(new Button(() => _openView(id))
                {
                    name = "open-view", text = "ビューを開く", tooltip = AssetDatabase.GetAssetPath(script)
                });
            else if (_createView != null && _graph.Writable)
                _fields.Add(new Button(() => _createView(id))
                {
                    name = "new-view", text = "ビューの雛形を作成",
                    tooltip = "登録コードを更新し、プロファイルと同じフォルダーに作成します。"
                });
        }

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
                edit.EditSession(id, data => { data.scenes = keys; data.requiredServices = services; }));
            Title("所属画面");
            foreach (var page in _asset.screens.Where(s => s.session == id))
                _fields.Add(new Button(() => _selectScreen(page.id)) { text = page.id });
            if (_graph.Writable)
                _fields.Add(new Button(() => _graph.Apply(edit => edit.RemoveSession(id)))
                    { text = "セッションを外して親へ戻す", tooltip = "画面と子セッションは保持されます。Undo で元に戻せます。" });
        }

        private void Route(Link link)
        {
            Title(link.from + " → " + link.to);
            Field<Enum>(new EnumField("遷移手順", link.order), "route-order", link.order,
                (edit, v) => edit.EditRoute(link.from, link.to, item => item.order = (TransitionOrder)v));
            Text("演出 ID", "route-effect", link.effect, (edit, v) => edit.EditRoute(link.from, link.to, item => item.effect = v));
            Field(new Toggle("先読み"), "route-preload", link.preload,
                (edit, v) => edit.SetPreload(link.from, link.to, v, link.priority));
            Number("優先度", "route-priority", link.priority, (edit, v) => edit.SetPreload(link.from, link.to, link.preload, v));
            _fields.Add(new Button(() => _selectScreen(link.from)) { text = link.from });
            _fields.Add(new Button(() => _selectScreen(link.to)) { text = link.to });
        }

        private void Ownership(string[] scenes, string[] services, Action<NavigationGraphAuthoring, string[], string[]> save)
        {
            void Keys(string title, string[] keys, IEnumerable<string> choices, bool scene)
            {
                Title(title);
                foreach (var key in keys)
                {
                    var row = _fields.Append(new VisualElement());
                    row.style.flexDirection = FlexDirection.Row;
                    if (_catalog && scene)
                        row.Append(new Button(() => SceneGraphWindow.Reveal(_catalog, key)) { text = key, tooltip = "Scene Graph で保持元を表示" }).style.flexGrow = 1;
                    else row.Line(key).style.flexGrow = 1;
                    if (_graph.Writable) row.Add(new Button(() => Change(keys.Where(k => k != key).ToArray())) { text = "−" });
                }
                void Change(string[] updated) => _graph.Apply(edit => save(edit, scene ? updated : scenes, scene ? services : updated));
                if (!_graph.Writable) return;
                if (_catalog)
                {
                    Choice("追加", scene ? "add-scene" : "add-service", "", choices.Except(keys), "選択",
                        (edit, id) =>
                        {
                            if (string.IsNullOrEmpty(id)) return;
                            var updated = keys.Append(id).ToArray();
                            save(edit, scene ? updated : scenes, scene ? services : updated);
                        });
                }
                else
                {
                    var field = _fields.Append(new TextField("追加") { isDelayed = true });
                    field.RegisterValueChangedCallback(e =>
                    {
                        var id = e.newValue.Trim();
                        if (id.Length != 0 && !keys.Contains(id)) Change(keys.Append(id).ToArray());
                    });
                }
            }
            Keys("必要なシーン", scenes, _catalog ? _catalog.scenes.Select(s => s.key) : Array.Empty<string>(), true);
            Keys("必要なサービス", services, _catalog ? _catalog.services.Select(s => s.name) : Array.Empty<string>(), false);
        }
    }
}
