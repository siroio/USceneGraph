using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace USceneGraph.Unity.Editor
{
    /// <summary>シーングラフの各ペインで共有する UI Toolkit 要素と表示用の文言。</summary>
    internal static class GraphElements
    {
        /// <summary>一致が 1 件以上のとき、未選択なら先頭または末尾から巡回する。</summary>
        internal static int NextMatch(int current, int count, bool previous) =>
            previous ? (current <= 0 ? count - 1 : current - 1) : (current + 1) % count;

        /// <summary>ウィンドウ内で検索欄へ移動し、F3 で次、Shift + F3 で前の一致へ移動する。</summary>
        internal static void BindSearch(this VisualElement pane, ToolbarSearchField field, Action<bool> step)
        {
            field.tooltip += "   Ctrl / Cmd + F で検索、F3 / Shift + F3 で次・前へ";
            pane.RegisterCallback<KeyDownEvent>(e =>
            {
                if (e.altKey) return;
                if (e.actionKey && !e.shiftKey && e.keyCode == KeyCode.F)
                {
                    var input = field.Q<TextField>();
                    input?.Focus();
                    input?.SelectAll();
                }
                else if (!e.actionKey && e.keyCode == KeyCode.F3 && !string.IsNullOrWhiteSpace(field.value))
                    step(e.shiftKey);
                else return;
                e.StopPropagation();
            }, TrickleDown.TrickleDown);
        }

        /// <summary>アセットが存在し、保存済みなら Unity から編集可能かを調べる。</summary>
        internal static bool CanEdit(UnityEngine.Object asset) =>
            asset && (!EditorUtility.IsPersistent(asset) || AssetDatabase.IsOpenForEdit(asset));

        /// <summary>保存先を選んで重複しないパスに新しい定義アセットを作る。</summary>
        internal static T NewCatalog<T>(string title, string fileName) where T : ScriptableObject
        {
            var path = EditorUtility.SaveFilePanelInProject(title, fileName, "asset", "保存先を選んでください。");
            if (string.IsNullOrEmpty(path)) return null;
            var asset = ScriptableObject.CreateInstance<T>();
            AssetDatabase.CreateAsset(asset, AssetDatabase.GenerateUniqueAssetPath(path));
            return asset;
        }

        /// <summary>親に追加した要素を返し、その場で子要素を組み立てられるようにする。</summary>
        internal static T Append<T>(this VisualElement parent, T child) where T : VisualElement
        {
            parent.Add(child);
            return child;
        }

        /// <summary>ドッキング時の幅に合わせ、選択状態とスクロール位置を保ったまま二つのペインの向きを切り替える。</summary>
        internal static TwoPaneSplitView DetailSplit(this VisualElement parent, string key,
            int detailWidth, int sideBySideWidth)
        {
            var split = parent.Append(new TwoPaneSplitView(1, detailWidth, TwoPaneSplitViewOrientation.Horizontal)
                { viewDataKey = key });
            split.style.flexGrow = 1;
            split.RegisterCallback<GeometryChangedEvent>(e =>
            {
                if (e.newRect.width <= 0) return;
                bool narrow = e.newRect.width < sideBySideWidth;
                parent.EnableInClassList("narrow", narrow);
                split.orientation = narrow ? TwoPaneSplitViewOrientation.Vertical : TwoPaneSplitViewOrientation.Horizontal;
            });
            return split;
        }

        /// <summary>一覧をスクロールせずに表示する最大行数。</summary>
        internal const int VisibleLinks = 5;

        /// <summary>少数の接続は詳細欄に並べ、長い一覧では ListView に行の再利用を任せる。</summary>
        internal static void LinkRows<T>(this VisualElement parent, T[] links,
            Func<VisualElement> make, Action<VisualElement, T> bind)
        {
            void Bind(VisualElement row, int index)
            {
                row.userData = links[index];
                bind(row, links[index]);
            }
            if (links.Length <= VisibleLinks)
            {
                for (int i = 0; i < links.Length; i++) Bind(parent.Append(make()), i);
                return;
            }

            const int itemHeight = 26;
            var list = parent.Append(new ListView(links, itemHeight, make, Bind) { selectionType = SelectionType.None });
            list.AddToClassList("link-rows");
            list.style.height = itemHeight * VisibleLinks;
            list.style.flexShrink = 0;
        }

        /// <summary>用途に応じたスタイルクラスを付けて表示領域を追加する。</summary>
        internal static VisualElement Part(this VisualElement parent, string kind)
        {
            var part = parent.Append(new VisualElement());
            part.AddToClassList(kind);
            return part;
        }

        /// <summary>一行の説明をラベルとして親要素に追加する。</summary>
        internal static Label Line(this VisualElement parent, string text, string kind = null)
        {
            var label = parent.Append(new Label(text ?? "") { enableRichText = false });
            if (kind != null) label.AddToClassList(kind);
            return label;
        }

        /// <summary>操作名と補足を表示するボタンにクリック処理を登録する。</summary>
        internal static Button Action(this VisualElement parent, string text, Action click, string tip = "") =>
            parent.Append(new Button(click) { text = text, tooltip = tip, enableRichText = false });

        /// <summary>通常の要求と自動先読みを区別して保持理由を表示する。</summary>
        internal static string Reason(SceneDemand demand) => demand.Preload is ScenePreload plan
            ? $"自動先読み   {plan.Source} から {plan.Distance} 段" : demand.Reason;

        /// <summary>先読みの進行状況を Editor 用の短い表記に変換する。</summary>
        internal static string PreloadState(ScenePreload info) => info.State switch
        {
            ScenePreloadState.Selected => "対象",
            ScenePreloadState.Loading => "先読み中",
            ScenePreloadState.Held => "先読み済み",
            ScenePreloadState.Consumed => "先読みを使用",
            ScenePreloadState.Failed => "先読み失敗",
            ScenePreloadState.Covered => "必須依存で確保",
            ScenePreloadState.MissingEstimate => "見積もり未設定",
            ScenePreloadState.OverBudget => "予算超過",
            ScenePreloadState.Limit => "件数上限",
            _ => info.State.ToString()
        };

        /// <summary>シーン処理の段階を Editor 用の短い表記に変換する。</summary>
        internal static string Phase(ScenePhase phase) => phase switch
        {
            ScenePhase.Absent => "未ロード",
            ScenePhase.Loading => "読み込み中",
            ScenePhase.Held => "保持中",
            ScenePhase.Starting => "起動中",
            ScenePhase.Active => "稼働中",
            ScenePhase.Stopping => "停止中",
            ScenePhase.Unloading => "解放中",
            ScenePhase.Quarantined => "隔離中",
            _ => phase.ToString()
        };

        /// <summary>隔離などの状態を含めて現在のシーンの状態を表示する。</summary>
        internal static string Status(SceneSnapshot state)
        {
            string phase = Phase(state.Phase);
            if (state.Phase == ScenePhase.Absent && state.Pending.Count > 0) return "ロード待ち";
            if (state.Target == SceneMode.None) return phase;
            return $"{phase}   {state.Target}";
        }

        /// <summary>パスから一覧で読みやすいシーン名を取り出す。</summary>
        internal static string SceneName(string path)
        {
            if (string.IsNullOrEmpty(path)) return "シーン未設定";
            int slash = path.LastIndexOf('/');
            int parent = slash > 0 ? path.LastIndexOf('/', slash - 1) : -1;
            return path.Substring(parent + 1);
        }

        /// <summary>取得済み、予約、必要に応じて監視の件数を要約する。</summary>
        internal static string Summary(SceneSnapshot state, bool includeObservers = true) =>
            Counts(state.Owners.Count, state.Pending.Count, includeObservers ? state.ObserverCount : 0, Status(state));

        /// <summary>保持、予約、監視を混ぜずに件数と状態を一行に整える。</summary>
        internal static string Counts(int leases, int pending, int observers, string status = null)
        {
            var parts = new List<string>(4);
            if (status != null) parts.Add(status);
            if (leases > 0) parts.Add($"保持 {leases}");
            if (pending > 0) parts.Add($"予約 {pending}");
            if (observers > 0) parts.Add($"監視 {observers}");
            return string.Join("   ", parts);
        }
    }
}
