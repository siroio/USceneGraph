using System.Linq;
using UnityEditor;
using UnityEditor.Experimental.GraphView;
using UnityEngine;
using UnityEngine.UIElements;

namespace USceneGraph.Unity.Editor
{
    /// <summary>GraphView 標準の Port と Edge に関係の種類と説明を割り当てる。</summary>
    internal static class GraphWire
    {
        /// <summary>関係の種類に対応する端子の色を返す。</summary>
        internal static Color Tint(Relation kind)
        {
            bool dark = EditorGUIUtility.isProSkin;
            return kind switch
            {
                Relation.Dependency => dark ? new Color32(113, 189, 247, 255) : new Color32(18, 96, 170, 255),
                Relation.Preload => dark ? new Color32(236, 184, 98, 255) : new Color32(155, 83, 5, 255),
                Relation.Lease => dark ? new Color32(112, 206, 166, 255) : new Color32(0, 111, 73, 255),
                _ => dark ? new Color32(187, 166, 219, 255) : new Color32(107, 74, 150, 255)
            };
        }

        /// <summary>線の色が判別できない場合にも関係が分かるよう、端子に文字と補足を付ける。</summary>
        private static void Describe(Port port, Relation kind, string label, string tooltip)
        {
            port.AddToClassList("scene-port");
            port.portColor = Tint(kind);
            port.portName = label;
            port.tooltip = tooltip;
            port.Q<Label>()?.AddToClassList("port-name");
        }

        /// <summary>端子の接続部分と余白を除いた実際の幅に合わせてラベルを収める。</summary>
        internal static void FitLabels(Node node)
        {
            var input = node.inputContainer;
            var output = node.outputContainer;
            const float nodeBorder = 10, socket = 34, relationName = 50;
            bool both = input.childCount > 0 && output.childCount > 0;
            float labels = node.style.width.value.value - nodeBorder - (both ? 2 : 1) * socket;
            float right = both ? Mathf.Max(relationName, labels * .5f) : labels;
            Limit(input, both ? labels - right : labels);
            Limit(output, right);

            static void Limit(VisualElement container, float width)
            {
                foreach (var child in container.Children())
                    if (child is Port port && port.Q<Label>() is Label label)
                        label.style.maxWidth = width;
            }
        }

        /// <summary>既存の関係を表す入出力端子を作り、GraphView の線で接続する。</summary>
        internal static Edge Connect(Node from, Node to, WireGroup group, GraphQuery query, bool vertical)
        {
            var edge = group.Edge;
            if (query.Authoring && query.Shows(edge) && (edge.Kind is Relation.Dependency or Relation.Preload) &&
                !edge.From.Missing && !edge.To.Missing)
            {
                var kindOfLink = edge.Kind == Relation.Dependency ? SceneLink.Required : SceneLink.Preload;
                var source = from.outputContainer.Children().OfType<Port>().Single(p => Equals(p.userData, kindOfLink));
                var target = to.inputContainer.Children().OfType<Port>().Single(p => Equals(p.userData, kindOfLink));
                var wire = source.ConnectTo(target);
                wire.capabilities = Capabilities.Selectable | Capabilities.Deletable;
                wire.tooltip = $"{edge.From.Key} → {edge.To.Key}   {edge.Label}";
                return wire;
            }
            var claim = edge.Demand != null && (query.Claims || query.Area == GraphArea.Owners);
            string kind = edge.Kind switch
            {
                Relation.Preload => "先読み",
                Relation.Serialized => "参照",
                Relation.Read => "Require",
                Relation.Observe => "監視",
                Relation.Dependency => claim ? "必須 " + edge.Label : "必須",
                _ => edge.Label
            };
            if (edge.IsReference && group.Count == 1) kind += " " + edge.ExportId;
            if (group.Count > 1) kind += " ×" + group.Count;
            if (edge.Invalid) kind = "! " + kind;
            var tip = $"{edge.From.Key} → {edge.To.Key}\n{kind}\n{edge.Demand?.Reason ?? edge.Contract}";
            var relation = claim && edge.Kind == Relation.Lease && edge.Demand.Preload != null
                ? Relation.Preload : edge.Kind;
            var output = Terminal(from, Direction.Output, relation, kind, tip, vertical);
            var input = Terminal(to, Direction.Input, relation, edge.From.Key, tip, vertical);
            var connection = output.ConnectTo(input);
            connection.capabilities = Capabilities.Selectable;
            connection.tooltip = tip;
            return connection;
        }

        /// <summary>カタログを編集するときに新しい関係を結べる端子を追加する。</summary>
        internal static void AddConnectors(Node node, SceneLink kind)
        {
            bool required = kind == SceneLink.Required;
            foreach (var direction in new[] { Direction.Input, Direction.Output })
            {
                var port = node.InstantiatePort(Orientation.Horizontal, direction, Port.Capacity.Multi, typeof(SceneKey));
                port.userData = kind;
                bool input = direction == Direction.Input;
                port.name = (input ? "in-" : "out-") + (required ? "required" : "preload");
                Describe(port, required ? Relation.Dependency : Relation.Preload, required ? "必須" : "先読み",
                    required ? "起動に必要なシーン。循環する接続は作成できません。" :
                        "自動先読みの候補。必須依存と独立して設定します。");
                (input ? node.inputContainer : node.outputContainer).Add(port);
            }
        }

        /// <summary>既存の関係を表示する端子を指定された向きで作る。</summary>
        private static Port Terminal(Node node, Direction direction, Relation kind, string label, string tip, bool vertical)
        {
            var orientation = vertical ? Orientation.Vertical : Orientation.Horizontal;
            var port = node.InstantiatePort(orientation, direction, Port.Capacity.Multi, typeof(SceneKey));
            port.RemoveManipulator(port.edgeConnector);
            Describe(port, kind, label, tip);
            var parent = direction == Direction.Input ? node.inputContainer : node.outputContainer;
            if (vertical)
            {
                port.AddToClassList("vertical-link");
                if (direction == Direction.Input)
                {
                    port.name = "reference-in";
                    node.mainContainer.Insert(0, port);
                    return port;
                }
                parent = node.extensionContainer;
            }
            parent.Add(port);
            return port;
        }
    }
}
