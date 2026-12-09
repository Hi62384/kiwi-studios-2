using Godot;
using System;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

public partial class CompositingWorkspace
{
    private readonly record struct LibraryWire(string Node, string Port, string Type, bool FromOutput);
    private PopupPanel? _nodeLibrary;

    internal static readonly string[] NodeLibraryKinds = new[]
    {
        "Image Source", CompositeImageSequence.Kind, "Layer Source", "Solid Color",
        CompositeLinkedGroup.Input, CompositeLinkedGroup.Output, CompositeLinkedGroup.Kind, "Output",
        "Over", "Merge", "Mask", "Blur", "Glow", "Grain", "Vignette", "Chromatic Aberration", "Light Wrap",
        "Motion Blur", "Spatial Denoise", "Temporal Denoise", CompositingEvaluator.RetimeNode, CompositingEvaluator.FrameDelayNode,
        "Frame Blend", "Temporal Smooth", "Echo Trails", "Frame Difference", "Deflicker", "Deblock", "Frame Repair",
        "Sharpen", "Stuck Pixels", "Rolling Shutter", "Lens Correction", "Chroma Key", "Luma Key",
        "Color Grade", "Color Match", "Color LUT", "Alpha Extract", "Roto Matte", "Temporal Matte", "Clean Plate", "Patch Repair",
        "Depth Map", "Depth Range Matte", "Reference Plane Depth", "Scene Depth", "Occlusion Proxy Depth", "Scene Normals", "Scene Specular",
        "Scene Emission", "Scene Volumetrics", "Scene Object IDs", "Scene Material IDs", "Object Matte", "Scene Motion",
        "Normal Matte", "Scene Shadows", "Scene Reflections", "Depth Compare", "Depth of Field"
    }.Concat(CompositeChannelNodes.Names).Concat(CompositePatternNodes.Names).Concat(CompositeDepthNodes.Names)
        .Concat(CompositeMatteNodes.Names).Concat(CompositeSurfaceNodes.Names).Concat(CompositeWarpNodes.Names)
        .Concat(CompositeValueNodes.Names).Concat(new[] { CompositeRgbNodes.Extract, CompositeRgbNodes.Combine,
            CompositeAlphaNodes.Premultiply, CompositeAlphaNodes.Unpremultiply })
        .Distinct(StringComparer.Ordinal).ToArray();

    private static string LibrarySection(string kind)
    {
        if (CompositeValueNodes.Names.Contains(kind)) return "Values and Logic";
        if (CompositeDepthNodes.Contains(kind)) return "Depth and Passes";
        if (CompositeSurfaceNodes.Contains(kind)) return "Merge and Lighting";
        if (CompositeMatteNodes.Contains(kind)) return "Keys and Mattes";
        if (CompositeChannelNodes.Contains(kind) || CompositeRgbNodes.Handles(kind) || CompositeAlphaNodes.Handles(kind)) return "Channels";
        if (CompositePatternNodes.Contains(kind)) return "Sources";
        if (CompositeWarpNodes.SupportsMask(kind)) return "Transform and Warp";
        if (kind.StartsWith("Scene ", StringComparison.Ordinal)) return "Depth and Passes";
        return kind switch
        {
            "Image Source" or "Layer Source" or "Solid Color" or CompositeImageSequence.Kind => "Sources",
            CompositeLinkedGroup.Input or CompositeLinkedGroup.Output or CompositeLinkedGroup.Kind or "Output" => "Groups and Output",
            "Over" or "Merge" or "Light Wrap" => "Merge and Lighting",
            "Mask" or "Chroma Key" or "Luma Key" or "Alpha Extract" or "Roto Matte" or "Normal Matte"
                or "Object Matte" or "Temporal Matte" => "Keys and Mattes",
            "Depth Map" or "Depth Compare" or "Depth Range Matte" or "Reference Plane Depth" or "Depth of Field" => "Depth and Passes",
            "Color Grade" or "Color Match" or "Color LUT" => "Color",
            CompositingEvaluator.RetimeNode or CompositingEvaluator.FrameDelayNode or "Motion Blur" or "Frame Blend"
                or "Temporal Smooth" or "Echo Trails" or "Frame Difference" => "Time and Motion",
            "Clean Plate" or "Patch Repair" or "Frame Repair" or "Deblock" or "Deflicker" or "Stuck Pixels"
                or "Spatial Denoise" or "Temporal Denoise" or "Sharpen" => "Repair and Restoration",
            "Rolling Shutter" or "Lens Correction" => "Transform and Warp",
            _ => "Image Effects"
        };
    }

