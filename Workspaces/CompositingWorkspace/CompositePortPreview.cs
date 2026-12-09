using Godot;

public partial class CompositingWorkspace
{
    private string _previewingPortNode = "";
    private string _previewingPort = "";

    internal string PreviewPort(string nodeId) => nodeId == _previewingPortNode ? _previewingPort : "";

    internal void SetPreviewPort(string nodeId, string port)
    {
        if (selected_graph_node_id != nodeId) return;
        _previewingPortNode = nodeId;
        _previewingPort = port;
        _render();
    }

    private CompositeBuffer? PreviewGraphNode(Resource document, Resource graph)
    {
        string port = PreviewPort(selected_graph_node_id);
        return port.Length == 0
            ? evaluator.evaluate_node_output(document, graph, selected_graph_node_id, preview_time)
            : evaluator.EvaluatePort(document, graph, selected_graph_node_id, port, preview_time);
    }
}

public partial class CompositingEvaluator
{
    internal CompositeBuffer? EvaluatePort(Resource document, Resource graph, string nodeId, string port, double time)
    {
        last_error = "";
        nodes_evaluated = 0;
        var plan = new GraphDependencies(this, document, graph);
        if (plan.Node(nodeId) is not { } node || CompositeGraphNode.PortTypeFor(node, port, true).Length == 0)
            return evaluate_node_output(document, graph, nodeId, time);
        var result = EvaluateOwnedGraphBranch(document, graph, plan, nodeId, time, false, output: port);
        if (result == null && last_error.Length == 0) return Fail("The selected output did not produce a frame.");
        if (last_error.Length == 0) return result;
        if (result != null) ReleaseBuffer(result);
        return null;
    }
}
