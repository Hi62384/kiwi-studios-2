using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class CompositeWorkspaceLayout : RefCounted
{
    private static T Widget<T>(Control workspace, string property) where T : GodotObject => (T)workspace.Get(property).AsGodotObject();
    public Settings build(Control workspace)
    {
        var root = new VBoxContainer(); root.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect); root.AddThemeConstantOverride("separation", 6); workspace.AddChild(root);
        var header = new HBoxContainer(); root.AddChild(header);
        var toolsScroll = new ScrollContainer { CustomMinimumSize = new Vector2(0, 36), HorizontalScrollMode = ScrollContainer.ScrollMode.Auto, VerticalScrollMode = ScrollContainer.ScrollMode.Disabled }; root.AddChild(toolsScroll);
        var tools = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; toolsScroll.AddChild(tools);
        var split = new HSplitContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill }; root.AddChild(split);
        var left = new VBoxContainer { CustomMinimumSize = new Vector2(210, 0) }; split.AddChild(left); left.AddChild(new Label { Text = "LAYERS" });
        var tree = Widget<Tree>(workspace, "layer_tree"); tree.SizeFlagsVertical = Control.SizeFlags.ExpandFill; tree.SelectMode = Tree.SelectModeEnum.Multi; left.AddChild(tree);
        tree.ItemSelected += () => workspace.Call("_layer_selected"); tree.MultiSelected += (_, _, selected) => { if (selected) workspace.Call("_layer_selected"); };
        var center = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; split.AddChild(center);
        var viewer = new Control
        {
            Name = "CompositePreviewBounds", SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(320, 180),
            ClipContents = true, MouseFilter = Control.MouseFilterEnum.Stop
        };
        center.AddChild(viewer);
        var image = Widget<TextureRect>(workspace, "image_view");
        image.ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize;
        image.StretchMode = TextureRect.StretchModeEnum.Scale;
        image.MouseFilter = Control.MouseFilterEnum.Ignore;
        viewer.AddChild(image);
        var previewControls = new HBoxContainer();
        center.AddChild(previewControls);
        if (workspace is CompositingWorkspace compositor)
        {
            compositor.AddGraphPicker(center);
            compositor.InstallAssetDropTarget(viewer);
            compositor.InstallAssetDropTarget(tree);
        }
        var graph = Widget<GraphEdit>(workspace, "graph_edit"); graph.Visible = false; graph.SizeFlagsVertical = Control.SizeFlags.ExpandFill; graph.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill; graph.ShowGrid = true;
        graph.Connect(GraphEdit.SignalName.ConnectionRequest, new Callable(workspace, "_graph_connect_request")); graph.Connect(GraphEdit.SignalName.DisconnectionRequest, new Callable(workspace, "_graph_disconnect_request"));
        graph.Connect(GraphEdit.SignalName.NodeSelected, new Callable(workspace, "_graph_node_selected")); graph.Connect(GraphEdit.SignalName.NodeDeselected, new Callable(workspace, "_graph_node_deselected"));
        graph.CopyNodesRequest += () => workspace.Call("_copy_graph_nodes");
        graph.PasteNodesRequest += () => workspace.Call("_paste_graph_nodes");
        graph.DuplicateNodesRequest += () => workspace.Call("_duplicate_graph_node");
        graph.DeleteNodesRequest += _ => workspace.Call("_delete_graph_node");
        if (workspace is CompositingWorkspace library) library.InstallNodeLibrary(graph);
        graph.BeginNodeMove += () => workspace.Set("_graph_move_before", CompositeWorkspaceHistory.Capture(workspace.Get("document").As<Resource>())); graph.EndNodeMove += () => workspace.Call("_graph_nodes_moved"); center.AddChild(graph);
        var slider = Widget<HSlider>(workspace, "time_slider"); slider.MinValue = 0; center.AddChild(slider); slider.ValueChanged += value => workspace.Call("_time_changed", value);
        if (workspace is CompositingWorkspace keyed) keyed.AddKeyframeStrip(center);
        var inspectorScroll = new ScrollContainer { CustomMinimumSize = new Vector2(250, 0) }; split.AddChild(inspectorScroll); inspectorScroll.AddChild(Widget<VBoxContainer>(workspace, "inspector"));
        var status = Widget<Label>(workspace, "status"); status.Text = "Ready"; status.MouseFilter = Control.MouseFilterEnum.Pass; root.AddChild(status);
        return new Settings { ["header"] = header, ["tools"] = tools, ["preview_controls"] = previewControls };
    }
}
