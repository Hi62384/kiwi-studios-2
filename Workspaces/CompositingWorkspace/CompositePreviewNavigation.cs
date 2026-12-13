using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

internal sealed class CompositePreviewNavigation
{
    internal enum Source { Auto, Composition, Layer, Graph }
    internal enum Backdrop { Checker, Black, White, Custom, Image, Video, None }

    private const string CheckerShader = """
        shader_type canvas_item;
        render_mode unshaded;
        void fragment() {
            vec2 cell = floor(FRAGCOORD.xy / 10.0);
            float shade = mod(cell.x + cell.y, 2.0);
            COLOR = vec4(mix(vec3(0.12, 0.155, 0.19), vec3(0.19, 0.23, 0.27), shade), 1.0);
        }
        """;

    private readonly Control _bounds;
    private readonly TextureRect _image;
    private readonly ColorRect _background;
    private readonly TextureRect _backdropMedia;
    private readonly ShaderMaterial _checkerMaterial;
    private readonly Label _zoomLabel;
    private readonly Button _actualPixels;
    private readonly MenuButton _checker;
    private readonly OptionButton _channels;
    private readonly OptionButton _source;
    private readonly OptionButton _quality;
    private float _scale = 1;
    private Vector2 _pan;
    private float _pixelAspect = 1;
    private bool _fit = true, _dragging;
    internal event Action<Vector2?>? PreviewPointer;
    internal event Action? LayoutChanged;
    internal event Action<Backdrop>? BackdropRequested;
    internal Backdrop BackdropMode { get; private set; }
    internal string BackdropPath { get; private set; } = "";
    internal Color BackdropColor { get; private set; } = new("#30333f");
    internal bool FullResolution { get; private set; }
    internal int Channel => _channels.Selected is >= 0 and <= 4 ? _channels.Selected : 0;
    internal bool MatteDifference => _channels.Selected == 7;
    internal CompositePixelFilters.KeyView KeyView => _channels.Selected switch
    {
        5 => CompositePixelFilters.KeyView.Distance,
        6 => CompositePixelFilters.KeyView.Spill,
        8 => CompositePixelFilters.KeyView.Uncertainty,
        _ => CompositePixelFilters.KeyView.Color
    };
    internal bool Draft => !FullResolution && _quality.Selected == 0;
    internal int PreviewAxis => _quality.Selected switch { 0 => 512, 2 => 2048, _ => 1024 };
    internal CompositeSceneRenderHost.Quality SceneQuality => FullResolution || _quality.Selected == 2
        ? CompositeSceneRenderHost.Quality.Detailed : Draft
            ? CompositeSceneRenderHost.Quality.Fast : CompositeSceneRenderHost.Quality.Balanced;
    internal Source PreviewSource => (Source)_source.Selected;

