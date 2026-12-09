using Godot;

public partial class CompositingWorkspace
{
    private CompositeShotInspection _shotInspection = null!;

    private void SetUpShotInspection(HBoxContainer tools)
    {
        _shotInspection = new CompositeShotInspection((Control)image_view.GetParent(), image_view, tools, _render);
        _navigation.LayoutChanged += _shotInspection.Refresh;
    }

    private void RenderShotInspection(Resource preview, CompositingEvaluator.PreviewMetrics evaluation, Vector2I canvas)
    {
        var selected = _shotInspection.Current;
        using var frame = evaluator.InspectShot(preview, selected_id, selected_graph_node_id, preview_time, selected, out var overlay);
        var details = evaluation.Describe(frame, Text(preview, "active_graph_id"), selected_graph_node_id);
        status.TooltipText = overlay == null ? details : overlay.Summary + "\n\n" + details;
        _shotInspection.Show(overlay);
        if (frame?.image is not { } image)
        {
            UpdatePixelSource(null);
            _comparison.Inspect(null);
            if (_scopesPanel.Visible) _scopes.SetFrame(null);
            _signalChecks.Text = evaluator.last_error;
            status.Text = evaluator.last_error;
            return;
        }
        using var ownedImage = image;
        bool depth = frame.channel_layout == "depth", motion = frame.channel_layout == "motion_xy";
        bool normals = frame.channel_layout == "normal_roughness";
        bool matte = frame.channel_layout == "mask_coverage" || frame.channel_layout == "mask";
        bool data = frame.color_space == "data";
        bool ids = frame.channel_layout == CompositeObjectIds.Layout || frame.channel_layout == CompositeMaterialIds.Layout;
        using var display = depth ? _preview.display_depth(image) : motion ? _preview.display_motion(image) :
            normals ? _preview.display_normals(image) : matte ? _preview.DisplayChannel(image, 1) :
            ids ? _preview.display_preview(image) : _preview.DisplayColor(frame, preview);
        if (frame.coordinate_domain == "source") _navigation.SetRasterPixelAspect(frame.pixel_aspect_ratio);
        _comparison.Inspect(ImageTexture.CreateFromImage(display));
        if (_signalChecks.IsVisibleInTree()) _signalChecks.Text = CompositeSignalChecks.Describe(frame, preview);
        if (_scopes.IsVisibleInTree())
        {
            using var settings = preview.Get("output_color_settings").AsGodotDictionary();
            _scopes.SetFrame(data || matte ? null : image, settings.GetValueOrDefault("hdr_white", 203f).AsSingle(),
                frame.color_space == "srgb");
        }
        if (_scopesPanel.IsVisibleInTree() && _scopeMode.Selected == (int)CompositeScopes.Mode.PixelInspector)
            UpdatePixelSource(frame, display, image.GetSize(), canvas);
        else UpdatePixelSource(null);
        string brief = overlay?.Summary.Split('\n', 2)[0] ?? frame.InputInterpretation.Split('\n', 2)[0];
        status.Text = brief.Length == 0 ? _shotInspection.Label : _shotInspection.Label + " · " + brief;
    }
}
