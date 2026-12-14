using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

public partial class CompositeWorkspaceGraphEdits
{
    internal static CompositeGraph? CopySelection(CompositeGraph graph, IReadOnlyCollection<string> selection)
    {
        var chosen = new HashSet<string>(selection, StringComparer.Ordinal);
        var nodes = graph.nodes.OfType<CompositeGraphNode>().Where(node => chosen.Contains(node.id)).ToArray();
        if (nodes.Length == 0) return null;
        var clipboard = new CompositeGraph { output_node = chosen.Contains(graph.output_node) ? graph.output_node : "" };
        foreach (var node in nodes) clipboard.nodes.Add(node.Duplicate(true));
        foreach (var edge in graph.connections.OfType<CompositeGraphConnection>())
            if (chosen.Contains(edge.from_node) && chosen.Contains(edge.to_node)) clipboard.connections.Add(edge.Duplicate(true));
        foreach (var frame in graph.comments)
            if (frame.members.Length > 0 && frame.members.All(chosen.Contains)) clipboard.comments.Add((CompositeGraphComment)frame.Duplicate(true));
        return clipboard;
    }

    internal static string[] PasteSelection(CompositeGraph target, CompositeGraph clipboard, Vector2 offset)
    {
        var remap = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var stored in clipboard.nodes.OfType<CompositeGraphNode>())
        {
            var node = (CompositeGraphNode)stored.Duplicate(true);
            node.id = Guid.NewGuid().ToString("N");
            node.position += offset;
            remap.Add(stored.id, node.id);
            target.nodes.Add(node);
        }
        foreach (var stored in clipboard.connections.OfType<CompositeGraphConnection>())
        {
            if (!remap.TryGetValue(stored.from_node, out string? from) || !remap.TryGetValue(stored.to_node, out string? to)) continue;
            var edge = (CompositeGraphConnection)stored.Duplicate(true);
            edge.from_node = from;
            edge.to_node = to;
            target.connections.Add(edge);
        }
        if (target.output_node.Length == 0 && remap.TryGetValue(clipboard.output_node, out string? output))
            target.output_node = output;
        foreach (var stored in clipboard.comments)
        {
            var frame = (CompositeGraphComment)stored.Duplicate(true);
            frame.id = Guid.NewGuid().ToString("N");
            frame.position += offset;
            frame.members = frame.members.Where(remap.ContainsKey).Select(id => remap[id]).ToArray();
            target.comments.Add(frame);
        }
        return remap.Values.ToArray();
    }
}

public partial class CompositingWorkspace
{
    private readonly List<string> _graphSelection = new();
    private CompositeGraph? _graphClipboard;
    private int _graphPasteCount;
    private string[] GraphSelection() => _graphSelection.Count > 0 ? _graphSelection.ToArray() : new[] { selected_graph_node_id };

    public void _copy_graph_nodes()
    {
        if (_graph_by_id(Text(document, "active_graph_id")) is not CompositeGraph graph) return;
        var clipboard = CompositeWorkspaceGraphEdits.CopySelection(graph, SelectedComment(graph)?.members ?? GraphSelection());
        if (clipboard == null)
        {
            status.Text = "Select the graph nodes to copy.";
            return;
        }
        _graphClipboard?.Dispose();
        _graphClipboard = clipboard;
        _graphPasteCount = 0;
        status.Text = $"Copied {clipboard.nodes.Count} graph node{(clipboard.nodes.Count == 1 ? "" : "s")}";
    }

    public void _paste_graph_nodes()
    {
        if (_graphClipboard == null)
        {
            status.Text = "Copy graph nodes first.";
            return;
        }
        var before = Snapshot();
        var target = _graph_by_id(Text(document, "active_graph_id")) as CompositeGraph ?? (CompositeGraph)_graphs.create_graph(document, "");
        float offset = 44 * ++_graphPasteCount;
        InstallGraphNodes(target, _graphClipboard, new Vector2(offset, offset), "Paste compositing nodes", before);
    }

    private void InstallGraphNodes(CompositeGraph target, CompositeGraph copy, Vector2 offset, string description, Resource before)
    {
        var pasted = CompositeWorkspaceGraphEdits.PasteSelection(target, copy, offset);
        _graphSelection.Clear();
        _graphSelection.AddRange(pasted);
        _selectedCommentId = "";
        selected_graph_node_id = pasted[^1];
        _commit(description, before);
        _frame_graph_selection();
    }

