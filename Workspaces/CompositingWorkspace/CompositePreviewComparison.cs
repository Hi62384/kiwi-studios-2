using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

internal sealed class CompositePreviewComparison
{
    private const string WipeShader = """
        shader_type canvas_item;
        render_mode unshaded;
        uniform sampler2D reference_frame : filter_linear, repeat_disable;
        uniform float divider : hint_range(0.0, 1.0) = 0.5;
        uniform bool difference = false;

        void fragment() {
            vec4 live = texture(TEXTURE, UV);
            vec4 before = texture(reference_frame, UV);
            if (difference) {
                vec3 delta = abs(live.rgb * live.a - before.rgb * before.a);
                COLOR = vec4(clamp(delta * 3.0 + vec3(abs(live.a - before.a)) * 0.5, vec3(0.0), vec3(1.0)), 1.0);
            } else {
                vec4 frame = mix(live, before, step(UV.x, divider));
                float rule = 1.0 - smoothstep(0.0, max(fwidth(UV.x), 0.00001), abs(UV.x - divider));
                float line = divider > 0.0 && divider < 1.0 ? rule * 0.8 : 0.0;
                COLOR = mix(frame, vec4(0.8, 0.92, 1.0, 1.0), line);
            }
        }
        """;

    private readonly TextureRect _viewer;
    private readonly HBoxContainer _panel;
    private readonly Button _capture, _clear;
    private readonly OptionButton _mode;
    private readonly HSlider _wipe;
    private readonly ShaderMaterial _material;
    private readonly Action? _layout;
    private Texture2D? _current, _reference, _original;
    private bool _ready;
    private bool _footageMode;
    private bool _inspecting;
    private Texture2D? _inspection;
    internal bool NeedsOriginal => _mode.Selected >= 4;
    internal bool OriginalOnly => _mode.Selected == 4;
    internal bool PreviousFrame => _mode.Selected == 7;
    internal bool ShowsCurrentFrame => _ready && _viewer.Texture == _current && _viewer.Material == null;

    internal CompositePreviewComparison(TextureRect viewer, HBoxContainer panel, Action? layout = null, Action? render = null)
    {
        _viewer = viewer;
        _panel = panel;
        _layout = layout;
        using var shader = new Shader { Code = WipeShader };
        _material = new ShaderMaterial { Shader = shader };
        _capture = new Button { Text = "Capture A", Name = "CapturePreviewA",
            TooltipText = "Freeze a reference of the current preview and compare it against later edits." };
        _mode = new OptionButton { Name = "ComparePreviewMode" };
        _mode.AddItem("Live B");
        _mode.AddItem("Reference A");
        _mode.AddItem("Wipe A / B");
        _mode.AddItem("Difference A / B");
        _mode.AddItem("Original footage");
        _mode.AddItem("Footage wipe");
        _mode.AddItem("Footage difference");
        _mode.AddItem("Previous frame difference");
        _wipe = new HSlider
        {
            Name = "ComparePreviewWipe", MinValue = 0, MaxValue = 1, Step = .005, Value = .5,
            CustomMinimumSize = new Vector2(72, 0), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter, TooltipText = "Reference on the left and live preview on the right."
        };
        _clear = new Button { Text = "Clear A", Name = "ClearPreviewA" };
        panel.AddChild(_capture);
        panel.AddChild(_mode);
        panel.AddChild(_wipe);
        panel.AddChild(_clear);
        _capture.Pressed += () =>
        {
            if (!_ready || _current == null) return;
            _reference = _current;
            _mode.Select(2);
            ModeChanged();
        };
        _clear.Pressed += () =>
        {
            _reference = null;
            if (_mode.Selected is 1 or 2 or 3) _mode.Select(0);
            ModeChanged();
        };
        void ModeChanged()
        {
            bool renderRequired = _footageMode || NeedsOriginal;
            _footageMode = NeedsOriginal;
            Apply();
            if (renderRequired) render?.Invoke();
        }
        _mode.ItemSelected += _ => ModeChanged();
        _wipe.ValueChanged += position => _material.SetShaderParameter("divider", position);
        panel.TreeExiting += _material.Dispose;
        Apply();
    }

    internal void TogglePanel() => _panel.Visible = !_panel.Visible;

    internal void Update(Texture2D? current, bool ready, Texture2D? original = null)
    {
        _inspecting = false;
        _inspection = null;
        if (current != null) _current = current;
        _original = original;
        _ready = ready;
        Apply();
    }

    internal void Inspect(Texture2D? image)
    {
        _inspecting = true;
        _inspection = image;
        Apply();
    }

    internal void Restore(Settings state)
    {
        _current = null;
        _original = null;
        _inspection = null;
        _inspecting = false;
        _ready = false;
        _reference = state.TryGetValue("comparison_reference", out var value) && value.VariantType == Variant.Type.Object
            ? value.AsGodotObject() as Texture2D : null;
        int savedMode = Mathf.Clamp(state.GetValueOrDefault("comparison_mode", 0).AsInt32(), 0, _mode.ItemCount - 1);
        _mode.Select(_reference == null && savedMode is (1 or 2 or 3) ? 0 : savedMode);
        _footageMode = NeedsOriginal;
        _wipe.Value = Mathf.Clamp(state.GetValueOrDefault("comparison_wipe", .5).AsDouble(), 0, 1);
        _panel.Visible = state.GetValueOrDefault("comparison_open", false).AsBool();
        Apply();
    }

    internal void Capture(Settings state)
    {
        if (_reference != null) state["comparison_reference"] = _reference;
        state["comparison_mode"] = _mode.Selected;
        state["comparison_wipe"] = _wipe.Value;
        state["comparison_open"] = _panel.Visible;
    }

    private void Apply()
    {
        _mode.Disabled = _inspecting;
        _capture.Disabled = _inspecting || !_ready;
        _clear.Disabled = _reference == null;
        if (_inspecting)
        {
            _wipe.Visible = false;
            _viewer.Material = null;
            _viewer.Texture = _inspection;
            _layout?.Invoke();
            return;
        }
        for (int i = 1; i <= 3; i++) _mode.SetItemDisabled(i, _reference == null);
        int mode = _mode.Selected;
        Texture2D? compare = NeedsOriginal ? _original : _reference;
        bool wipe = compare != null && mode is 2 or 5;
        bool difference = compare != null && mode is 3 or 6 or 7;
        _wipe.Visible = wipe;
        _viewer.Texture = (mode is 1 or 4) && compare != null ? compare : _current;
        _viewer.Material = wipe || difference ? _material : null;
        _material.SetShaderParameter("reference_frame", wipe || difference ? Variant.From(compare!) : default);
        _material.SetShaderParameter("difference", difference);
        if (wipe) _material.SetShaderParameter("divider", _wipe.Value);
        _layout?.Invoke();
    }
}
