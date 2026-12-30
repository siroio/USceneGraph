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
        /// <summary>Unity の検索ウィンドウへ候補と表示位置を渡す処理。</summary>
        internal Action<SearchWindowContext, SceneGraphSearch> PresentSearch =
            (context, provider) => SearchWindow.Open(context, provider);

        /// <summary>現在のアセット選択で使う検索プロバイダー。</summary>
        private SceneGraphSearch _picker;

        /// <summary>カタログの再検査後に選択し直すノードの ID。</summary>
        private string _pendingSelection;

        /// <summary>グラフ上での追加操作と選択欄を検索ウィンドウに接続する。</summary>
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

        /// <summary>編集したキーが次のグラフに現れるまで選択を予約する。</summary>
        private void FocusAfterEdit(string key)
        {
            _pendingSelection = "scene/" + key;
            ClearSearch();
            if (_browsing)
            {
                _table.Filter = GraphRowFilter.All;
                _listFilter.SetValueWithoutNotify(_table.Filters[_table.Filter]);
            }
            if (_query.Area == GraphArea.Problems || _query.Area == GraphArea.Owners) SetArea(GraphArea.All);
        }

        /// <summary>検索を開くボタンの直下を画面座標で返す。</summary>
        private static Vector2 Below(VisualElement button) =>
            GUIUtility.GUIToScreenPoint(new Vector2(button.worldBound.center.x, button.worldBound.yMax));

        /// <summary>追加元、関係の種類、挿入位置を確定してシーンの検索を開始する。</summary>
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

        /// <summary>登録済みのシーンと追加可能なアセットから操作に合う候補を用意する。</summary>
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

        /// <summary>既存の入力欄を再利用してフォーカスと編集中の内容を保ち、依存と先読みの一覧を更新する。</summary>
        private void EditControls(VisualElement fields, VisualElement parent, GraphNode model)
        {
            var asset = AssetDatabase.LoadAssetAtPath<SceneAsset>(model.Path);
            if (fields.childCount == 0) CreateFields(fields, model, asset);
            else
            {
                Sync(fields.Q<ObjectField>("asset"), (UnityEngine.Object)asset);
                Sync(fields.Q<IntegerField>("estimate"), model.EstimatedMiB);
                Sync(fields.Q<IntegerField>("priority"), model.Priority);
                Sync(fields.Q<Toggle>("debug-only"), model.DebugOnly);
                if (fields.Q<Toggle>("addressable") is Toggle toggle) Sync(toggle, model.Addressable);
            }
            LinkList(parent, model, SceneLink.Required);
            LinkList(parent, model, SceneLink.Preload);
        }

        /// <summary>表示値が変わったときだけ変更通知を送らずに入力欄へ反映する。</summary>
        private static void Sync<T>(BaseField<T> field, T value)
        {
            if (!Equals(field.value, value)) field.SetValueWithoutNotify(value);
        }

        /// <summary>選択したシーンの定義、配信設定、先読み条件の入力欄を組み立てる。</summary>
        private void CreateFields(VisualElement body, GraphNode model, SceneAsset asset)
        {
            AddSceneFields(body, model.Key, asset);
            AddDeliveryFields(body, model.Key, model.DebugOnly, model.Addressable);
            AddPreloadFields(body, model.Key, model.EstimatedMiB, model.Priority);
        }

        /// <summary>キーとアセットを編集する。改名が受理されたら新しいキーに選択を移す。</summary>
        private void AddSceneFields(VisualElement body, string sceneKey, SceneAsset asset)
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
        }

        /// <summary>配信方法とデバッグ専用の指定を編集し、無効な組み合わせでは変更前の値に戻す。</summary>
        private void AddDeliveryFields(VisualElement body, string sceneKey, bool debugOnly, bool addressable)
        {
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
        }

        /// <summary>容量と優先度は対で保存し、変更しなかった側の現在値を維持する。</summary>
        private void AddPreloadFields(VisualElement body, string sceneKey, int estimatedMiB, int preloadPriority)
        {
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

        /// <summary>必須依存または先読みの接続先を列挙し、追加と削除の操作を用意する。</summary>
        private void LinkList(VisualElement parent, GraphNode model, SceneLink kind)
        {
            bool required = kind == SceneLink.Required;
            string id = required ? "required" : "preload";
            var relation = required ? Relation.Dependency : Relation.Preload;
            var links = model.Outgoing.Where(e => e.Kind == relation).ToArray();
            var block = parent.Part("link-list");
            var heading = block.Part("row");
            heading.Line((required ? "必須依存" : "先読み") + $"  ({links.Length})", "section-name");
            Button add = null;
            add = heading.Action("＋ 追加…", () => Choose(model.Key, kind, Below(add)),
                "接続先を検索します。未登録のシーンも追加して接続できます。");
            add.name = "add-" + id;
            VisualElement MakeRow()
            {
                var row = new VisualElement();
                row.AddToClassList("row");
                row.Action("", () => Navigate(((GraphEdge)row.userData).To.Id)).AddToClassList("link-target");
                row.Action("", () =>
                {
                    var edge = (GraphEdge)row.userData;
                    if (!string.IsNullOrEmpty(edge.Service)) Selection.activeObject = _asset;
                    else _canvas.TryEdit(edit => edit.Disconnect(model.Key, edge.To.Key, kind));
                }).AddToClassList("link-action");
                return row;
            }
            block.LinkRows(links, MakeRow, (row, edge) =>
            {
                var target = (Button)row[0];
                target.text = edge.To.Key;
                target.tooltip = edge.To.Key + "\n" + edge.To.Path;
                var action = (Button)row[1];
                bool service = !string.IsNullOrEmpty(edge.Service);
                action.name = service ? "service-" + edge.Service : "remove-" + id + "-" + edge.To.Key;
                action.text = service ? edge.Service : "解除";
                action.tooltip = service ? edge.Service + " を Inspector で確認します。" : "この接続だけを解除します。";
            });
        }
    }
}
