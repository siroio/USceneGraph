using System;
using System.Linq;
using UnityEditor;
using UnityEditor.Experimental.GraphView;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace USceneGraph.Unity.Editor
{
    internal sealed partial class GraphPanel
    {
        internal Action<SearchWindowContext, SceneGraphSearch> PresentSearch =
            (context, provider) => SearchWindow.Open(context, provider);

        private SceneGraphSearch _picker;
        private string _pendingSelection;

        private void ConfigureSearch()
        {
            _canvas.FocusAfterEdit = FocusAfterEdit;
            _canvas.OpenSearch = (source, kind, screen) => Choose(source, kind, screen, source == null);
            RegisterCallback<DetachFromPanelEvent>(_ =>
            {
                if (_picker) UnityEngine.Object.DestroyImmediate(_picker);
                _picker = null;
            });
        }

        private void FocusAfterEdit(string key)
        {
            // The next indexed document may arrive after the edit, e.g. after a scene import.
            _pendingSelection = "scene/" + key;
            ClearSearch();
            if (_browsing)
            {
                _table.Filter = GraphRowFilter.All;
                _listFilter.SetValueWithoutNotify(_table.Filters[_table.Filter]);
            }
            if (_query.Area == GraphArea.Problems || _query.Area == GraphArea.Owners) SetArea(GraphArea.All);
        }

        private static Vector2 Below(VisualElement button) =>
            GUIUtility.GUIToScreenPoint(new Vector2(button.worldBound.center.x, button.worldBound.yMax));

        private void Choose(string source, SceneLink kind, Vector2 screen, bool atCursor = false)
        {
            if (!_query.Authoring || _play || !_asset) return;
            var point = _browsing ? default : _canvas.InsertionPoint(source, atCursor ? screen : null);
            if (!_picker)
            {
                _picker = ScriptableObject.CreateInstance<SceneGraphSearch>();
                _picker.hideFlags = HideFlags.HideAndDontSave;
            }
            PopulateSearch(_picker, source, kind, point);
            var context = new SearchWindowContext(screen, 380, 400);
            if (_picker.CreateSearchTree(context).Count <= 1)
            {
                _canvas.OnError?.Invoke(source == null ? "追加できるシーンはありません。" : "接続できるシーンはありません。");
                return;
            }
            PresentSearch(context, _picker);
        }

        internal void PopulateSearch(SceneGraphSearch picker, string source, SceneLink kind, Vector2 point)
        {
            var catalog = _asset;
            bool fromList = _browsing;
            picker.Populate(new SceneGraphAuthoring(catalog), source, kind, choice =>
            {
                if (catalog != _asset || !_query.Authoring || _play || !catalog) return;
                _canvas.TryEdit(edit =>
                {
                    if (source == null)
                    {
                        var scene = AssetDatabase.LoadAssetAtPath<SceneAsset>(choice.Path);
                        FocusAfterEdit(fromList ? edit.AddSceneFromList(scene) : edit.AddScene(scene, point));
                        return;
                    }
                    if (choice.Key == null)
                        edit.AddAndConnect(source, AssetDatabase.LoadAssetAtPath<SceneAsset>(choice.Path),
                            fromList ? null : point, kind);
                    else edit.Connect(source, choice.Key, kind);
                    if (kind == SceneLink.Required) _dependencies.SetValueWithoutNotify(_query.Dependencies = true);
                    else _preloads.SetValueWithoutNotify(_query.Preloads = true);
                    FocusAfterEdit(source);
                });
            });
        }

        private void EditControls(VisualElement fields, VisualElement parent, GraphNode model)
        {
            var asset = AssetDatabase.LoadAssetAtPath<SceneAsset>(model.Path);
            if (fields.childCount == 0) CreateFields(fields, model.Key, asset, model.EstimatedMiB, model.Priority, model.DebugOnly, model.Addressable);
            else
            {
                // Keep focus and uncommitted delayed text when adjacent fields refresh or Undo fires.
                Sync(fields.Q<ObjectField>("asset"), (UnityEngine.Object)asset);
                Sync(fields.Q<IntegerField>("estimate"), model.EstimatedMiB);
                Sync(fields.Q<IntegerField>("priority"), model.Priority);
                Sync(fields.Q<Toggle>("debug-only"), model.DebugOnly);
                if (fields.Q<Toggle>("addressable") is Toggle toggle) Sync(toggle, model.Addressable);
            }
            LinkList(parent, model, SceneLink.Required);
            LinkList(parent, model, SceneLink.Preload);
        }

        private static void Sync<T>(BaseField<T> field, T value)
        {
            if (!Equals(field.value, value)) field.SetValueWithoutNotify(value);
        }

        private void CreateFields(VisualElement body, string sceneKey, SceneAsset asset, int estimatedMiB, int preloadPriority, bool debugOnly, bool addressable)
        {
            var key = body.Append(new TextField("キー")
            {
                name = "key", value = sceneKey, isDelayed = true,
                tooltip = "カタログ内の接続も更新します。シーン内とコード内のキーは別途更新してください。"
            });
            key.RegisterValueChangedCallback(e =>
            {
                if (_canvas.TryEdit(edit => edit.Rename(sceneKey, e.newValue))) FocusAfterEdit(e.newValue);
                else key.SetValueWithoutNotify(sceneKey);
            });
            var scene = body.Append(new ObjectField("シーン")
            {
                name = "asset", objectType = typeof(SceneAsset), allowSceneObjects = false,
                value = asset
            });
            scene.RegisterValueChangedCallback(e =>
            {
                if (!_canvas.TryEdit(edit => edit.SetScene(sceneKey, (SceneAsset)e.newValue))) scene.SetValueWithoutNotify(e.previousValue);
            });
            if (SceneDelivery.Lookup != null || addressable)
            {
                var use = body.Append(new Toggle("Addressables")
                {
                    name = "addressable", value = addressable,
                    tooltip = "Addressables Groups に登録済みのシーンを GUID で読み込みます。"
                });
                use.RegisterValueChangedCallback(e =>
                {
                    if (!_canvas.TryEdit(edit => edit.SetAddressable(sceneKey, e.newValue)))
                        use.SetValueWithoutNotify(e.previousValue);
                });
            }
            var debug = body.Append(new Toggle("デバッグ専用")
            {
                name = "debug-only", value = debugOnly,
                tooltip = "通常の Player 用カタログから除外します。Editor では Scene List への登録は不要です。"
            });
            debug.RegisterValueChangedCallback(e =>
            {
                if (!_canvas.TryEdit(edit => edit.SetDebugOnly(sceneKey, e.newValue)))
                    debug.SetValueWithoutNotify(e.previousValue);
            });
            var estimate = body.Append(new IntegerField("見積もり (MiB)")
            {
                name = "estimate", value = estimatedMiB, isDelayed = true,
                tooltip = "このシーン単体の追加メモリ。0 は未設定です。"
            });
            var priority = body.Append(new IntegerField("優先度")
            {
                name = "priority", value = preloadPriority, isDelayed = true, tooltip = "同じ距離では大きい値から先読みします。"
            });
            estimate.RegisterValueChangedCallback(e =>
            {
                if (!_canvas.TryEdit(edit => edit.SetEstimate(sceneKey, e.newValue, priority.value)))
                    estimate.SetValueWithoutNotify(e.previousValue);
            });
            priority.RegisterValueChangedCallback(e =>
            {
                if (!_canvas.TryEdit(edit => edit.SetEstimate(sceneKey, estimate.value, e.newValue)))
                    priority.SetValueWithoutNotify(e.previousValue);
            });
        }

        private void LinkList(VisualElement parent, GraphNode model, SceneLink kind)
        {
            bool required = kind == SceneLink.Required;
            string id = required ? "required" : "preload";
            var relation = required ? Relation.Dependency : Relation.Preload;
            var links = model.Outgoing.Where(e => e.Kind == relation).ToList();
            var block = parent.Part("link-list");
            var heading = block.Part("row");
            heading.Line((required ? "必須依存" : "先読み") + $"  ({links.Count})", "section-name");
            Button add = null;
            add = heading.Action("＋ 追加…", () => Choose(model.Key, kind, Below(add)),
                "接続先を検索します。未登録のシーンも追加して接続できます。");
            add.name = "add-" + id;
            foreach (var edge in links)
            {
                var row = block.Part("row");
                row.Action(edge.To.Key, () => Navigate(edge.To.Id), edge.To.Path).AddToClassList("link-target");
                if (!string.IsNullOrEmpty(edge.Service))
                {
                    row.Action(edge.Service, () => Selection.activeObject = _asset, "必須サービスを Inspector で確認します。");
                    continue;
                }
                row.Action("解除", () => _canvas.TryEdit(edit => edit.Disconnect(model.Key, edge.To.Key, kind)),
                    "この接続だけを解除します。").name = "remove-" + id + "-" + edge.To.Key;
            }
        }
    }
}
