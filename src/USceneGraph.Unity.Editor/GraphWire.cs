using System.Linq;
using UnityEditor;
using UnityEditor.Experimental.GraphView;
using UnityEngine;
using UnityEngine.UIElements;

namespace USceneGraph.Unity.Editor
{
    // The port describes the relationship. GraphView manages the connection and its rendering.
    internal static class GraphWire
    {
        // GraphView draws the wires from the two native port colors. Text remains
        // meaningful when color is not available or a selected edge is highlighted.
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

        private static void Describe(Port port, Relation kind, string label, string tooltip)
        {
            port.portColor = Tint(kind);
            port.portName = label;
            port.tooltip = tooltip;
            port.Q<Label>()?.AddToClassList("port-name");
        }

        internal static Edge Connect(Node from, Node to, WireGroup group, GraphQuery query)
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
            var output = Terminal(from, Direction.Output, relation, kind, tip);
            var input = Terminal(to, Direction.Input, relation, edge.From.Key, tip);
            var connection = output.ConnectTo(input);
            connection.capabilities = Capabilities.Selectable;
            connection.tooltip = tip;
            return connection;
        }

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

        private static Port Terminal(Node node, Direction direction, Relation kind, string label, string tip)
        {
            var port = node.InstantiatePort(Orientation.Horizontal, direction, Port.Capacity.Multi, typeof(SceneKey));
            // These are facts from the catalog and runtime. Users may move nodes, never rewire facts.
            port.RemoveManipulator(port.edgeConnector);
            Describe(port, kind, label, tip);
            var parent = direction == Direction.Input ? node.inputContainer : node.outputContainer;
            parent.Add(port);
            return port;
        }
    }
}