    public void _save_graph_group()
    {
        if (_graph_by_id(Text(document, "active_graph_id")) is not CompositeGraph graph) return;
        var group = CompositeWorkspaceGraphEdits.CopySelection(graph, SelectedComment(graph)?.members ?? GraphSelection());
        if (group == null)
        {
            status.Text = "Select the nodes to save as a group.";
            return;
        }
        AddGroupBoundary(graph, group);
        RememberGroupLayers(group, document);
        var picker = GraphGroupPicker(true, "Save Selected Nodes as Group");
        picker.CurrentFile = "Node Group.tres";
        picker.TreeExiting += group.Dispose;
        picker.FileSelected += destination =>
        {
            group.name = System.IO.Path.GetFileNameWithoutExtension(destination);
            SaveGraphGroup(group, destination);
            picker.QueueFree();
        };
        picker.PopupCenteredRatio(.7f);
    }

    public void _load_graph_group(bool editSource)
    {
        var project = document;
        string graphId = Text(project, "active_graph_id");
        var picker = GraphGroupPicker(false, editSource ? "Open Group Source" : "Insert Node Group");
        picker.FileSelected += sourcePath =>
        {
            picker.QueueFree();
            if (project != document) return;
            using var resource = ResourceLoader.Load(sourcePath, "", ResourceLoader.CacheMode.Ignore);
            if (resource is not CompositeGraph loaded || loaded.nodes.Count == 0 ||
                loaded.nodes.Any(node => node is not CompositeGraphNode))
            {
                status.Text = "Choose a saved compositing node group.";
                return;
            }
            var errors = loaded.validate();
            if (errors.Length > 0)
            {
                status.Text = errors[0];
                return;
            }
            if (editSource)
            {
                OpenGroupDefinition(loaded, sourcePath);
            }
            else BindAndInsertGroup(project, graphId, loaded);
        };
        picker.PopupCenteredRatio(.7f);
    }

    public void _save_graph_group_source()
    {
        if (_graph_by_id(Text(document, "active_graph_id")) is not CompositeGraph graph) return;
        if (graph.group_source_path.Length > 0) SaveGraphGroup(graph, graph.group_source_path);
        else if (graph.group_owner_node.Length > 0) ApplyUniqueGroupDefinition(graph);
    }

    public void _make_graph_group_unique()
    {
        if (_graph_by_id(Text(document, "active_graph_id")) is not CompositeGraph graph ||
            graph.group_source_path.Length == 0) return;
        var before = Snapshot();
        graph.group_source_path = "";
        _commit("Make node group unique", before);
    }

    public void _revert_graph_group_settings()
    {
        if (_graph_by_id(Text(document, "active_graph_id")) is not CompositeGraph graph ||
            graph.group_source_path.Length == 0) return;
        using var resource = ResourceLoader.Load(graph.group_source_path, "", ResourceLoader.CacheMode.Ignore);
        if (resource is not CompositeGraph source)
        {
            status.Text = "The node group source could not be opened.";
            return;
        }
        var ids = SelectedComment(graph)?.members ?? GraphSelection();
        var original = source.nodes.OfType<CompositeGraphNode>().ToLookup(node => node.id);
        var matches = graph.nodes.OfType<CompositeGraphNode>()
            .Where(node => ids.Contains(node.id))
            .Select(node => (Local: node, Saved: original[node.id].FirstOrDefault(saved => saved.kind == node.kind)))
            .Where(pair => pair.Saved != null).ToArray();
        if (matches.Length == 0)
        {
            status.Text = "Select nodes that have saved group settings.";
            return;
        }
        var before = Snapshot();
        foreach (var (local, saved) in matches)
        {
            local.settings = saved!.settings.Duplicate(true);
            local.parameter_tracks = saved.parameter_tracks.Duplicate(true);
            local.exposed = saved.exposed;
        }
        _commit("Restore saved group settings", before);
        status.Text = "Restored settings from the group source.";
    }

    internal bool CanSaveGraphGroupSource() =>
        _graph_by_id(Text(document, "active_graph_id")) is CompositeGraph { group_source_path.Length: > 0 };

