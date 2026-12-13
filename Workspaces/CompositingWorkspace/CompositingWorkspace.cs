using Godot;
using System;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

public partial class CompositingWorkspace : Control
{
    [Signal] public delegate void document_changedEventHandler();
    [Signal] public delegate void composition_savedEventHandler(string path, Resource document);
    [Signal] public delegate void export_rejectedEventHandler(bool success);
    public Resource document { get; set; } = new CompositingDocument();
    public CompositingEvaluator evaluator { get; set; } = new();
    public Variant source { get; set; }
    public string path { get; set; } = "";
    public string selected_id { get; set; } = "";
    public string selected_graph_node_id { get; set; } = "";
    public bool dirty { get; set; }
    public int mode { get; set; }
    public double preview_time { get; set; }
    public TextureRect image_view { get; set; } = new();
    public Tree layer_tree { get; set; } = new();
    public VBoxContainer inspector { get; set; } = new();
    public Label status { get; set; } = new();
    public LineEdit title_edit { get; set; } = new();
    public Label resolution_label { get; set; } = new();
    public GraphEdit graph_edit { get; set; } = new();
    public HSlider time_slider { get; set; } = new();
    public SpinBox time_spin { get; set; } = new();
    public Timer play_timer { get; set; } = new();
    public LineEdit graph_search { get; set; } = new();
    public Resource? _graph_move_before { get; set; }
    public Godot.Collections.Array<Control> _layer_controls { get; set; } = new();
    public Godot.Collections.Array<Control> _graph_controls { get; set; } = new();
    public Godot.Collections.Array<Button> _graph_node_controls { get; set; } = new();
    public CompositeWorkspaceExporter media_exporter { get; set; } = new();
    private FileDialog _images = null!, _videos = null!, _export = null!;
    private bool _refreshing;
    private double _videoRetry;
    private VBoxContainer _scopesPanel = null!;
    private CompositeScopes _scopes = null!;
    private Label _signalChecks = null!;
    private OptionButton _scopeMode = null!;
    private CheckButton _scopeHdr = null!;
    private Label _pixelReadout = null!;
    private ColorRect _pixelSwatch = null!;
    private CompositeBuffer? _pixelSample;
    private Image? _pixelDisplaySample;
    private Vector2I _pixelCanvas;
    private bool _pixelCanvasAligned;
    private Vector2? _pixelPointer;
    private CompositePreviewComparison _comparison = null!;
    private CompositePreviewNavigation _navigation = null!;
    private CompositeWarpHandles? _warpHandles;
    private readonly CompositingDocument _documents = new();
    private readonly CompositeWorkspaceEdits _edits = new();
    private CompositeWorkspaceHistory _history = new();
    private readonly CompositeWorkspacePreview _preview = new();
    private readonly CompositeWorkspaceGraphEdits _graphs = new();
    private readonly CompositeGraphView _graphView = new();
    private readonly CompositeWorkspaceFiles _files = new();
    private readonly CompositeWorkspacePlayback _playback = new();
    private readonly CompositeLayerTree _tree = new();
    private readonly CompositeWorkspaceAnimation _animation = new();
    private readonly CompositeLayerInspector _layerInspector = new();
    private readonly CompositeGraphInspector _graphInspector = new();
    private static string Text(Resource resource, string property) => resource.Get(property).AsString();
    private Resource Snapshot() => CompositeWorkspaceHistory.Capture(document);
    private Resource? Layer(string id) => _documents.layer_resource(document, id);
    private bool IsFootage()
    {
        using var settings = document.Get("processing_settings").AsGodotDictionary();
        return settings.TryGetValue("footage_workspace", out var enabled) && enabled.AsBool();
    }
    private static string FileName(string value)
    { string result = value.Trim(); foreach (char invalid in ":/\\?*\"|%<>") result = result.Replace(invalid, '_'); return result; }

