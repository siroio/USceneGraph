using System;
using System.Collections.Generic;
using UnityEngine.UIElements;

namespace USceneGraph.Unity.Editor
{
    internal static class GraphElements
    {
        internal static T Append<T>(this VisualElement parent, T child) where T : VisualElement
        {
            parent.Add(child);
            return child;
        }

        internal static VisualElement Part(this VisualElement parent, string kind)
        {
            var part = parent.Append(new VisualElement());
            part.AddToClassList(kind);
            return part;
        }

        internal static Label Line(this VisualElement parent, string text, string kind = null)
        {
            var label = parent.Append(new Label(text ?? "") { enableRichText = false });
            if (kind != null) label.AddToClassList(kind);
            return label;
        }

        internal static Button Action(this VisualElement parent, string text, Action click, string tip = "") =>
            parent.Append(new Button(click) { text = text, tooltip = tip, enableRichText = false });

        internal static string Reason(SceneDemand demand) => demand.Preload is ScenePreload plan
            ? $"自動先読み   {plan.Source} から {plan.Distance} 段" : demand.Reason;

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

        internal static string Status(SceneSnapshot state)
        {
            string phase = Phase(state.Phase);
            if (state.Phase == ScenePhase.Absent && state.Pending.Count > 0) return "ロード待ち";
            if (state.Target == SceneMode.None) return phase;
            return $"{phase}   {state.Target}";
        }

        internal static string SceneName(string path)
        {
            if (string.IsNullOrEmpty(path)) return "シーン未設定";
            int slash = path.LastIndexOf('/');
            int parent = slash > 0 ? path.LastIndexOf('/', slash - 1) : -1;
            return path.Substring(parent + 1);
        }

        internal static string Summary(SceneSnapshot state)
        {
            var parts = new List<string> { Status(state) };
            if (state.Owners.Count > 0) parts.Add($"保持 {state.Owners.Count}");
            if (state.Pending.Count > 0) parts.Add($"予約 {state.Pending.Count}");
            if (state.ObserverCount > 0) parts.Add($"監視 {state.ObserverCount}");
            return string.Join("   ", parts);
        }
    }
}