    internal CompositePreviewNavigation(Control bounds, TextureRect image, HBoxContainer bar,
        Action refresh, Action<int> stepFrame)
    {
        _bounds = bounds;
        _image = image;
        using var checkerShader = new Shader { Code = CheckerShader };
        _checkerMaterial = new ShaderMaterial { Shader = checkerShader };
        _background = new ColorRect
        {
            Name = "CompositeTransparencyChecker", MouseFilter = Control.MouseFilterEnum.Ignore, Material = _checkerMaterial
        };
        bounds.AddChild(_background);
        bounds.MoveChild(_background, 0);
        _background.TreeExiting += _checkerMaterial.Dispose;
        _backdropMedia = new TextureRect
        {
            Name = "CompositeBackdropMedia", MouseFilter = Control.MouseFilterEnum.Ignore,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered
        };
        bounds.AddChild(_backdropMedia);
        bounds.MoveChild(_backdropMedia, 1);
        Button Add(string label, string hint, Action action, string name)
        {
            var button = new Button { Text = label, TooltipText = hint, Name = name };
            bar.AddChild(button);
            button.Pressed += action;
            return button;
        }
        Add("Fit", "Fit the frame in the viewer. Scroll to zoom and drag with the middle mouse button to pan.", () =>
        {
            _pan = Vector2.Zero;
            _fit = true;
            bool changed = FullResolution;
            FullResolution = false;
            if (changed) refresh();
            Layout();
        }, "FitCompositePreview");
        Add("−", "Zoom out", () => Zoom(.8f, _bounds.Size / 2), "ZoomOutCompositePreview");
        Add("+", "Zoom in", () => Zoom(1.25f, _bounds.Size / 2), "ZoomInCompositePreview");
        _actualPixels = Add("1:1", "Render at composition resolution and show each pixel at its actual size.", () =>
        {
            _fit = false;
            _scale = 1;
            _pan = Vector2.Zero;
            bool changed = !FullResolution;
            FullResolution = true;
            if (changed) refresh();
            Layout();
        }, "ActualPixelsCompositePreview");
        _zoomLabel = new Label { Name = "CompositePreviewZoom", CustomMinimumSize = new Vector2(52, 0) };
        bar.AddChild(_zoomLabel);
        _source = new OptionButton { Name = "CompositePreviewSource",
            TooltipText = "Auto follows the current Layers or Nodes view. Choose a source to keep that output visible while you work." };
        foreach (string source in new[] { "Auto", "Composition", "Selected layer", "Graph output" }) _source.AddItem(source);
        bar.AddChild(_source);
        _source.ItemSelected += _ => refresh();
        _channels = new OptionButton { Name = "CompositePreviewChannel", TooltipText = "Inspect the preview color or a single channel." };
        foreach (string channel in new[] { "Color", "Alpha", "Red", "Green", "Blue", "Chroma distance", "Spill region", "Matte difference", "Key uncertainty" }) _channels.AddItem(channel);
        bar.AddChild(_channels);
        _channels.ItemSelected += _ => refresh();
        _quality = new OptionButton { Name = "CompositePreviewQuality" };
        _quality.AddItem("Fast");
        _quality.AddItem("Balanced");
        _quality.AddItem("Detailed");
        var qualityMenu = _quality.GetPopup();
        qualityMenu.SetItemTooltip(0, "512 px preview, simplified shadows and reflections, and fewer temporal samples.");
        qualityMenu.SetItemTooltip(1, "1024 px preview with depth-aware reflections and interactive motion blur sampling.");
        qualityMenu.SetItemTooltip(2, "Up to 2048 px with antialiasing, higher-quality depth edges, and the full authored motion blur sample range.");
        _quality.Select(1);
        bar.AddChild(_quality);
        _quality.ItemSelected += _ =>
        {
            FullResolution = false;
            _quality.TooltipText = qualityMenu.GetItemTooltip(_quality.Selected);
            refresh();
        };
        _quality.TooltipText = qualityMenu.GetItemTooltip(_quality.Selected);
        _checker = new MenuButton
        {
            Name = "ToggleCompositeChecker", Text = "Background ▾",
            TooltipText = "Change the background under the preview's transparency."
        };
        bar.AddChild(_checker);
        var backdrops = _checker.GetPopup();
        foreach (var (mode, label) in new[]
        {
            (Backdrop.Checker, "Checkerboard"), (Backdrop.Black, "Black"), (Backdrop.White, "White"),
            (Backdrop.Custom, "Custom color…"), (Backdrop.Image, "Replacement image…"),
            (Backdrop.Video, "Replacement video…"), (Backdrop.None, "None")
        }) backdrops.AddRadioCheckItem(label, (int)mode);
        backdrops.AboutToPopup += () =>
        {
            for (int i = 0; i < backdrops.ItemCount; i++)
                backdrops.SetItemChecked(i, backdrops.GetItemId(i) == (int)BackdropMode);
        };
        backdrops.IdPressed += id =>
        {
            var mode = (Backdrop)id;
            if (mode is Backdrop.Custom or Backdrop.Image or Backdrop.Video) BackdropRequested?.Invoke(mode);
            else { SetBackdrop(mode); refresh(); }
        };
        bar.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        Add("◀│", "Previous frame", () => stepFrame(-1), "PreviousCompositeFrame");
        Add("│▶", "Next frame", () => stepFrame(1), "NextCompositeFrame");
        _bounds.Resized += Layout;
        _bounds.GuiInput += Input;
        _bounds.MouseExited += () => PreviewPointer?.Invoke(null);
        Layout();
    }