    public override void _Ready()
    {
        var sceneRenderer = new CompositeSceneRenderHost();
        AddChild(sceneRenderer);
        evaluator.SceneRenderer = sceneRenderer;
        media_exporter.SceneRenderer = sceneRenderer;
        AddChild(media_exporter); media_exporter.progress += message => status.Text = message;
        ConnectRenderQueue();
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        using var layout = new CompositeWorkspaceLayout(); using var toolbar = new CompositeWorkspaceToolbar();
        var structure = layout.build(this); var controls = toolbar.build(this, structure["header"].As<HBoxContainer>(), structure["tools"].As<HBoxContainer>());
        var center = (VBoxContainer)time_slider.GetParent();
        _navigation = new CompositePreviewNavigation((Control)image_view.GetParent(), image_view,
            structure["preview_controls"].As<HBoxContainer>(), _render, StepFrame);
        _navigation.BackdropRequested += ChooseViewerBackdrop;
        var comparisonTools = new HBoxContainer { Visible = false };
        center.AddChild(comparisonTools);
        center.MoveChild(comparisonTools, time_slider.GetIndex());
        _comparison = new CompositePreviewComparison(image_view, comparisonTools, _navigation.Layout, _render);
        _warpHandles = new CompositeWarpHandles((Control)image_view.GetParent(), image_view, SelectedWarp,
            () => preview_time, play_timer.Stop, ApplyWarpHandle, message => status.Text = message);
        _navigation.LayoutChanged += _warpHandles.Refresh;
        SetUpShotInspection(structure["preview_controls"].As<HBoxContainer>());
        _scopesPanel = new VBoxContainer { Visible = false };
        center.AddChild(_scopesPanel);
        center.MoveChild(_scopesPanel, time_slider.GetIndex());
        var scopeTools = new HBoxContainer();
        _scopesPanel.AddChild(scopeTools);
        var scopeView = new OptionButton { Name = "CompositeScopeMode" };
        _scopeMode = scopeView;
        scopeView.AddItem("RGB Histogram");
        scopeView.AddItem("Luma Waveform");
        scopeView.AddItem("RGB Parade");
        scopeView.AddItem("Rec.709 Vectorscope");
        scopeView.AddItem("HDR PQ Vectorscope");
        scopeView.AddItem("Pixel Inspector");
        scopeView.AddItem("Color, Alpha & Depth Checks");
        scopeTools.AddChild(scopeView);
        var hdr = new CheckButton { Text = "HDR range", TooltipText = "Show linear-light values up to 4 instead of 1." };
        _scopeHdr = hdr;
        scopeTools.AddChild(hdr);
        _scopes = new CompositeScopes { CustomMinimumSize = new Vector2(0, 114), ClipContents = true, MouseFilter = MouseFilterEnum.Ignore };
        _scopesPanel.AddChild(_scopes);
        _signalChecks = new Label
        {
            Name = "CompositeSignalChecks", Visible = false, AutowrapMode = TextServer.AutowrapMode.WordSmart,
            CustomMinimumSize = new Vector2(0, 57)
        };
        _scopesPanel.AddChild(_signalChecks);
        _pixelSwatch = new ColorRect { CustomMinimumSize = new Vector2(20, 20), Visible = false,
            SizeFlagsVertical = SizeFlags.ShrinkCenter, MouseFilter = MouseFilterEnum.Ignore };
        _pixelReadout = new Label { Visible = false, SizeFlagsHorizontal = SizeFlags.ExpandFill,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
        scopeTools.AddChild(_pixelSwatch);
        scopeTools.AddChild(_pixelReadout);
        _navigation.PreviewPointer += pointer =>
        {
            _pixelPointer = pointer;
            if (pointer.HasValue) InspectPreviewPixel(pointer);
        };
        _scopesPanel.VisibilityChanged += () =>
        {
            if (!_scopesPanel.IsVisibleInTree()) UpdatePixelSource(null);
        };
        _scopesPanel.TreeExiting += ReleasePixelSource;
        void UpdateScopes()
        {
            ConfigureScopes();
            if (_scopesPanel.Visible) _render();
        }
        scopeView.ItemSelected += _ => UpdateScopes();
        hdr.Toggled += _ => UpdateScopes();
        _layer_controls = controls["layers"].AsGodotArray<Control>(); _graph_controls = controls["graphs"].AsGodotArray<Control>(); _graph_node_controls = controls["nodes"].AsGodotArray<Button>();
        _images = controls["images"].As<FileDialog>(); _videos = controls["videos"].As<FileDialog>(); _export = controls["export"].As<FileDialog>();
        document = _files.ensure_document(document); _set_mode(0);
    }

    private void ConfigureScopes()
    {
        var mode = (CompositeScopes.Mode)_scopeMode.Selected;
        bool inspect = mode == CompositeScopes.Mode.PixelInspector;
        _scopeHdr.Visible = mode is CompositeScopes.Mode.Histogram or CompositeScopes.Mode.Waveform or CompositeScopes.Mode.Parade;
        _pixelReadout.Visible = inspect;
        _signalChecks.Visible = mode == CompositeScopes.Mode.SignalChecks;
        _scopes.Visible = !inspect && !_signalChecks.Visible;
        _scopes.Configure(mode, _scopeHdr.ButtonPressed);
        if (!inspect) UpdatePixelSource(null);
    }

    private void ReleasePixelSource()
    {
        _pixelSample?.image?.Dispose();
        _pixelSample?.validity?.Dispose();
        _pixelSample?.Dispose();
        _pixelDisplaySample?.Dispose();
        _pixelSample = null;
        _pixelDisplaySample = null;
    }

    private void UpdatePixelSource(CompositeBuffer? source, Image? display = null,
        Vector2I rasterCanvas = default, Vector2I fullCanvas = default)
    {
        ReleasePixelSource();
        if (source?.image is { } image && !image.IsEmpty())
        {
            _pixelSample = source.duplicate_buffer();
            _pixelDisplaySample = display == null ? null : (Image)display.Duplicate();
            _pixelCanvas = fullCanvas;
            _pixelCanvasAligned = source.coordinate_domain == "canvas" && image.GetSize() == rasterCanvas;
        }
        InspectPreviewPixel(_pixelPointer);
    }

    private void InspectPreviewPixel(Vector2? uv)
    {
        if (_scopeMode.Selected != (int)CompositeScopes.Mode.PixelInspector)
        {
            _pixelSwatch.Hide();
            return;
        }
        var sample = _pixelSample;
        if (uv is not { } point || sample?.image is not { } image || !_comparison.ShowsCurrentFrame)
        {
            _pixelSwatch.Hide();
            _pixelReadout.Text = "Hover over the current preview";
            _pixelReadout.TooltipText = "";
            return;
        }

        int x = Coordinate(point.X, image.GetWidth()), y = Coordinate(point.Y, image.GetHeight());
        var pixel = image.GetPixel(x, y);
        string location = sample.coordinate_domain == "source" ? $"Source {x}, {y}" : $"Raster {x}, {y}";
        if (_pixelCanvasAligned && _pixelCanvas != image.GetSize())
            location += $" / Canvas {Coordinate(point.X, _pixelCanvas.X)}, {Coordinate(point.Y, _pixelCanvas.Y)}";
        string values = DescribePixel(sample, pixel, x, y);
        string details = location + " · " + values;
        _pixelReadout.Text = details;
        if (_pixelDisplaySample is { } display)
        {
            var displayed = display.GetPixel(Coordinate(point.X, display.GetWidth()), Coordinate(point.Y, display.GetHeight()));
            _pixelSwatch.Color = displayed;
            _pixelSwatch.Show();
            details += FormattableString.Invariant(
                $"\nViewer display (8-bit) · R {displayed.R8}  G {displayed.G8}  B {displayed.B8}  A {displayed.A8}");
        }
        if (sample.color_space == "srgb")
            details += "\nEncoded sRGB buffer · " + DescribeRgba(pixel);
        if (sample.channel_layout == "depth" && sample.camera_reference.Length > 0)
            details += "\nCamera · " + sample.camera_reference;
        _pixelReadout.TooltipText = details;

        static int Coordinate(float normalized, int size) => Math.Clamp((int)(normalized * size), 0, size - 1);
    }

    private static string DescribePixel(CompositeBuffer source, Color pixel, int x, int y)
    {
        string layout = source.channel_layout.ToString();
        switch (layout)
        {
            case "depth":
                bool valid = float.IsFinite(pixel.R) && pixel.R > 0;
                if (source.validity is { } validity && validity.GetSize() == source.image!.GetSize())
                {
                    float weight = validity.GetPixel(x, y).R;
                    valid &= float.IsFinite(weight) && weight > 0;
                }
                if (!valid) return "No depth";
                string units = source.depth_units == "meters" ? "m" : source.depth_units.ToString();
                return FormattableString.Invariant($"Depth {pixel.R:G7} {units}").TrimEnd();
            case "normal_roughness":
                return pixel.A < 0 ? "No surface" : FormattableString.Invariant(
                    $"Normal X {pixel.R:G6}  Y {pixel.G:G6}  Z {pixel.B:G6}  Roughness {pixel.A:G6}");
            case "motion_xy":
                return pixel.A <= 0 ? "No motion sample" : FormattableString.Invariant(
                    $"Motion X {pixel.R:G6}  Y {pixel.G:G6} px");
            case "mask":
            case "mask_coverage":
                return FormattableString.Invariant($"Coverage {Math.Clamp(pixel.Luminance * pixel.A, 0, 1):G7}");
            case "mask_difference":
                return FormattableString.Invariant($"Coverage change {pixel.R:G7}");
            case CompositeChannelNodes.Layout:
                return FormattableString.Invariant($"Linear channel {pixel.R:G7}");
            case CompositeObjectIds.Layout:
            case CompositeMaterialIds.Layout:
                int id = CompositeObjectIds.Decode(pixel.R, pixel.G, pixel.B);
                if (id == 0) return "Background (ID 0)";
                string label = layout == CompositeObjectIds.Layout ? "Object" : "Material";
                if (source.Identities != null)
                    foreach (var pair in source.Identities)
                        if (pair.Value == id) return $"{label} ID {id} · {pair.Key}";
                return $"{label} ID {id}";
        }

        if (source.color_space == "data") return "Raw data · " + DescribeRgba(pixel);
        if (source.alpha_association == "premultiplied")
            pixel = pixel.A > .000001f
                ? new Color(pixel.R / pixel.A, pixel.G / pixel.A, pixel.B / pixel.A, pixel.A)
                : new Color(0, 0, 0, pixel.A);
        if (source.color_space == "srgb")
        {
            var rgb = CompositeInputColor.ToLinear(new Vector3(pixel.R, pixel.G, pixel.B), CompositeInputColor.Profile.Srgb);
            pixel = new Color(rgb.X, rgb.Y, rgb.Z, pixel.A);
        }
        return "Scene linear · " + DescribeRgba(pixel);
    }

    private static string DescribeRgba(Color pixel) => FormattableString.Invariant(
        $"R {pixel.R:G7}  G {pixel.G:G7}  B {pixel.B:G7}  A {pixel.A:G7}");

    public override void _ExitTree()
    {
        _ = evaluator.CancelLearnedFlow();
        evaluator.clear_cache();
        _referenceImage?.Dispose();
        _referenceImage = null;
    }

    public override void _Process(double delta)
    {
        RetryViewerBackdrop(delta);
        if (!CompositeSceneRenderHost.Pending(status.Text)) return;
        _videoRetry += delta; if (_videoRetry >= .15) { _videoRetry = 0; _render(); }
    }
    public void _toggle_scopes()
    {
        _scopesPanel.Visible = !_scopesPanel.Visible;
        if (_scopesPanel.Visible) _render();
    }
    public void _toggle_comparison() => _comparison.TogglePanel();
    public void _rename_document(string value)
    { var before = Snapshot(); document.Set("title", string.IsNullOrWhiteSpace(value) ? "Untitled Composition" : value.Trim()); _commit("Rename composition", before); }
    public void open_document(Variant value, Settings state)
    {
        _ = evaluator.CancelLearnedFlow();
        play_timer.Stop();
        bool failed = false;
        if (state.TryGetValue("document", out var retained) && retained.As<Resource>() is { } editing)
        {
            document = editing;
            path = state.TryGetValue("path", out var saved) ? saved.AsString() : "";
            source = path.Length > 0 ? path : Variant.From(document);
            dirty = state.TryGetValue("dirty", out var changed) && changed.AsBool();
        }
        else
        {
            var opened = _files.open_source(value);
            document = opened["document"].As<Resource>(); path = opened["path"].AsString();
            source = opened["source"]; dirty = opened["dirty"].AsBool(); failed = opened["failed"].AsBool();
        }
        if (state.Count == 0 && document is CompositingDocument stored)
            state = stored.workspace_state;
        selected_id = state.TryGetValue("selected_id", out var selected) ? selected.AsString() : "";
        selected_graph_node_id = state.TryGetValue("selected_graph_node_id", out var node) ? node.AsString() : "";
        _graphSelection.Clear();
        if (state.TryGetValue("graph_selection", out var selection)) _graphSelection.AddRange(selection.AsStringArray());
        if (selected_graph_node_id.Length > 0 && !_graphSelection.Contains(selected_graph_node_id))
            _graphSelection.Add(selected_graph_node_id);
        _selectedCommentId = state.TryGetValue("selected_comment", out var comment) ? comment.AsString() : "";
        mode = Math.Clamp(state.GetValueOrDefault("mode", 0).AsInt32(), 0, 1);
        double restoredTime = state.GetValueOrDefault("preview_time", 0d).AsDouble();
        double duration = document.Get("duration").AsDouble();
        preview_time = double.IsFinite(restoredTime) && double.IsFinite(duration) && duration > 0
            ? Math.Clamp(restoredTime, 0, duration) : 0;
        UpdatePixelSource(null);
        _scopeMode.Select(Math.Clamp(state.GetValueOrDefault("scope_mode", 0).AsInt32(), 0, _scopeMode.ItemCount - 1));
        _scopeHdr.SetPressedNoSignal(state.GetValueOrDefault("scope_hdr", false).AsBool());
        ConfigureScopes();
        _scopesPanel.Visible = state.TryGetValue("scopes", out var scopes) && scopes.AsBool();
        _navigation.Restore(state);
        _shotInspection.Restore(state);
        _comparison.Restore(state);
        _history = state.TryGetValue("history", out var history) && history.As<CompositeWorkspaceHistory>() is { } previous
            ? previous : new CompositeWorkspaceHistory();
        evaluator.clear_cache(); document = _files.ensure_document(document); _refresh_ui(); _set_mode(mode);
        float graphZoom = state.GetValueOrDefault("graph_zoom", 1f).AsSingle();
        graph_edit.Zoom = float.IsFinite(graphZoom) ? Math.Clamp(graphZoom, graph_edit.ZoomMin, graph_edit.ZoomMax) : 1f;
        var graphScroll = state.GetValueOrDefault("graph_scroll", Vector2.Zero).AsVector2();
        graph_edit.ScrollOffset = graphScroll.IsFinite() ? graphScroll : Vector2.Zero;
        int inspectorScroll = Math.Max(0, state.GetValueOrDefault("inspector_scroll", 0).AsInt32());
        var activeDocument = document;
        string activeSelection = selected_id;
        string activeNode = selected_graph_node_id;
        Callable.From(() =>
        {
            if (!IsInsideTree() || document != activeDocument || selected_id != activeSelection ||
                selected_graph_node_id != activeNode) return;
            if (inspector.GetParent() is ScrollContainer scroller) scroller.ScrollVertical = inspectorScroll;
        }).CallDeferred();
        if (failed) status.Text = "The composition could not be read; opened an unsaved blank document.";
    }
    public void open_source(Variant value, Settings state) => open_document(value, state);
    public Signal export_video(string destination) => Export(destination, "mp4");
    public Signal export_sequence(string destination, string format) => Export(destination, format);
    private Signal Export(string destination, string format)
    {
        if (start_media_export(destination, format)) return new Signal(media_exporter, CompositeWorkspaceExporter.SignalName.completed);
        Callable.From(() => EmitSignal(SignalName.export_rejected, false)).CallDeferred();
        return new Signal(this, SignalName.export_rejected);
    }
    public Settings capture_state()
    {
        var state = CaptureEditorState();
        state["document"] = document;
        state["path"] = path;
        state["dirty"] = dirty;
        state["history"] = _history;
        return state;
    }

    private Settings CaptureEditorState()
    {
        var state = new Settings
        {
            ["selected_id"] = selected_id, ["selected_graph_node_id"] = selected_graph_node_id,
            ["mode"] = mode, ["preview_time"] = preview_time, ["scopes"] = _scopesPanel.Visible,
            ["graph_zoom"] = graph_edit.Zoom, ["graph_scroll"] = graph_edit.ScrollOffset,
            ["inspector_scroll"] = inspector.GetParent() is ScrollContainer scroller ? scroller.ScrollVertical : 0,
            ["graph_selection"] = _graphSelection.ToArray(), ["selected_comment"] = _selectedCommentId,
            ["scope_mode"] = _scopeMode.Selected, ["scope_hdr"] = _scopeHdr.ButtonPressed
        };
        _comparison.Capture(state);
        _navigation.Capture(state);
        _shotInspection.Capture(state);
        return state;
    }
    public void _set_mode(int value)
    {
        mode = value; graph_edit.Visible = value == 1; graph_search.Visible = value == 1;
        bool footage = IsFootage();
        foreach (var control in _layer_controls)
            control.Visible = value == 0 && (!footage || !control.HasMeta("composition_only"));
        foreach (var control in _graph_controls) control.Visible = value == 1;
        _filter_graph_nodes(graph_search.Text); _refresh_graph(); _refresh_inspector(); RefreshKeyframeStrip(); _render();
    }
    public void _filter_graph_nodes(string query)
    {
        string normalized = query.Trim();
        foreach (var button in _graph_node_controls)
            button.Visible = mode == 1 && normalized.Length > 0 && button.Text.Contains(normalized, StringComparison.OrdinalIgnoreCase);
    }
    public void _refresh_ui()
    {
        _refreshing = true; title_edit.Text = Text(document, "title"); var size = document.Get("canvas_size").AsVector2I();
        resolution_label.Text = size.X + " × " + size.Y + "  ·  " + document.Get("frame_rate").AsDouble().ToString("F2", System.Globalization.CultureInfo.InvariantCulture) + " fps";
        _playback.configure(document, play_timer, time_spin, time_slider, preview_time); _tree.refresh(layer_tree, document, selected_id);
        _refresh_inspector(); _refresh_graph(); RefreshKeyframeStrip(); _refreshing = false;
    }
    public void _layer_selected()
    { if (_refreshing) return; var item = layer_tree.GetSelected(); if (item == null) return; selected_id = item.GetMetadata(0).AsString(); _refresh_inspector(); RefreshKeyframeStrip(); _render(); }
    public void _refresh_inspector()
    {
        _warpHandles?.Refresh();
        foreach (Node child in inspector.GetChildren()) { inspector.RemoveChild(child); child.QueueFree(); }
        if (mode == 1 && _selectedCommentId.Length > 0 && BuildCommentInspector()) return;
        if (mode == 1 && selected_graph_node_id.Length > 0)
        { if (!_graphInspector.build(inspector, document, _graph_by_id(Text(document, "active_graph_id")), selected_graph_node_id, this)) selected_graph_node_id = ""; }
        else _layerInspector.build(inspector, document, Layer(selected_id), preview_time, this);
    }
    private CompositeGraphNode? SelectedWarp()
    {
        if (_shotInspection?.Active == true) return null;
        if (mode != 1 || _selectedCommentId.Length > 0 || !_comparison.ShowsCurrentFrame ||
            _navigation.PreviewSource != CompositePreviewNavigation.Source.Auto ||
            _navigation.KeyView != CompositePixelFilters.KeyView.Color || _navigation.MatteDifference) return null;
        if (_graph_by_id(Text(document, "active_graph_id")) is not CompositeGraph graph) return null;
        var node = graph.node(selected_graph_node_id) as CompositeGraphNode;
        return node?.kind is CompositeWarpNodes.CornerPin or CompositeWarpNodes.Mesh ? node : null;
    }

    private void ApplyWarpHandle(CompositeGraphNode node, int index, Vector2 value)
    {
        if (SelectedWarp() != node) return;
        var before = Snapshot();
        for (int axis = 0; axis < 2; axis++)
        {
            string key = CompositeWarpHandles.PointKey(node, index, axis != 0);
            if (node.parameter_tracks.ContainsKey(key)) node.SetKey(key, preview_time, value[axis]);
            else node.settings[key] = value[axis];
        }
        if (node.kind == CompositeWarpNodes.Mesh) SetMeta("composite_warp_point", index);
        CommitGraphChange("Move warp point", before);
    }

    public void _set_graph_setting(Resource node, string key, Variant value)
    { var before = Snapshot(); var settings = node.Get("settings").AsGodotDictionary(); settings[key] = value; node.Set("settings", settings); CommitGraphChange("Change " + Text(node, "kind") + " settings", before); }
    public void _set_layer_property(string label, string property, Variant value)
    { var target = Layer(selected_id); if (target == null) return; var before = Snapshot(); target.Set(property, value); _commit(label, before); }
    public void _set_animated_property(string property, Variant value)
    { var before = Snapshot(); if (_animation.set_property(document, selected_id, property, preview_time, value)) _commit("Change " + property, before); }
    public void _key_layer_transform(Resource layer)
    { var before = Snapshot(); if (_animation.key_transform(document, Text(layer, "id"), preview_time)) _commit("Set transform and opacity keys", before); }
    public void _commit(string label, Resource before)
    {
        if (_history.commit(document, before)) _changed(label);
        else if (before != document) before.Dispose();
    }
    internal void CommitGraphChange(string label, Resource before)
    {
        if (_history.commit(document, before)) PublishChange(label, false);
        else if (before != document) before.Dispose();
    }
    private void ApplyEdit(Settings result, Resource before)
    {
        using (result)
        {
            if (result["changed"].AsBool())
            {
                selected_id = result["selected_id"].AsString();
                _commit(result["message"].AsString(), before);
            }
            else
            {
                if (before != document) before.Dispose();
                string message = result["message"].AsString();
                if (message.Length > 0) status.Text = message;
            }
        }
    }
    public void _changed(string message) => PublishChange(message, true);
    private void PublishChange(string message, bool invalidateRenderCache)
    {
        dirty = true;
        _ = evaluator.CancelLearnedFlow(clearResults: false);
        if (invalidateRenderCache) evaluator.clear_cache();
        status.Text = message;
        _refresh_ui();
        _render();
        EmitSignal(SignalName.document_changed);
    }
    public void _add_layer(int kind)
    {
        string[] names = { "Image", "Solid Color", "Video", "CGI", "VFX", "Text", "Shape", "Mask", "Adjustment", "Group", "Linked Composition", "Gradient" };
        if (kind < 0 || kind >= names.Length) return;
        var before = Snapshot(); var layer = _documents.add_layer_resource(document, kind, names[kind]); selected_id = Text(layer, "id");
        if (kind == 1) layer.Set("color", new Color(.2f, .24f, .3f));
        else if (kind == 8) layer.Set("settings", new Settings { ["exposure"] = 0.0, ["brightness"] = 0.0, ["contrast"] = 1.0, ["saturation"] = 1.0 });
        else if (kind == 6) { layer.Set("settings", new Settings { ["shape"] = "rectangle", ["size"] = new Vector2I(256, 256) }); layer.Set("color", Colors.White); }
        else if (kind == 5) { layer.Set("settings", new Settings { ["text"] = "Text", ["font_size"] = 72, ["size"] = new Vector2I(640, 180) }); layer.Set("color", Colors.White); }
        _commit("Add layer", before);
    }
    public void _delete_layer() { var before = Snapshot(); ApplyEdit(_edits.delete_layer(document, selected_id), before); }
    public void _duplicate_layer() { var before = Snapshot(); ApplyEdit(_edits.duplicate_layer(document, selected_id), before); }
    public void _move_layer(int direction) { var before = Snapshot(); ApplyEdit(_edits.move_layer(document, selected_id, direction), before); }
    public Godot.Collections.Array<string> _selected_layer_ids() => _tree.selected_layers(layer_tree, document, selected_id);
    public void _group_layers() { var before = Snapshot(); ApplyEdit(_edits.group_layers(document, _selected_layer_ids()), before); }
    public void _ungroup_layer() { var before = Snapshot(); ApplyEdit(_edits.ungroup_layer(document, selected_id), before); }
    public void _copy_layer()
    {
        using var result = _edits.copy_layer(document, selected_id);
        string message = result["message"].AsString();
        if (message.Length > 0) status.Text = message;
    }
    public void _paste_layer() { var before = Snapshot(); ApplyEdit(_edits.paste_layer(document), before); }
    public string _clone_graph(Resource graph, string newLayerId)
    {
        using var layerIds = new Settings();
        if (newLayerId.Length > 0)
        {
            string id = Text(graph, "id");
            using var layers = document.Get("layers").AsGodotArray();
            foreach (var value in layers)
                if (value.As<Resource>() is { } layer && Text(layer, "processing_graph_id") == id)
                    layerIds[Text(layer, "id")] = newLayerId;
        }
        return _edits.clone_graph(document, graph, layerIds);
    }
    public string _clone_processing_graph(string id, string newLayerId) { var graph = _graph_by_id(id); return graph == null ? "" : _clone_graph(graph, newLayerId); }
    public void _toggle_solo() { var before = Snapshot(); document.Set("solo_layer_id", Text(document, "solo_layer_id") == selected_id ? "" : selected_id); _commit("Solo layer", before); }
    public void choose_image() => _images.PopupCentered(new Vector2I(640, 440));
    public void choose_video() => _videos.PopupCentered(new Vector2I(680, 460));
    public void _image_selected(string sourcePath)
    {
        var before = Snapshot();
        AddImageAsset(sourcePath);
        _commit("Add image layer", before);
    }
    public void _video_selected(string sourcePath)
    {
        using var metadata = ActorVideo.info(sourcePath);
        var before = Snapshot();
        if (AddVideoAsset(sourcePath, metadata)) _commit("Add video footage layer", before);
        else
        {
            before.Dispose();
            status.Text = "The video could not be opened. Check the format and FFmpeg setup.";
        }
    }
    public void _choose_export_video() { _export.CurrentFile = FileName(Text(document, "title")) + ".mp4"; _export.PopupCentered(new Vector2I(740, 480)); }
    public void _export_video_clipboard()
    {
        var clipboard=KiwiSuperClipboardService.active();
        if(clipboard==null){status.Text="Super Clipboard is unavailable.";return;}
        string directory=ProjectSettings.GlobalizePath("user://compositing_workspace/clipboard_renders");
        if(DirAccess.MakeDirRecursiveAbsolute(directory)!=Error.Ok){status.Text="Could not create the temporary render folder.";return;}
        string destination=directory.PathJoin(Guid.NewGuid().ToString("N")+".mp4");
        string title=Text(document,"title");
        if(!start_media_export(destination,"mp4"))return;
        void Finished(bool success)
        {
            media_exporter.completed-=Finished;
            if(!success)return;
            var target=KiwiSuperClipboardService.active();
            if(target==null||!target.SaveTemporaryFile(destination,title.Length>0?title:"Composition"))
                status.Text="The video was rendered but could not be queued. It remains at: "+destination;
            else status.Text="Copying rendered video to Super Clipboard.";
        }
        media_exporter.completed+=Finished;
    }
    public bool start_media_export(string destination, string format)
    {
        string encoder = format == "mp4" ? GD.Load<CSharpScript>("res://scripts/actors/core/ActorVideo.cs").Call("executable", "ffmpeg").AsString() : "";
        if (media_exporter.start_export(document, destination, format, encoder)) return true;
        status.Text = "An export is already running."; return false;
    }
    public void cancel_media_export()
    {
        if (_activeRenderJob != null) CancelRenderQueue();
        else media_exporter.Cancel();
    }
    internal void ChooseStabilizationOutput(string layerId)
    {
        if (Layer(layerId) is not { } layer) return;
        var active = document;
        var dialog = new FileDialog
        {
            Title = "Save stabilization transforms",
            Access = FileDialog.AccessEnum.Filesystem,
            FileMode = FileDialog.FileModeEnum.SaveFile,
            CurrentFile = FileName(Text(layer, "name")) + "_stabilization.json"
        };
        dialog.AddFilter("*.json", "Stabilization transform data");
        AddChild(dialog);
        dialog.Canceled += dialog.QueueFree;
        dialog.FileSelected += destination =>
        {
            if (active == document && !media_exporter.StartStabilization(document, destination, layerId))
                status.Text = "A media render is already running.";
            dialog.QueueFree();
        };
        dialog.PopupCentered(new Vector2I(740, 480));
    }
    public void choose_sequence_export(string format)
    { var dialog = _files.sequence_dialog(this, format); dialog.DirSelected += folder => { Call("export_sequence", folder, format); dialog.QueueFree(); }; dialog.PopupCentered(new Vector2I(740, 480)); }
    public void choose_matte_sequence()
    {
        var active = document;
        string graphId = mode == 1 && selected_graph_node_id.Length > 0 ? Text(document, "active_graph_id") : "";
        string nodeId = graphId.Length > 0 ? selected_graph_node_id : "";
        string layerId = graphId.Length == 0 && Layer(selected_id)?.Get("kind").AsInt32() == (int)CompositeLayer.Kind.Mask
            ? selected_id : "";
        var dialog = _files.sequence_dialog(this, "matte");
        dialog.Title = "Choose a folder for the grayscale matte sequence";
        dialog.DirSelected += folder =>
        {
            if (active == document && !media_exporter.StartMatte(document, folder, graphId, nodeId, layerId, path))
                status.Text = "A frame render is already running.";
            dialog.QueueFree();
        };
        dialog.PopupCentered(new Vector2I(740, 480));
    }
    public void _choose_pass_export()
    {
        string graph = Text(document, "active_graph_id"), node = selected_graph_node_id;
        if (node.Length == 0) { status.Text = "Select a node to save its output."; return; }
        var activeDocument = document;
        var dialog = _files.sequence_dialog(this, "exr");
        dialog.Title = "Save EXR Pass";
        dialog.DirSelected += folder =>
        {
            if (activeDocument == document && !media_exporter.StartPass(document, folder, graph, node, path))
                status.Text = "A frame render is already running.";
            dialog.QueueFree();
        };
        dialog.PopupCentered(new Vector2I(740, 480));
    }
    public void _render()
    {
        _keyframeStrip?.SetPlayhead(preview_time);
        _videoRetry = 0;
        var canvas = document.Get("canvas_size").AsVector2I();
        _navigation.SetCanvas(canvas, document.Get("pixel_aspect_ratio").AsSingle());
        RefreshViewerBackdrop();
        int resolution = _navigation.FullResolution ? Math.Max(canvas.X, canvas.Y) : _navigation.PreviewAxis;
        using var preview = _preview.Prepare(document, resolution, _navigation.Draft, _navigation.SceneQuality);
        using var evaluation = evaluator.MeasurePreview();
        if (_shotInspection.Active)
        {
            RenderShotInspection(preview, evaluation, canvas);
            return;
        }
        _shotInspection.Show(null);
        var footage = _comparison.NeedsOriginal && !_navigation.MatteDifference ? _documents.layer_resource(preview, selected_id) : null;
        bool compareFootage = footage != null && footage.Get("kind").AsInt32() == (int)CompositeLayer.Kind.Video;
        using var result = compareFootage
            ? _comparison.OriginalOnly ? EvaluateOriginalFootage(preview, footage!) : evaluator.evaluate_layer_preview(preview, selected_id, preview_time)
            : RenderPreview(preview);
        status.TooltipText = evaluation.Describe(result, Text(preview, "active_graph_id"), selected_graph_node_id);
        if (result is { ValueType.Length: > 0 })
        {
            image_view.Texture = null;
            UpdatePixelSource(null);
            _comparison.Update(null, false);
            if (_scopesPanel.Visible) _scopes.SetFrame(null);
            if (_signalChecks.IsVisibleInTree()) _signalChecks.Text = "This output is a value.";
            status.Text = CompositeValueNodes.Describe(result);
            return;
        }
        if (result?.image == null)
        {
            UpdatePixelSource(null);
            _comparison.Update(null, false);
            if (_signalChecks.IsVisibleInTree())
                _signalChecks.Text = CompositeSceneRenderHost.Pending(evaluator.last_error)
                    ? "Waiting for the frame…" : "No output to check.";
            if (_scopesPanel.Visible && !CompositeSceneRenderHost.Pending(evaluator.last_error)) _scopes.SetFrame(null);
            status.Text = evaluator.last_error;
            return;
        }
        bool depth = result.channel_layout == "depth";
        bool normals = result.channel_layout == "normal_roughness";
        bool motion = result.channel_layout == "motion_xy";
        bool matte = result.channel_layout == "mask_coverage" || result.channel_layout == "mask";
        bool matteDifference = result.channel_layout == "mask_difference";
        bool materialIds = result.channel_layout == CompositeMaterialIds.Layout;
        bool ids = result.channel_layout == CompositeObjectIds.Layout || materialIds;
        bool scalar = result.channel_layout == CompositeChannelNodes.Layout;
        bool colorPreview = !depth && !normals && !motion && !ids && !matte && !matteDifference && !scalar && result.color_space != "data";
        bool inspect = _scopesPanel.IsVisibleInTree() && _scopeMode.Selected == (int)CompositeScopes.Mode.PixelInspector;
        if (_signalChecks.IsVisibleInTree())
            _signalChecks.Text = CompositeSignalChecks.Describe(result, preview);
        if (_scopes.IsVisibleInTree())
        {
            using var settings = document.Get("output_color_settings").AsGodotDictionary();
            _scopes.SetFrame(colorPreview ? result.image : null,
                settings.GetValueOrDefault("hdr_white", 203f).AsSingle(), result.color_space == "srgb", result.alpha_association == "premultiplied");
        }
        using var display = depth ? _preview.display_depth(result.image)
            : normals ? _preview.display_normals(result.image) : motion ? _preview.display_motion(result.image)
            : scalar ? CompositeWorkspacePreview.DisplayScalarChannel(result.image)
            : matte ? _preview.DisplayChannel(result.image, 5)
            : matteDifference ? (Image)result.image.Duplicate()
            : !ids && _navigation.Channel > 0 ? _preview.DisplayChannel(result, _navigation.Channel)
            : ids ? _preview.display_preview(result.image) : _preview.DisplayColor(result, preview);
        var texture = ImageTexture.CreateFromImage(display);
        string comparisonStatus = "";
        Texture2D? originalTexture = null;
        if (compareFootage && _comparison.OriginalOnly)
        {
            originalTexture = texture;
            comparisonStatus = "Original footage";
        }
        else if (compareFootage)
        {
            bool previous = _comparison.PreviousFrame;
            double previousTime = preview_time;
            bool hasPrevious = !previous || (TryFootageFrameTime(footage!, -1, out previousTime) && previousTime < preview_time - .000001);
            using var original = !hasPrevious ? null : previous
                ? evaluator.evaluate_layer_preview(preview, selected_id, previousTime) : EvaluateOriginalFootage(preview, footage!);
            if (original?.image is { } originalImage)
            {
                using var originalDisplay = _navigation.Channel > 0
                    ? _preview.DisplayChannel(original, _navigation.Channel) : _preview.DisplayColor(original, preview);
                originalTexture = ImageTexture.CreateFromImage(originalDisplay);
                comparisonStatus = previous ? "Change since previous source frame" : "Footage comparison · same timeline frame";
            }
            else comparisonStatus = hasPrevious ? evaluator.last_error : "No previous source frame within this clip.";
        }
        else if (_comparison.NeedsOriginal) comparisonStatus = "Select a video layer to compare the original footage.";
        if (result.coordinate_domain == "source" && originalTexture == null)
            _navigation.SetRasterPixelAspect(result.pixel_aspect_ratio);
        _comparison.Update(texture, true, originalTexture);
        if (inspect) UpdatePixelSource(result, display, preview.Get("canvas_size").AsVector2I(), canvas);
        status.Text = depth ? (result.depth_units == "meters" ? "Depth preview · meters" : "Depth preview · relative units") : normals ? "View-space normals · roughness in alpha"
            : motion ? "Motion to previous frame · pixels"
            : scalar ? "Linear channel · preview range 0–1"
            : matte ? "Mask coverage" : matteDifference ? "Mask change since the previous composition frame"
            : ids ? materialIds ? "Scene material IDs" : "Scene object IDs"
            : comparisonStatus.Length > 0 ? comparisonStatus : "Preview ready · " + evaluator.nodes_evaluated + " nodes";
    }
    private CompositeBuffer? EvaluateOriginalFootage(Resource preview, Resource footage)
    {
        var graph = footage.Get("processing_graph_id");
        using var settings = footage.Get("settings").AsGodotDictionary();
        using var clean = settings.Duplicate(false);
        clean.Remove("tracking_mode");
        clean.Remove("deinterlace_fields");
        footage.Set("settings", clean);
        footage.Set("processing_graph_id", "");
        try { return evaluator.evaluate_layer_preview(preview, Text(footage, "id"), preview_time); }
        finally
        {
            footage.Set("processing_graph_id", graph);
            footage.Set("settings", settings);
        }
    }
    private CompositeBuffer? RenderPreview(Resource preview)
    {
        if (_navigation.MatteDifference) return evaluator.EvaluateMatteDifference(preview, selected_id, preview_time);
        if (_navigation.KeyView != CompositePixelFilters.KeyView.Color)
        {
            var keyGraph = _graphs.find_graph(preview, Text(preview, "active_graph_id"));
            if (keyGraph == null)
            {
                evaluator.last_error = "Select a Chroma Key node to inspect its key.";
                return null;
            }
            return evaluator.EvaluateKeyDiagnostic(preview, keyGraph, selected_graph_node_id, preview_time, _navigation.KeyView);
        }
        var source = _navigation.PreviewSource;
        if (source == CompositePreviewNavigation.Source.Layer)
            return evaluator.evaluate_layer_preview(preview, selected_id, preview_time);
        if (source == CompositePreviewNavigation.Source.Composition)
            return evaluator.evaluate(preview, preview_time);
        var graph = _graphs.find_graph(preview, Text(preview, "active_graph_id"));
        if (source == CompositePreviewNavigation.Source.Graph)
            return evaluator.evaluate_graph(preview, graph, preview_time);
        if (mode != 1 || graph == null) return evaluator.evaluate(preview, preview_time);
        return selected_graph_node_id.Length > 0 ? PreviewGraphNode(preview, graph)
            : evaluator.evaluate_graph(preview, graph, preview_time);
    }
    public void _time_changed(double value)
    {
        preview_time = _playback.seek(document, time_spin, time_slider, value);
        RefreshTimeInspector();
        _render();
    }
    private void StepFrame(int direction)
    {
        play_timer.Stop();
        if (IsFootage() && Layer(selected_id) is { } layer && layer.Get("kind").AsInt32() == (int)CompositeLayer.Kind.Video &&
            TryFootageFrameTime(layer, direction, out double nextTime))
        {
            _time_changed(nextTime);
            return;
        }
        double rate = document.Get("frame_rate").AsDouble();
        if (!double.IsFinite(rate) || rate <= 0) rate = 24;
        double frame = preview_time * rate;
        double next = direction > 0 ? Math.Floor(frame + 1e-6) + 1 : Math.Ceiling(frame - 1e-6) - 1;
        _time_changed(next / rate);
    }
    private bool TryFootageFrameTime(Resource layer, int direction, out double result)
    {
        result = preview_time;
        double start = layer.Get("start_time").AsDouble(), end = layer.Get("end_time").AsDouble();
        double speed = layer.Get("playback_speed").AsDouble(), offset = layer.Get("source_time_offset").AsDouble();
        var frames = evaluator.SceneRenderer?.Footage;
        if (frames == null || !double.IsFinite(speed) || speed <= 0 || preview_time < start || (end >= 0 && preview_time >= end))
            return false;
        double current = evaluator.source_time_for_layer(layer, preview_time);
        if (!frames.TryStep(Text(layer, "source_path"), current, direction, out double nextSource)) return false;
        double nextTime = start + (nextSource - offset) / speed;
        if (nextTime >= start && (end < 0 || nextTime < end) &&
            (direction < 0 ? nextTime < preview_time : nextTime > preview_time))
            result = nextTime;
        return true;
    }
    public void _toggle_play() => _playback.toggle(play_timer);
    public void _advance_time() { preview_time = _playback.advance(document, time_spin, time_slider, preview_time); RefreshTimeInspector(); _render(); }
    private void RefreshTimeInspector()
    {
        if (mode == 1)
        {
            if (_graph_by_id(Text(document, "active_graph_id")) is CompositeGraph graph &&
                graph.node(selected_graph_node_id) is CompositeGraphNode { parameter_tracks.Count: > 0 }) _refresh_inspector();
            return;
        }
        if (Layer(selected_id) != null && _documents.LayerHasKeys(document, selected_id)) _refresh_inspector();
    }
    public Image _display_preview(Image image) => _preview.display_preview(image);
    public Resource? _graph_by_id(string id) => _graphs.find_graph(document, id);
    public void _refresh_graph()
    {
        if (!graph_edit.IsInsideTree()) return; if (!graph_edit.IsNodeReady()) { Callable.From(_refresh_graph).CallDeferred(); return; }
        var graph = _graph_by_id(Text(document, "active_graph_id")); if (graph == null && document.Get("graphs").AsGodotArray().Count > 0) graph = document.Get("graphs").AsGodotArray()[0].As<Resource>();
        if (graph is CompositeGraph current)
            _graphSelection.RemoveAll(id => current.node(id) == null);
        bool busy = _refreshing;
        _refreshing = true;
        try
        {
            RefreshGraphPicker(graph);
            _graphView.Refresh(graph_edit, graph, selected_graph_node_id, _graphSelection, _selectedCommentId);
        }
        finally { _refreshing = busy; }
    }
    public void _new_graph() { var before = Snapshot(); _graphs.CreateGraph(document, "", false); mode = 1; _commit("Create node graph", before); _set_mode(1); }
    public void _open_layer_graph()
    {
        if (Layer(selected_id) is not { } layer)
        {
            status.Text = "Select a layer first.";
            return;
        }
        var kind = (CompositeLayer.Kind)layer.Get("kind").AsInt32();
        if (kind == CompositeLayer.Kind.Adjustment)
        {
            status.Text = "Edit the adjustment layer in its inspector.";
            return;
        }
        using var settings = layer.Get("settings").AsGodotDictionary();
        if (kind == CompositeLayer.Kind.Group && settings.GetValueOrDefault("pass_through", false).AsBool())
        {
            status.Text = "Switch the group to Isolated to edit its effects.";
            return;
        }
        if (layer.Get("locked").AsBool() && layer.Get("processing_graph_id").AsString().Length == 0)
        {
            status.Text = "Unlock the layer to add a processing graph.";
            return;
        }
        var before = Snapshot();
        _graphs.create_graph(document, selected_id);
        mode = 1;
        _commit("Open layer processing graph", before);
        _set_mode(1);
    }
    public void _graph_node_selected(Node node)
    {
        if (_refreshing) return;
        if (node is GraphFrame)
        {
            _selectedCommentId = node.GetMeta("composite_frame", "").AsString();
            _refresh_inspector();
            RefreshKeyframeStrip();
            return;
        }
        _selectedCommentId = "";
        selected_graph_node_id = node.GetMeta("composite_id", "").AsString();
        _graphSelection.Remove(selected_graph_node_id);
        _graphSelection.Add(selected_graph_node_id);
        _refresh_inspector(); RefreshKeyframeStrip(); _render();
    }
    public void _graph_node_deselected(Node node)
    {
        if (_refreshing) return;
        if (node is GraphFrame)
        {
            if (_selectedCommentId == node.GetMeta("composite_frame", "").AsString())
            {
                _selectedCommentId = "";
                _refresh_inspector();
                RefreshKeyframeStrip();
            }
            return;
        }
        string id = node.GetMeta("composite_id", "").AsString();
        _graphSelection.Remove(id);
        if (id != selected_graph_node_id) return;
        selected_graph_node_id = _graphSelection.Count > 0 ? _graphSelection[^1] : "";
        _refresh_inspector(); RefreshKeyframeStrip(); _render();
    }
    private void ApplyGraph(Settings result, Resource before, bool select = false)
    {
        using (result)
        {
            if (!result["changed"].AsBool())
            {
                if (before != document) before.Dispose();
                string message = result["message"].AsString();
                if (message.Length > 0) status.Text = message;
                return;
            }

            if (select)
            {
                _graphSelection.Clear();
                _selectedCommentId = "";
                selected_graph_node_id = result["selected_id"].AsString();
                if (selected_graph_node_id.Length > 0) _graphSelection.Add(selected_graph_node_id);
            }
            _commit(result["message"].AsString(), before);
        }
    }
    public void _duplicate_graph_node()
    {
        if (_graph_by_id(Text(document, "active_graph_id")) is not CompositeGraph graph) return;
        var frame = SelectedComment(graph);
        using var copy = CompositeWorkspaceGraphEdits.CopySelection(graph, frame?.members ?? GraphSelection());
        if (copy == null)
        {
            if (frame == null) return;
            var before = Snapshot();
            var duplicate = (CompositeGraphComment)frame.Duplicate(true);
            duplicate.id = Guid.NewGuid().ToString("N");
            duplicate.position += new Vector2(44, 44);
            graph.comments.Add(duplicate);
            _selectedCommentId = duplicate.id;
            _commit("Duplicate graph comment", before);
            return;
        }
        InstallGraphNodes(graph, copy, new Vector2(44, 44), "Duplicate compositing nodes", Snapshot());
    }
    public void _delete_graph_node()
    {
        if (_graph_by_id(Text(document, "active_graph_id")) is not CompositeGraph graph) return;
        if (SelectedComment(graph) is { } frame)
        {
            var before = Snapshot();
            graph.comments.Remove(frame);
            _selectedCommentId = "";
            _commit("Delete graph comment frame", before);
            return;
        }
        var nodes = GraphSelection().Where(id => graph.node(id) != null).ToArray();
        if (nodes.Length == 0) return;
        var snapshot = Snapshot();
        foreach (string id in nodes) _graphs.delete_node(graph, id).Dispose();
        _graphSelection.Clear();
        selected_graph_node_id = "";
        _commit("Delete compositing nodes", snapshot);
    }
    public void _arrange_graph_nodes()
    {
        if (_graph_by_id(Text(document, "active_graph_id")) is not CompositeGraph graph) return;
        var before = Snapshot();
        var result = _graphs.Arrange(graph);
        // ApplyGraph owns and disposes both the edit result and (on a no-op)
        // the unused history snapshot. Read the flag before transferring them.
        bool changed = result["changed"].AsBool();
        ApplyGraph(result, before);
        if (changed) Callable.From(() =>
        {
            if (GodotObject.IsInstanceValid(graph_edit) && graph_edit.IsInsideTree())
                _graphView.Frame(graph_edit, false);
        }).CallDeferred();
    }
    public void _frame_graph_selection() => _graphView.Frame(graph_edit, true);
    public void _add_graph_node(string kind) { var before = Snapshot(); var graph = _graph_by_id(Text(document, "active_graph_id")) ?? _graphs.create_graph(document, ""); ApplyGraph(_graphs.add_node(graph, kind, selected_id), before, true); }
    public string[] _graph_inputs(string kind) => _graphView.inputs(kind);
    public string[] _graph_outputs(string kind) => _graphView.outputs(kind);
    public int _port_type(string port) => _graphView.port_type(port);
    private void GraphConnection(StringName fromName, int fromPort, StringName toName, int toPort, bool connect)
    {
        var from = graph_edit.GetNodeOrNull<GraphNode>(new NodePath(fromName.ToString())); var to = graph_edit.GetNodeOrNull<GraphNode>(new NodePath(toName.ToString())); var graph = _graph_by_id(Text(document, "active_graph_id"));
        if (from == null || to == null || graph == null) return; string fromKey = "", toKey = "";
        foreach (var pair in from.GetMeta("output_ports").AsGodotDictionary()) if (pair.Value.AsInt32() == fromPort) fromKey = pair.Key.AsString();
        foreach (var pair in to.GetMeta("input_ports").AsGodotDictionary()) if (pair.Value.AsInt32() == toPort) toKey = pair.Key.AsString();
        if (fromKey.Length == 0 || toKey.Length == 0) return; var before = Snapshot(); string fromId = from.GetMeta("composite_id").AsString(), toId = to.GetMeta("composite_id").AsString();
        ApplyGraph(connect ? _graphs.connect_nodes(graph, fromId, fromKey, toId, toKey) : _graphs.disconnect_nodes(graph, fromId, fromKey, toId, toKey), before);
    }
    public void _graph_connect_request(StringName from, int fromPort, StringName to, int toPort) => GraphConnection(from, fromPort, to, toPort, true);
    public void _graph_disconnect_request(StringName from, int fromPort, StringName to, int toPort) => GraphConnection(from, fromPort, to, toPort, false);
    public void _graph_nodes_moved() { var graph = _graph_by_id(Text(document, "active_graph_id")); if (graph == null) return; if (_graphView.capture_positions(graph_edit, graph) && _graph_move_before != null) { var before = _graph_move_before; _graph_move_before = null; CommitGraphChange("Move compositing nodes", before); } }
    public void save() { if (path.Length > 0) _save_path(path); else save_as(); }
    public void save_as()
    {
        var current = document;
        var dialog = _files.save_dialog(this, FileName(Text(document, "title")) + ".tres");
        dialog.FileSelected += destination =>
        {
            dialog.QueueFree();
            if (current == document) _save_path(destination);
        };
        dialog.PopupCentered(new Vector2I(650, 440));
    }
    public void _save_path(string destination)
    {
        var native = document as CompositingDocument;
        var previous = native?.workspace_state;
        string? previousId = native?.document_id;
        if (native != null)
        {
            native.workspace_state = CaptureSavedEditorState();
            if (path.Length > 0 && !IsCurrentCompositionPath(destination))
                native.document_id = Guid.NewGuid().ToString("N");
        }
        using var result = _files.save_document(document, destination);
        status.Text = result["message"].AsString();
        if (!result["success"].AsBool())
        {
            if (native != null && previous != null && previousId != null)
            {
                native.workspace_state = previous;
                native.document_id = previousId;
            }
            return;
        }
        path = destination;
        source = destination;
        dirty = false;
        if (native != null && previousId != null) QueueSourceSaved(previousId, native.document_id, destination);
        EmitSignal(SignalName.composition_saved, destination, document);
        EmitSignal(SignalName.document_changed);
    }
    public void undo() => RestoreHistoryDocument(_history.undo(document), "Undo");
    public void redo() => RestoreHistoryDocument(_history.redo(document), "Redo");

    private void RestoreHistoryDocument(Resource? restored, string action)
    {
        if (restored == null) return;
        if (document is CompositingDocument current && restored is CompositingDocument previous)
        {
            previous.document_id = current.document_id;
            previous.workspace_state = current.workspace_state;
        }
        document = restored;
        _changed(action);
    }
}
