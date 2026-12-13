using System.Linq;
using Godot;
using System;
using Settings = Godot.Collections.Dictionary;

public partial class CompositeWorkspaceToolbar : RefCounted
{
    private static T Widget<T>(Control workspace, string property) where T : GodotObject => (T)workspace.Get(property).AsGodotObject();
    public Settings build(Control workspace, HBoxContainer header, HBoxContainer tools)
    {
        Button Button(Node parent, string text, string method, string hint = "", params Variant[] arguments)
        {
            var button = new Button { Text = text, TooltipText = hint, CustomMinimumSize = new Vector2(0, 28) }; parent.AddChild(button);
            button.Pressed += () => workspace.Call(method, arguments); return button;
        }
        var document = workspace.Get("document").As<Resource>();
        if (workspace is CompositingWorkspace compositorCommands) compositorCommands.AddCompositionMenu(header);
        var title = Widget<LineEdit>(workspace, "title_edit"); title.CustomMinimumSize = new Vector2(170, 0); title.PlaceholderText = "Composition name"; title.Text = document.Get("title").AsString(); header.AddChild(title); title.TextSubmitted += value => workspace.Call("_rename_document", value);
        Button(header, "Save", "save", "Save composition"); Button(header, "Save As", "save_as", "Save to a new project resource"); Button(header, "Undo", "undo"); Button(header, "Redo", "redo");
        var presets = new MenuButton { Text = "Composition Presets" };
        header.AddChild(presets);
        presets.GetPopup().AddItem("Create from preset…", 0);
        presets.GetPopup().AddItem("Save composition as preset…", 1);
        presets.GetPopup().IdPressed += id => workspace.Call(id == 0 ? "_show_composition_presets" : "_save_composition_preset");
        Button(header, "Layers", "_set_mode", "", 0); Button(header, "Nodes", "_set_mode", "", 1); Button(header, "▶", "_toggle_play", "Play/pause composition preview");
        Button(header, "Scopes", "_toggle_scopes", "Inspect the RGB histogram and luminance waveform");
        Button(header, "Compare", "_toggle_comparison", "Capture an A reference and compare it with the live B preview");
        AddOutputMenu(workspace, header);
        Button(tools, "Missing Sources", "_show_missing_sources", "Find and relink missing composition files");
        if (workspace is CompositingWorkspace)
        {
            var capabilities = new Button { Text = "Media Capabilities", TooltipText = "Check installed video and optional local vision backends without loading any model." };
            tools.AddChild(capabilities);
            capabilities.Pressed += () => CompositeMediaCapabilities.Show(workspace);
        }
        var time = Widget<SpinBox>(workspace, "time_spin"); time.MinValue = 0; time.MaxValue = document.Get("duration").AsDouble(); time.Step = 1 / document.Get("frame_rate").AsDouble(); time.Suffix = " s"; time.CustomMinimumSize = new Vector2(105, 0); header.AddChild(time); time.ValueChanged += value => workspace.Call("_time_changed", value);
        var resolution = Widget<Label>(workspace, "resolution_label"); resolution.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill; resolution.HorizontalAlignment = HorizontalAlignment.Right; header.AddChild(resolution);
        var layers = new Godot.Collections.Array<Control>(); var graphs = new Godot.Collections.Array<Control>(); var nodes = new Godot.Collections.Array<Button>();
        void Layer(string text, string method, string hint = "", params Variant[] args) => layers.Add(Button(tools, text, method, hint, args));
        Layer("＋ Image", "choose_image", "Add a non-destructive image layer"); Layer("＋ Video", "choose_video", "Add a seekable video-footage layer");
        Layer("＋ Text", "_add_layer", "Add an editable text overlay", 5);
        layers[^1].SetMeta("composition_only", true);
        Layer("＋ Shape", "_add_layer", "Add a vector-like procedural shape", 6);
        layers[^1].SetMeta("composition_only", true);
        Layer("＋ Solid", "_add_layer", "Add a solid color layer", 1);
        layers[^1].SetMeta("composition_only", true);
        Layer("＋ Gradient", "_add_layer", "Add an editable two-color gradient", (int)CompositeLayer.Kind.Gradient);
        layers[^1].SetMeta("composition_only", true);
        Layer("＋ Adjustment", "_add_layer", "Add an adjustment layer", 8);
        Layer("＋ Roto", "_add_layer", "Add an animated Bézier matte", 7);
        Layer("＋ Scene Render", "_add_layer", "Composite a saved Kiwi scene or baked render pass", 3);
        layers[^1].SetMeta("composition_only", true);
        Layer("＋ VFX", "_add_layer", "Add an editable VFX render layer", (int)CompositeLayer.Kind.Vfx);
        layers[^1].SetMeta("composition_only", true);
        Layer("＋ Composition", "_add_layer", "Link another editable composition", (int)CompositeLayer.Kind.LinkedComposition);
        layers[^1].SetMeta("composition_only", true);
        Layer("Group", "_group_layers", "Group selected layers"); Layer("Ungroup", "_ungroup_layer", "Ungroup the selected group"); Layer("Duplicate", "_duplicate_layer", "Duplicate selected layer");
        Layer("Copy", "_copy_layer", "Copy selected layer"); Layer("Paste", "_paste_layer", "Paste copied layer"); Layer("↑", "_move_layer", "Move layer up", 1); Layer("↓", "_move_layer", "Move layer down", -1);
        Layer("Solo", "_toggle_solo", "Solo the selected layer"); Layer("Layer Graph", "_open_layer_graph", "Open or create a node graph that processes this layer"); Layer("Delete", "_delete_layer", "Remove selected layer"); Layer("Refresh", "_render", "Render the current composition");
        graphs.Add(Button(tools, "＋ Node…", "open_composite_node_library", "Browse nodes by category. Press Space over the graph."));
        var search = Widget<LineEdit>(workspace, "graph_search"); search.PlaceholderText = "Quick node search…"; search.CustomMinimumSize = new Vector2(145, 28); search.Visible = false; tools.AddChild(search); search.TextChanged += value => workspace.Call("_filter_graph_nodes", value);
        graphs.Add(Button(tools, "New Graph", "_new_graph", "Graph node workflow; connect compatible ports"));
        graphs.Add(Button(tools, "Graph Presets…", "_choose_graph_preset", "Create a wired graph from existing layers"));
        if (workspace is CompositingWorkspace groupEditor)
        {
            var groups = new MenuButton { Text = "Groups", TooltipText = "Save or reuse an editable network of nodes" };
            var menu = groups.GetPopup();
            menu.AddItem("Save selected nodes as group…", 0);
            menu.AddItem("Insert editable nodes…", 1);
            menu.AddItem("Insert linked group…", 7);
            menu.AddItem("Open group source for editing…", 2);
            menu.AddSeparator();
            menu.AddItem("Save group source", 3);
            menu.AddItem("Make unique", 4);
            menu.AddItem("Restore selected node settings", 5);
            menu.AddItem("Apply to unique group", 6);
            menu.AboutToPopup += () =>
            {
                bool hasSource = groupEditor.CanSaveGraphGroupSource();
                menu.SetItemDisabled(menu.GetItemIndex(3), !hasSource);
                menu.SetItemDisabled(menu.GetItemIndex(4), !hasSource);
                menu.SetItemDisabled(menu.GetItemIndex(5), !hasSource);
                menu.SetItemDisabled(menu.GetItemIndex(6), !groupEditor.CanApplyUniqueGroup());
            };
            menu.IdPressed += id =>
            {
                switch (id)
                {
                    case 0: groupEditor._save_graph_group(); break;
                    case 1: groupEditor._load_graph_group(false); break;
                    case 2: groupEditor._load_graph_group(true); break;
                    case 3: groupEditor._save_graph_group_source(); break;
                    case 4: groupEditor._make_graph_group_unique(); break;
                    case 5: groupEditor._revert_graph_group_settings(); break;
                    case 6: groupEditor._save_graph_group_source(); break;
                    case 7: groupEditor.InsertLinkedGroup(); break;
                }
            };
            tools.AddChild(groups);
            graphs.Add(groups);
        }
        graphs.Add(Button(tools, "Arrange", "_arrange_graph_nodes", "Arrange connected nodes from sources to outputs"));
        graphs.Add(Button(tools, "Frame", "_frame_graph_selection", "Frame selected nodes or fit the graph"));
        graphs.Add(Button(tools, "Copy Nodes", "_copy_graph_nodes", "Copy selected nodes and the connections between them"));
        graphs.Add(Button(tools, "Paste Nodes", "_paste_graph_nodes", "Paste nodes with fresh IDs and reconnect them"));
        graphs.Add(Button(tools, "Comment Frame", "_add_graph_comment", "Label or organize a group of nodes"));
        foreach (string kind in CompositingWorkspace.NodeLibraryKinds)
        {
            var button = Button(tools, kind, "_add_graph_node", "Graph node workflow; connect compatible ports", kind);
            if (CompositeSceneRenderHost.NodePass(kind) is { } pass && CompositeSceneRenderHost.PassUnavailable(pass) is { Length: > 0 } reason)
            {
                button.Disabled = true;
                button.TooltipText = reason;
            }
            nodes.Add(button);
        }
        graphs.Add(Button(tools, "Duplicate Node", "_duplicate_graph_node", "Graph node workflow; connect compatible ports")); graphs.Add(Button(tools, "Delete Node", "_delete_graph_node", "Graph node workflow; connect compatible ports"));
        var cancelRender = Button(header, "Stop render", "cancel_media_export", "Cancel the current media render");
        cancelRender.Hide();
        if (workspace is CompositingWorkspace compositor)
        {
            compositor.media_exporter.progress += _ => cancelRender.Show();
            compositor.media_exporter.completed += _ => cancelRender.Hide();
        }
        FileDialog FilePicker(FileDialog.FileModeEnum mode, FileDialog.AccessEnum access, string filter, string description, string callback)
        {
            var dialog = new FileDialog { FileMode = mode, Access = access }; dialog.AddFilter(filter, description); workspace.AddChild(dialog); dialog.FileSelected += value => workspace.Call(callback, value); return dialog;
        }
        var images = FilePicker(FileDialog.FileModeEnum.OpenFile, FileDialog.AccessEnum.Resources, "*.png, *.jpg, *.jpeg, *.webp, *.tga, *.bmp", "Images", "_image_selected");
        var videos = FilePicker(FileDialog.FileModeEnum.OpenFile, FileDialog.AccessEnum.Resources, "*.mp4, *.mov, *.mkv, *.webm, *.avi, *.m4v, *.ogv, *.mpeg, *.mpg", "Video footage", "_video_selected");
        var export = FilePicker(FileDialog.FileModeEnum.SaveFile, FileDialog.AccessEnum.Filesystem, "*.mp4", "MP4 video", "export_video");
        var timer = Widget<Timer>(workspace, "play_timer"); timer.WaitTime = 1 / document.Get("frame_rate").AsDouble(); timer.Timeout += () => workspace.Call("_advance_time"); workspace.AddChild(timer);
        return new Settings { ["layers"] = layers, ["graphs"] = graphs, ["nodes"] = nodes, ["images"] = images, ["videos"] = videos, ["export"] = export };
    }