    internal void Layout()
    {
        if (_image.Texture == null)
        {
            _background.Hide();
            _backdropMedia.Hide();
            _zoomLabel.Text = "—";
            PreviewPointer?.Invoke(null);
            LayoutChanged?.Invoke();
            return;
        }
        var pixels = DisplaySize();
        if (_fit) _scale = Math.Max(.001f, Math.Min(_bounds.Size.X / pixels.X, _bounds.Size.Y / pixels.Y));
        _image.Size = pixels * _scale;
        _image.Position = (_bounds.Size - _image.Size) / 2 + _pan;
        _background.Position = _image.Position;
        _background.Size = _image.Size;
        _background.Material = BackdropMode == Backdrop.Checker ? _checkerMaterial : null;
        _background.Color = BackdropMode switch
        {
            Backdrop.Black or Backdrop.Image or Backdrop.Video => Colors.Black,
            Backdrop.Custom => BackdropColor,
            _ => Colors.White
        };
        _background.Visible = BackdropMode != Backdrop.None;
        _backdropMedia.Position = _image.Position;
        _backdropMedia.Size = _image.Size;
        _backdropMedia.Visible = (BackdropMode is Backdrop.Image or Backdrop.Video) && _backdropMedia.Texture != null;
        _image.TextureFilter = FullResolution && Mathf.IsEqualApprox(_scale, 1) ? CanvasItem.TextureFilterEnum.Nearest : CanvasItem.TextureFilterEnum.Linear;
        _zoomLabel.Text = Mathf.RoundToInt(_scale * 100) + "%";
        _actualPixels.Modulate = FullResolution ? new Color("98eed5") : Colors.White;
        RefreshPreviewPointer();
        LayoutChanged?.Invoke();
    }

    internal void SetBackdrop(Backdrop mode, string path = "", Color? color = null)
    {
        if (BackdropMode != mode || BackdropPath != path) _backdropMedia.Texture = null;
        BackdropMode = mode;
        BackdropPath = path;
        if (color is { } tint) BackdropColor = new Color(tint, 1);
        Layout();
    }

    internal void SetBackdropTexture(Texture2D? texture)
    {
        if (_backdropMedia.Texture == texture) return;
        _backdropMedia.Texture = texture;
        _backdropMedia.Visible = _image.Texture != null && texture != null && (BackdropMode is Backdrop.Image or Backdrop.Video);
    }

    private void RefreshPreviewPointer()
    {
        if (PreviewPointer == null) return;
        var pointer = _bounds.GetLocalMousePosition();
        if (_image.Texture == null || !new Rect2(Vector2.Zero, _bounds.Size).HasPoint(pointer) ||
            !new Rect2(_image.Position, _image.Size).HasPoint(pointer))
        {
            PreviewPointer(null);
            return;
        }
        PreviewPointer((pointer - _image.Position) / _image.Size);
    }

    private Vector2 DisplaySize() => _image.Texture!.GetSize() * new Vector2(FullResolution ? 1 : _pixelAspect, 1);

    internal void SetCanvas(Vector2I size, float pixelAspect)
    {
        SetRasterPixelAspect(pixelAspect);
        bool fits = CompositingEvaluator.SupportsFullPreview(size);
        _actualPixels.Disabled = !fits;
        _actualPixels.TooltipText = fits ? "Render at composition resolution and show each pixel at its actual size."
            : "This canvas exceeds the full-resolution preview budget. Use Fit or zoom the preview.";
        if (!fits) FullResolution = false;
    }

