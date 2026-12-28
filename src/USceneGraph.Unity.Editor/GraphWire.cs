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
            var claim = edge.Demand != null && (query.Claims || query.Area == GraphArea.Owners);
            string kind = edge.Kind switch
            {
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
