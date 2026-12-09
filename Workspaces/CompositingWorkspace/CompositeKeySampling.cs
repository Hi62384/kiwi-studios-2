using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

public partial class CompositingEvaluator
{
    internal CompositeBuffer? EvaluateKeyInput(Resource document, Resource graph, string id, double time)
    {
        last_error = "";
        var plan = new GraphDependencies(this, document, graph);
        if (plan.InputWire(id, "image") is not { } input) return Fail("Connect the image to the Chroma Key node first.");
        if (_graphs.validate_resource(graph) is { Length: > 0 } errors) return Fail(errors[0]);
        var result = EvalNode(document, graph, plan, input.Node, time, new(), new(), false, outputPort: input.Output);
        return last_error.Length == 0 ? result : null;
    }
}

public partial class CompositingWorkspace
{
    internal void OpenKeySampling(Resource graph, CompositeGraphNode node)
    {
        var active = document;
        string graphId = Text(graph, "id");
        double at = preview_time;
        var dialog = new ConfirmationDialog { Title = "Sample key colors", OkButtonText = "Apply colors" };
        AddChild(dialog);
        var layout = new VBoxContainer { CustomMinimumSize = new Vector2(700, 470) };
        dialog.AddChild(layout);
        var body = new HSplitContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        layout.AddChild(body);
        var monitor = new CompositeKeySampleCanvas { CustomMinimumSize = new Vector2(460, 350) };
        body.AddChild(monitor);
        var sidebar = new VBoxContainer { CustomMinimumSize = new Vector2(155, 0) };
        body.AddChild(sidebar);
        var method = new OptionButton();
        method.AddItem("Point sample");
        method.AddItem("Region sample");
        sidebar.AddChild(method);
        method.ItemSelected += index => monitor.UseRegion = index == 1;
        var append = new CheckButton { Text = "Add samples", TooltipText = "Keep existing colors and model the background using the closest sample." };
        sidebar.AddChild(append);
        sidebar.AddChild(new Label { Text = "Background colors" });
        var swatches = new ItemList { CustomMinimumSize = new Vector2(150, 90), SizeFlagsVertical = SizeFlags.ExpandFill };
        sidebar.AddChild(swatches);
        var remove = new Button { Text = "Remove color" };
        sidebar.AddChild(remove);
        var spread = new CompositeKeyChromaPlot { CustomMinimumSize = new Vector2(150, 120) };
        sidebar.AddChild(new Label { Text = "Chroma distribution" });
        sidebar.AddChild(spread);
        var detail = new Label { Text = "Loading the input frame…", AutowrapMode = TextServer.AutowrapMode.WordSmart };
        layout.AddChild(detail);
        var colors = new List<Color> { node.Sample("key_color", at, Colors.Green).AsColor() };
        var extra = node.settings.GetValueOrDefault(CompositePixelFilters.ChromaSamples, default(Variant));
        if (extra.VariantType == Variant.Type.PackedColorArray)
            colors.AddRange(extra.AsColorArray().Take(CompositePixelFilters.MaximumChromaSamples - 1));
        append.SetPressedNoSignal(colors.Count > 1);
        var defaults = new HBoxContainer();
        sidebar.AddChild(defaults);
        foreach (var (label, color) in new[] { ("Green", new Color(0, 1, 0)), ("Blue", Colors.Blue) })
        {
            var button = new Button { Text = label, Modulate = color.Lightened(.65f) };
            defaults.AddChild(button);
            button.Pressed += () =>
            {
                colors.Clear();
                colors.Add(color);
                RefreshColors();
            };
        }
        void RefreshColors()
        {
            swatches.Clear();
            foreach (Color color in colors)
            {
                int index = swatches.AddItem("#" + color.Clamp().ToHtml(false));
                swatches.SetItemCustomBgColor(index, color.Clamp());
                swatches.SetItemCustomFgColor(index, color.Luminance > .48f ? Colors.Black : Colors.White);
            }
            remove.Disabled = colors.Count <= 1;
            spread.Selected = colors.Select(color => color.SrgbToLinear()).ToArray();
            spread.QueueRedraw();
        }
        monitor.Sampled += color =>
        {
            if (!append.ButtonPressed) colors.Clear();
            if (colors.Count >= CompositePixelFilters.MaximumChromaSamples)
            {
                detail.Text = "Remove a color to add another sample.";
                return;
            }
            colors.Add(color.LinearToSrgb());
            detail.Text = $"{colors.Count} background color{(colors.Count == 1 ? "" : "s")}";
            RefreshColors();
        };
        remove.Pressed += () =>
        {
            var selected = swatches.GetSelectedItems();
            if (selected.Length == 0 || colors.Count <= 1) return;
            colors.RemoveAt(selected[0]);
            RefreshColors();
        };
        RefreshColors();
        var sampler = new CompositingEvaluator { SceneRenderer = evaluator.SceneRenderer };
        var retry = new Timer { WaitTime = .18 };
        dialog.AddChild(retry);
        void ReadFrame()
        {
            if (document != active) { dialog.QueueFree(); return; }
            using var prep = new CompositeWorkspacePreview();
            using var preview = prep.Prepare(active, 720, draft: true, quality: CompositeSceneRenderHost.Quality.Fast);
            var candidate = _graphs.find_graph(preview, graphId);
            using var evaluated = candidate == null ? null : sampler.EvaluateKeyInput(preview, candidate, node.id, at);
            if (evaluated?.image is not { } input)
            {
                detail.Text = sampler.last_error.Length == 0 ? "The key input is unavailable." : sampler.last_error;
                if (!CompositeSceneRenderHost.Pending(sampler.last_error)) retry.Stop();
                return;
            }
            retry.Stop();
            using var original = input;
            using var owned = (Image)input.Duplicate();
            if (owned.HasMipmaps()) owned.ClearMipmaps();
            var extent = CompositeFootageGeometry.Fit(owned.GetSize(), 360_000);
            if (owned.GetSize() != extent) owned.Resize(extent.X, extent.Y, Image.Interpolation.Bilinear);
            monitor.Aspect = evaluated.pixel_aspect_ratio;
            using var filters = new CompositePixelFilters();
            var normalized = filters.normalize(owned, evaluated.color_space == "srgb",
                evaluated.alpha_association == "premultiplied");
            monitor.Source = normalized;
            using var displayed = prep.display_preview(normalized);
            monitor.Preview = ImageTexture.CreateFromImage(displayed);
            monitor.QueueRedraw();
            spread.Distribution = monitor.Distribution();
            spread.QueueRedraw();
            dialog.GetOkButton().Disabled = false;
            detail.Text = $"Input frame · {at:F3} s";
            sampler.clear_cache();
        }
        retry.Timeout += ReadFrame;
        dialog.GetOkButton().Disabled = true;
        dialog.Confirmed += () =>
        {
            if (document == active && _graph_by_id(graphId) is CompositeGraph current && current.node(node.id) == node && colors.Count > 0)
            {
                var before = Snapshot();
                if (node.parameter_tracks.ContainsKey("key_color")) node.SetKey("key_color", at, colors[0]);
                else node.settings["key_color"] = colors[0];
                node.settings[CompositePixelFilters.ChromaSamples] = colors.Skip(1).ToArray();
                _commit("Sample chroma key colors", before);
            }
            dialog.QueueFree();
        };
        dialog.Canceled += dialog.QueueFree;
        dialog.CloseRequested += dialog.QueueFree;
        dialog.TreeExiting += () =>
        {
            sampler.clear_cache();
            sampler.Dispose();
        };
        dialog.PopupCentered(new Vector2I(760, 510));
        retry.Start();
        ReadFrame();
    }
}