    internal void SetRasterPixelAspect(float pixelAspect) =>
        _pixelAspect = float.IsFinite(pixelAspect) && pixelAspect > 0 ? pixelAspect : 1;

    private void Zoom(float factor, Vector2 pointer)
    {
        if (_image.Texture == null) return;
        var point = (pointer - _image.Position) / _scale;
        _fit = false;
        _scale = Math.Clamp(_scale * factor, .05f, 12);
        _pan = pointer - point * _scale - (_bounds.Size - DisplaySize() * _scale) / 2;
        Layout();
    }

    private void Input(InputEvent value)
    {
        if (value is InputEventMouseButton mouse)
        {
            if (mouse.Pressed && mouse.ButtonIndex is MouseButton.WheelUp or MouseButton.WheelDown)
            {
                Zoom(mouse.ButtonIndex == MouseButton.WheelUp ? 1.15f : 1f / 1.15f, mouse.Position);
                _bounds.AcceptEvent();
            }
            else if (mouse.ButtonIndex == MouseButton.Middle)
            {
                _dragging = mouse.Pressed;
                _bounds.AcceptEvent();
            }
        }
        else if (value is InputEventMouseMotion movement && _dragging)
        {
            if ((movement.ButtonMask & MouseButtonMask.Middle) == 0) { _dragging = false; return; }
            _pan += movement.Relative;
            Layout();
            _bounds.AcceptEvent();
        }
        else if (value is InputEventMouseMotion)
            RefreshPreviewPointer();
    }

    internal void Restore(Settings state)
    {
        FullResolution = state.GetValueOrDefault("preview_pixels", false).AsBool();
        _fit = state.GetValueOrDefault("preview_fit", true).AsBool();
        _scale = Mathf.Clamp(state.GetValueOrDefault("preview_scale", 1).AsSingle(), .001f, 12);
        _pan = state.GetValueOrDefault("preview_pan", Vector2.Zero).AsVector2();
        _channels.Select(Mathf.Clamp(state.GetValueOrDefault("preview_channel", 0).AsInt32(), 0, _channels.ItemCount - 1));
        _source.Select(Mathf.Clamp(state.GetValueOrDefault("preview_source", 0).AsInt32(), 0, 3));
        _quality.Select(Mathf.Clamp(state.GetValueOrDefault("preview_quality", 1).AsInt32(), 0, 2));
        _quality.TooltipText = _quality.GetPopup().GetItemTooltip(_quality.Selected);
        var fallback = state.GetValueOrDefault("preview_checker", true).AsBool() ? Backdrop.Checker : Backdrop.None;
        var mode = (Backdrop)Math.Clamp(state.GetValueOrDefault("preview_backdrop", (int)fallback).AsInt32(), 0, (int)Backdrop.None);
        SetBackdrop(mode, state.GetValueOrDefault("preview_backdrop_path", "").AsString(),
            state.GetValueOrDefault("preview_backdrop_color", new Color("#30333f")).AsColor());
        _dragging = false;
        Layout();
    }

    internal void Capture(Settings state)
    {
        state["preview_pixels"] = FullResolution;
        state["preview_fit"] = _fit;
        state["preview_scale"] = _scale;
        state["preview_pan"] = _pan;
        state["preview_channel"] = _channels.Selected;
        state["preview_source"] = _source.Selected;
        state["preview_quality"] = _quality.Selected;
        state["preview_checker"] = BackdropMode == Backdrop.Checker;
        state["preview_backdrop"] = (int)BackdropMode;
        state["preview_backdrop_path"] = BackdropPath;
        state["preview_backdrop_color"] = BackdropColor;
    }
}