    public void open_composite_node_library() => BrowseCompositeNodes(graph_edit.Size * .5f);

    internal void InstallNodeLibrary(GraphEdit graph)
    {
        graph.PopupRequest += at => BrowseCompositeNodes(at);
        graph.ConnectionToEmpty += (node, port, at) => OpenFromPort(node, (int)port, at, true);
        graph.ConnectionFromEmpty += (node, port, at) => OpenFromPort(node, (int)port, at, false);
        graph.GuiInput += input =>
        {
            if (input is not InputEventKey { Pressed: true, Echo: false, Keycode: Key.Space, CtrlPressed: false, AltPressed: false }) return;
            graph.AcceptEvent();
            BrowseCompositeNodes(graph.GetLocalMousePosition());
        };
    }

    private void OpenFromPort(StringName node, int index, Vector2 at, bool fromOutput)
    {
        if (graph_edit.GetNodeOrNull<GraphNode>(new NodePath(node.ToString())) is not { } visual ||
            _graph_by_id(Text(document, "active_graph_id")) is not CompositeGraph graph) return;
        string id = visual.GetMeta("composite_id", "").AsString();
        if (graph.node(id) is not { } model) return;
        using var ports = visual.GetMeta(fromOutput ? "output_ports" : "input_ports").AsGodotDictionary();
        foreach (var entry in ports)
        {
            if (entry.Value.AsInt32() != index) continue;
            string port = entry.Key.AsString();
            string type = CompositeGraphNode.PortTypeFor(model, port, fromOutput);
            if (type.Length > 0) BrowseCompositeNodes(at, new LibraryWire(id, port, type, fromOutput));
            return;
        }
    }

    private string? CompatiblePort(string kind, LibraryWire wire)
    {
        if (kind == CompositeLinkedGroup.Kind) return null;
        var ports = wire.FromOutput ? _graphView.inputs(kind) : _graphView.outputs(kind);
        return ports.FirstOrDefault(port => CompositeGraphNode.PortType(kind, port) == wire.Type);
    }

