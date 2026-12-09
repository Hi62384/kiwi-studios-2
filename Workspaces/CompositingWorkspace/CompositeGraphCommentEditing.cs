using Godot;
using System;
using System.Linq;

public partial class CompositingWorkspace
{
    private string _selectedCommentId = "";

    private CompositeGraphComment? SelectedComment(CompositeGraph? graph) => graph?.comments.FirstOrDefault(frame => frame.id == _selectedCommentId);

    public void _add_graph_comment()
    {
        var before = Snapshot();
        var graph = _graph_by_id(Text(document, "active_graph_id")) as CompositeGraph ?? (CompositeGraph)_graphs.create_graph(document, "");
        var selected = graph.nodes.OfType<CompositeGraphNode>().Where(node => _graphSelection.Contains(node.id) || node.id == selected_graph_node_id).ToArray();
        string[] members = selected.Select(node => node.id).ToArray();
        foreach (var frame in graph.comments) frame.members = frame.members.Except(members, StringComparer.Ordinal).ToArray();
        var position = selected.Length > 0
            ? new Vector2(selected.Min(node => node.position.X), selected.Min(node => node.position.Y)) - new Vector2(28, 58)
            : (graph_edit.ScrollOffset + graph_edit.Size / 2) / graph_edit.Zoom - new Vector2(145, 55);
        var comment = new CompositeGraphComment { position = position, members = members };
        graph.comments.Add(comment);
        _selectedCommentId = comment.id;
        _graphSelection.Clear();
        selected_graph_node_id = "";
        CommitGraphChange("Add graph comment frame", before);
    }

    private bool BuildCommentInspector()
    {
        if (_graph_by_id(Text(document, "active_graph_id")) is not CompositeGraph graph || SelectedComment(graph) is not { } comment) return false;
        inspector.AddChild(new Label { Text = "Comment Frame" });
        var title = new LineEdit { Name = "CommentTitle", Text = comment.title, PlaceholderText = "Comment" };
        inspector.AddChild(title);
        title.TextSubmitted += value =>
        {
            string label = value.Trim();
            if (label.Length == 0 || label == comment.title) return;
            var before = Snapshot();
            comment.title = label;
            CommitGraphChange("Rename graph comment", before);
        };
        var tint = new ColorPickerButton { Name = "CommentTint", Color = comment.tint, EditAlpha = false };
        inspector.AddChild(tint);
        tint.PopupClosed += () =>
        {
            if (tint.Color == comment.tint) return;
            var before = Snapshot();
            comment.tint = tint.Color;
            CommitGraphChange("Change graph comment color", before);
        };
        var remove = new Button { Text = "Delete Frame", TooltipText = "Keep the enclosed nodes and connections" };
        inspector.AddChild(remove);
        remove.Pressed += _delete_graph_node;
        return true;
    }
}
