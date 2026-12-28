using System.Linq;
using UnityEditor.Experimental.GraphView;
using UnityEngine.UIElements;

namespace USceneGraph.Unity.Editor
{
    // The port describes the relationship. GraphView manages the connection and its rendering.
    internal static class GraphWire
    {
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
            var output = Terminal(from, Direction.Output, kind, tip);
            var input = Terminal(to, Direction.Input, edge.From.Key, tip);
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
                port.portName = required ? "必須" : "先読み";
                port.tooltip = required ? "起動に必要なシーン。循環する接続は作成できません。" :
                    "自動先読みの候補。必須依存と独立して設定します。";
                (input ? node.inputContainer : node.outputContainer).Add(port);
            }
        }

        private static Port Terminal(Node node, Direction direction, string label, string tip)
        {
            var port = node.InstantiatePort(Orientation.Horizontal, direction, Port.Capacity.Multi, typeof(SceneKey));
            // These are facts from the catalog and runtime. Users may move nodes, never rewire facts.
            port.RemoveManipulator(port.edgeConnector);
            port.portName = label;
            port.tooltip = tip;
            var parent = direction == Direction.Input ? node.inputContainer : node.outputContainer;
            parent.Add(port);
            return port;
        }
    }
}