    private void BrowseCompositeNodes(Vector2 local, LibraryWire? wire = null)
    {
        if (!graph_edit.Visible || mode != 1) return;
        _nodeLibrary?.Hide();
        var owner = document;
        string graphId = Text(owner, "active_graph_id");
        var placement = (local + graph_edit.ScrollOffset) / graph_edit.Zoom;
        var popup = new PopupPanel { Name = "CompositeNodeLibrary" };
        _nodeLibrary = popup;
        AddChild(popup);
        var margin = new MarginContainer();
        foreach (string edge in new[] { "left", "right", "top", "bottom" })
            margin.AddThemeConstantOverride("margin_" + edge, 12);
        popup.AddChild(margin);
        margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var panel = new VBoxContainer();
        margin.AddChild(panel);
        var search = new LineEdit { PlaceholderText = wire == null ? "Find a node…" : $"Find a {wire.Value.Type} node…" };
        panel.AddChild(search);
        var list = new ItemList { SizeFlagsVertical = SizeFlags.ExpandFill };
        panel.AddChild(list);
        var empty = new Label { Text = "No matching nodes", HorizontalAlignment = HorizontalAlignment.Center };
        panel.AddChild(empty);
        var choose = new Button { Text = wire == null ? "Add Node" : "Add and Connect" };
        panel.AddChild(choose);
        var categories = NodeLibraryKinds
            .Where(kind => wire == null || CompatiblePort(kind, wire.Value) != null)
            .GroupBy(LibrarySection).ToArray();

        void Refresh()
        {
            list.Clear();
            string query = search.Text.Trim();
            int first = -1;
            foreach (var category in categories)
            {
                bool heading = false;
                foreach (string kind in category.OrderBy(value => value, StringComparer.OrdinalIgnoreCase))
                {
                    if (!kind.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                        !category.Key.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!heading)
                    {
                        int title = list.AddItem(category.Key, selectable: false);
                        list.SetItemCustomFgColor(title, new Color("83adbf"));
                        heading = true;
                    }
                    string unavailable = CompositeSceneRenderHost.NodePass(kind) is { } pass
                        ? CompositeSceneRenderHost.PassUnavailable(pass) : "";
                    int row = list.AddItem(kind, selectable: unavailable.Length == 0);
                    list.SetItemMetadata(row, kind);
                    if (unavailable.Length > 0) list.SetItemTooltip(row, unavailable);
                    else if (first < 0) first = row;
                }
            }
            empty.Visible = list.ItemCount == 0;
            choose.Disabled = first < 0;
            if (first >= 0) list.Select(first);
        }

        void Choose()
        {
            var rows = list.GetSelectedItems();
            if (rows.Length == 0) return;
            string kind = list.GetItemMetadata(rows[0]).AsString();
            popup.Hide();
            if (document != owner || Text(owner, "active_graph_id") != graphId || mode != 1) return;
            if (wire == null && kind == CompositeLinkedGroup.Kind) InsertLinkedGroup();
            else AddLibraryNode(kind, placement, wire);
        }

        search.TextChanged += _ => Refresh();
        search.TextSubmitted += _ => Choose();
        search.GuiInput += input =>
        {
            if (input is not InputEventKey { Pressed: true, Keycode: Key.Down } || !list.IsAnythingSelected()) return;
            search.AcceptEvent();
            list.GrabFocus();
        };
        list.ItemActivated += _ => Choose();
        choose.Pressed += Choose;
        popup.PopupHide += () =>
        {
            if (_nodeLibrary == popup) _nodeLibrary = null;
            popup.QueueFree();
        };
        Refresh();
        popup.PopupCentered(new Vector2I(355, 475));
        search.GrabFocus();
    }

    private void AddLibraryNode(string kind, Vector2 placement, LibraryWire? wire)
    {
        var graph = _graph_by_id(Text(document, "active_graph_id"));
        string? port = wire is { } origin ? CompatiblePort(kind, origin) : null;
        if (wire is { } connected && (graph == null || port == null ||
            _graphs.find_graph(document, Text(graph, "id")) is not CompositeGraph native || native.node(connected.Node) == null)) return;
        var before = Snapshot();
        graph ??= _graphs.create_graph(document, "");
        var oldOutput = graph.Get("output_node");
        using var creation = _graphs.add_node(graph, kind, selected_id);
        string id = creation["selected_id"].AsString();
        if (graph is CompositeGraph target && target.node(id) is { } added)
        {
            added.Set("position", placement);
            if (wire is { } from && port != null)
            {
                using var result = from.FromOutput
                    ? _graphs.connect_nodes(graph, from.Node, from.Port, id, port)
                    : _graphs.connect_nodes(graph, id, port, from.Node, from.Port);
                if (!result["changed"].AsBool())
                {
                    using var nodes = graph.Get("nodes").AsGodotArray();
                    nodes.Remove(added);
                    graph.Set("nodes", nodes);
                    graph.Set("output_node", oldOutput);
                    before.Dispose();
                    status.Text = result["message"].AsString();
                    return;
                }
                creation["message"] = "Add and connect " + kind;
            }
        }
        ApplyGraph(creation, before, true);
    }
}
