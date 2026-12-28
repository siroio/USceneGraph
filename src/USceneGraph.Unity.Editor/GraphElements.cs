using System;
using System.Linq;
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

        internal static string Summary(GraphNode node)
        {
            if (node.IsScope) return node.Path;
            if (node.Missing) return "カタログに未登録";
            var state = node.State;
            if (state != null)
                return $"保持 {state.Owners.Count}   予約 {state.Pending.Count}   監視 {state.ObserverCount}";
            return $"必須 {node.Outgoing.Count(e => e.Kind == Relation.Dependency)}   " +
                $"参照 {node.Outgoing.Count(e => e.IsReference)}   公開 {node.Index?.Exports.Count ?? 0}";
        }
    }
}