    internal bool CanApplyUniqueGroup() =>
        _graph_by_id(Text(document, "active_graph_id")) is CompositeGraph { group_owner_node.Length: > 0 };

    private FileDialog GraphGroupPicker(bool save, string title)
    {
        var picker = new FileDialog
        {
            Title = title, Access = FileDialog.AccessEnum.Resources,
            FileMode = save ? FileDialog.FileModeEnum.SaveFile : FileDialog.FileModeEnum.OpenFile
        };
        picker.AddFilter("*.tres", "Compositing Node Group");
        AddChild(picker);
        picker.Canceled += picker.QueueFree;
        return picker;
    }

    private void SaveGraphGroup(CompositeGraph graph, string destination)
    {
        string[] errors = graph.validate();
        if (graph.nodes.Count == 0 || errors.Length > 0)
        {
            status.Text = errors.Length > 0 ? errors[0] : "Add nodes before saving the group.";
            return;
        }
        using var stored = GroupDefinitionCopy(graph);
        RememberGroupLayers(stored, document);
        stored.ResourceName = stored.name;
        var error = ResourceSaver.Save(stored, destination);
        status.Text = error == Error.Ok ? "Saved node group · " + destination : "Could not save node group · " + error;
    }

    private static string[] GroupLayerIds(CompositeGraph group, bool includePreview = true) =>
        group.nodes.OfType<CompositeGraphNode>()
            .Where(node => includePreview || node.kind != CompositeLinkedGroup.Input)
            .SelectMany(node => CompositeCgiShot.LayerReferenceKeys.Select(key =>
                node.settings.GetValueOrDefault(key, "").AsString()))
            .Where(id => id.Length > 0).Distinct(StringComparer.Ordinal).ToArray();

    private void RememberGroupLayers(CompositeGraph group, Resource project)
    {
        foreach (string id in GroupLayerIds(group))
            if (_documents.layer_resource(project, id) is { } layer)
                group.group_layer_names[id] = Text(layer, "name");
    }

    private void BindAndInsertGroup(Resource project, string graphId, CompositeGraph loaded)
    {
        string[] missing = GroupLayerIds(loaded).Where(id => _documents.layer_resource(project, id) == null).ToArray();
        if (missing.Length == 0)
        {
            InsertGraphGroup(graphId, loaded);
            return;
        }
        using var projectLayers = project.Get("layers").AsGodotArray();
        var layers = projectLayers.Select(item => item.As<Resource>()).OfType<Resource>().ToArray();
        var group = (CompositeGraph)loaded.Duplicate(true);
        var dialog = new ConfirmationDialog
        {
            Title = "Connect Group Sources", OkButtonText = "Insert group",
        };
        AddChild(dialog);
        var scroll = new ScrollContainer { CustomMinimumSize = new Vector2(500, 180) };
        var rows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        dialog.AddChild(scroll);
        scroll.AddChild(rows);
        var choices = new Dictionary<string, OptionButton>(StringComparer.Ordinal);
        foreach (string id in missing)
        {
            string name = loaded.group_layer_names.TryGetValue(id, out string? found) ? found : "Missing layer";
            var row = new HBoxContainer();
            rows.AddChild(row);
            row.AddChild(new Label { Text = name, SizeFlagsHorizontal = SizeFlags.ExpandFill });
            var pick = new OptionButton { CustomMinimumSize = new Vector2(185, 0), FitToLongestItem = false };
            row.AddChild(pick);
            choices[id] = pick;
            pick.AddItem("Connect later");
            pick.SetItemMetadata(0, "");
            foreach (var layer in layers)
            {
                pick.AddItem(Text(layer, "name"));
                pick.SetItemMetadata(pick.ItemCount - 1, Text(layer, "id"));
            }
        }
        dialog.Canceled += dialog.QueueFree;
        dialog.TreeExiting += group.Dispose;
        dialog.Confirmed += () =>
        {
            if (project == document)
            {
                foreach (var node in group.nodes.OfType<CompositeGraphNode>())
                foreach (string key in CompositeCgiShot.LayerReferenceKeys)
                {
                    string id = node.settings.GetValueOrDefault(key, "").AsString();
                    if (!choices.TryGetValue(id, out var pick)) continue;
                    string replacement = pick.GetItemMetadata(pick.Selected).AsString();
                    if (replacement.Length > 0 && _documents.layer_resource(project, replacement) != null)
                        node.settings[key] = replacement;
                }
                InsertGraphGroup(graphId, group);
            }
            dialog.QueueFree();
        };
        dialog.PopupCentered();
    }