    private static void AddOutputMenu(Control workspace, HBoxContainer header)
    {
        var output = new MenuButton { Text = "Output", TooltipText = "Render the composition or save selected passes." };
        header.AddChild(output);
        var popup = output.GetPopup();
        var commands = new System.Collections.Generic.List<Action>();

        Item("Output Settings…", "_choose_output_color", "Set output frame rate, bit depth and color.");
        Item("Render Queue…", "_show_render_queue", "Render saved compositions and time ranges in sequence.");
        popup.AddSeparator();
        Item("Video (MP4)…", "_choose_export_video", "Render the composition as a video.");
        Item("Video to Super Clipboard", "_export_video_clipboard", "Render an MP4 directly into Super Clipboard.");
        Item("Current Frame…", "_choose_still", "Save the active viewer source at full resolution.");
        Item("Current Frame to Super Clipboard", "_still_clipboard", "Save the active viewer source as a PNG in Super Clipboard.");
        Item("PNG Sequence…", "choose_sequence_export", "Render an RGBA image sequence.", "png");
        Item("EXR Sequence…", "choose_sequence_export", "Render a scene-linear float sequence.", "exr");
        Item("Sprite Sheet…", "_choose_sprite_sheet", "Save animation frames in a sprite atlas.");
        popup.AddSeparator();
        Item("Matte Sequence…", "choose_matte_sequence", "Save a selected mask or output alpha.");
        Item("Selected EXR Pass…", "_choose_pass_export", "Save a graph output as float EXR frames.");
        Item("Named EXR Passes…", "_choose_named_exr", "Store multiple outputs in each EXR frame.");
        popup.IdPressed += id => commands[(int)id].Invoke();

        void Item(string title, string method, string tooltip, params Variant[] arguments)
        {
            popup.AddItem(title, commands.Count);
            popup.SetItemTooltip(popup.ItemCount - 1, tooltip);
            commands.Add(() => workspace.Call(method, arguments));
        }
    }
}