internal partial class CompositeKeySampleCanvas : Control
{
    internal bool UseRegion;
    internal float Aspect = 1;
    internal Image? Source;
    internal Texture2D? Preview;
    internal Action<Color>? Sampled;
    private Vector2? _start;
    private Vector2 _end;
    private static readonly Color Stroke = new("#79ebd4");

    private Rect2 Picture
    {
        get
        {
            if (Preview == null) return new Rect2(Vector2.Zero, Size);
            float par = float.IsFinite(Aspect) && Aspect > 0 ? Aspect : 1;
            var extent = Preview.GetSize() * new Vector2(par, 1);
            var display = extent * Math.Min(Size.X / extent.X, Size.Y / extent.Y);
            return new Rect2((Size - display) / 2, display);
        }
    }

    public override void _Draw()
    {
        DrawRect(new Rect2(Vector2.Zero, Size), new Color("#111820"));
        if (Preview != null) DrawTextureRect(Preview, Picture, false);
        if (_start is { } start && UseRegion)
        {
            var box = new Rect2(start, _end - start).Abs();
            DrawRect(box, new Color(Stroke, .17f));
            DrawRect(box, Stroke, false, 1);
        }
    }

    public override void _GuiInput(InputEvent input)
    {
        if (Source == null) return;
        var picture = Picture;
        if (input is InputEventMouseButton { ButtonIndex: MouseButton.Left } mouse)
        {
            if (mouse.Pressed)
            {
                if (!picture.HasPoint(mouse.Position)) return;
                _start = _end = mouse.Position;
            }
            else if (_start is { } start)
            {
                _start = null;
                _end = mouse.Position.Clamp(picture.Position, picture.End);
                var a = (start - picture.Position) / picture.Size;
                var b = (_end - picture.Position) / picture.Size;
                if (ReadColor(a, b, UseRegion) is { } value) Sampled?.Invoke(value);
            }
            else return;
        }
        else if (input is InputEventMouseMotion motion && _start != null)
            _end = motion.Position.Clamp(picture.Position, picture.End);
        else return;
        QueueRedraw();
        AcceptEvent();
    }