    private void InsertGraphGroup(string graphId, CompositeGraph group)
    {
        var before = Snapshot();
        var target = _graph_by_id(graphId) as CompositeGraph;
        if (target == null)
        {
            target = new CompositeGraph { name = group.name };
            AddGroupGraph(target);
        }
        else document.Set("active_graph_id", target.id);
        Vector2 viewCenter = (graph_edit.ScrollOffset + graph_edit.Size / 2) / graph_edit.Zoom;
        Vector2 origin = group.nodes.OfType<CompositeGraphNode>().Select(node => node.position)
            .Aggregate((a, b) => new Vector2(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y)));
        InstallGraphNodes(target, group, viewCenter - origin, "Insert node group", before);
        status.Text = "Inserted group · " + group.name;
    }

    private void AddGroupGraph(CompositeGraph graph)
    {
        using var graphs = document.Get("graphs").AsGodotArray();
        graphs.Add(graph);
        document.Set("graphs", graphs);
        document.Set("active_graph_id", graph.id);
    }

    private static void AddGroupBoundary(CompositeGraph original, CompositeGraph group)
    {
        var nodes = group.nodes.OfType<CompositeGraphNode>().ToArray();
        var members = nodes.Select(node => node.id).ToHashSet(StringComparer.Ordinal);
        var wires = original.connections.OfType<CompositeGraphConnection>().ToArray();
        float left = nodes.Min(node => node.position.X) - 220;
        float right = nodes.Max(node => node.position.X) + 220;
        float top = nodes.Min(node => node.position.Y);
        int inputRow = 0, outputRow = 0;
        var incoming = wires.Where(wire => members.Contains(wire.to_node) && !members.Contains(wire.from_node))
            .GroupBy(wire => (wire.from_node, wire.from_port));
        foreach (var bundle in incoming)
        {
            if (original.node(bundle.Key.from_node) is not CompositeGraphNode source) continue;
            string type = CompositeGraphNode.PortTypeFor(source, bundle.Key.from_port, true);
            if (!CompositeLinkedGroup.Types.Contains(type)) continue;
            var input = CompositeLinkedGroup.Boundary(CompositeLinkedGroup.Input, type,
                WiredOutputLabel(source, bundle.Key.from_port), new Vector2(left, top + inputRow++ * 120));
            group.nodes.Add(input);
            foreach (var wire in bundle)
                group.connections.Add(new CompositeGraphConnection
                {
                    from_node = input.id, from_port = "image", to_node = wire.to_node, to_port = wire.to_port
                });
        }

        var outgoing = wires.Where(wire => members.Contains(wire.from_node) && !members.Contains(wire.to_node))
            .Select(wire => (wire.from_node, wire.from_port)).Distinct();
        foreach (var (id, port) in outgoing)
        {
            if (group.node(id) is not CompositeGraphNode exit) continue;
            string type = CompositeGraphNode.PortTypeFor(exit, port, true);
            if (!CompositeLinkedGroup.Types.Contains(type)) continue;
            var output = CompositeLinkedGroup.Boundary(CompositeLinkedGroup.Output, type,
                WiredOutputLabel(exit, port), new Vector2(right, top + outputRow++ * 120));
            group.nodes.Add(output);
            group.connections.Add(new CompositeGraphConnection
            {
                from_node = exit.id, from_port = port, to_node = output.id, to_port = "image"
            });
        }

        static string WiredOutputLabel(CompositeGraphNode node, string port)
        {
            if (node.kind == CompositeLinkedGroup.Input) return CompositeLinkedGroup.BoundaryName(node);
            if (node.kind == CompositeLinkedGroup.Kind)
            {
                var published = System.Array.Find(CompositeLinkedGroup.InstancePorts(node, true), item => item.Id == port);
                if (published.Name != null) return published.Name;
            }
            return node.kind + " / " + port;
        }
    }
}