    private Color At(Vector2 uv)
    {
        var extent = Source!.GetSize();
        var point = (Vector2I)(uv * (Vector2)extent);
        return Source.GetPixel(Math.Clamp(point.X, 0, extent.X - 1), Math.Clamp(point.Y, 0, extent.Y - 1));
    }

    private Color? ReadColor(Vector2 first, Vector2 last, bool region)
    {
        if (!region)
        {
            var pixel = At(first);
            return Valid(pixel) ? pixel : null;
        }
        var colors = new List<Color>(64);
        for (int y = 0; y < 8; y++)
        for (int x = 0; x < 8; x++)
        {
            var pixel = At(first + (last - first) * new Vector2((x + .5f) / 8, (y + .5f) / 8));
            if (Valid(pixel)) colors.Add(pixel);
        }
        if (colors.Count == 0) return null;
        float Median(Func<Color, float> channel) => colors.Select(channel).Order().ElementAt(colors.Count / 2);
        return new Color(Median(color => color.R), Median(color => color.G), Median(color => color.B), 1);
    }

    internal Color[] Distribution()
    {
        var colors = new List<Color>();
        for (int y = 0; y < 18; y++)
        for (int x = 0; x < 24; x++)
        {
            var color = At(new Vector2((x + .5f) / 24, (y + .5f) / 18));
            if (Valid(color)) colors.Add(color);
        }
        return colors.ToArray();
    }

    public override void _ExitTree()
    {
        Source?.Dispose();
        Preview?.Dispose();
    }

    private static bool Valid(Color color) =>
        color.A > .01f && float.IsFinite(color.R) && float.IsFinite(color.G) && float.IsFinite(color.B);
}

internal partial class CompositeKeyChromaPlot : Control
{
    internal Color[] Distribution = Array.Empty<Color>();
    internal Color[] Selected = Array.Empty<Color>();

    private Vector2 PositionFor(Color color)
    {
        float total = Math.Max(.00001f, color.R + color.G + color.B);
        var opponent = new Vector2((color.R - color.G) / total, (color.B - color.G) / total);
        return (Vector2.One + opponent.Clamp(-Vector2.One, Vector2.One)) * Size / 2;
    }

    public override void _Draw()
    {
        DrawRect(new Rect2(Vector2.Zero, Size), new Color("#17222b"));
        foreach (var color in Distribution) DrawCircle(PositionFor(color), 1.5f, new Color(color.LinearToSrgb().Clamp(), .55f));
        foreach (var color in Selected)
        {
            var point = PositionFor(color).Clamp(Vector2.One * 5, Size - Vector2.One * 5);
            DrawCircle(point, 5, Colors.White);
            DrawCircle(point, 3.5f, color.LinearToSrgb().Clamp());
        }
    }
}
