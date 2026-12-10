using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

// A bounded view of one density influence, including its local mask.
internal partial class FogFieldSlicePreview : Window
{
    private readonly FogFieldOperations _fields = new();
    private readonly ActorAnimationOperations _animation = new();
    private ActorTimeline? _model;
    private ActorData? _actor;
    private ActorObjectData? _field;
    private OptionButton _axis = null!;
    private OptionButton _view = null!;
    private HSlider _depth = null!;
    private TextureRect _image = null!;
    private Label _status = null!;
    private Timer _refresh = null!;
    private Callable _changed;
    internal Image? Snapshot { get; private set; }
    private double _lastTime = double.NaN;

    public override void _Process(double delta)
    {
        if (!IsInstanceValid(_actor) || !IsInstanceValid(_refresh)) return;
        double time = _actor!.animation_time;
        if (double.IsFinite(time) && time != _lastTime)
        {
            _lastTime = time;
            if (_refresh.IsStopped()) _refresh.Start();
        }
    }

    internal void Open(Control parent, ActorTimeline model, ActorData actor, ActorObjectData field)
    {
        _model = model; _actor = actor; _field = field;
        Title = "Fog field slice";
        MinSize = new Vector2I(360, 360);
        parent.AddChild(this);
        var column = new VBoxContainer();
        AddChild(column);
        column.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        var row = new HBoxContainer();
        column.AddChild(row);
        _view = new OptionButton { Name = "FogFieldSliceView", TooltipText = "Preview the selected field or the combined density influences." };
        _view.AddItem("Selected field");
        _view.AddItem("Combined fields");
        row.AddChild(_view);
        _axis = new OptionButton { Name = "FogFieldSliceAxis" };
        foreach (string name in new[] { "YZ · X depth", "XZ · Y depth", "XY · Z depth" }) _axis.AddItem(name);
        _axis.Select(2);
        row.AddChild(_axis);
        _depth = new HSlider { Name = "FogFieldSliceDepth", MinValue = 0, MaxValue = 1, Step = .01, Value = .5, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, TooltipText = "Slice depth" };
        row.AddChild(_depth);
        _image = new TextureRect { Name = "FogFieldSliceImage", ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, SizeFlagsVertical = Control.SizeFlags.ExpandFill, TextureFilter = CanvasItem.TextureFilterEnum.Nearest };
        column.AddChild(_image);
        _status = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        column.AddChild(_status);
        _refresh = new Timer { OneShot = true, WaitTime = .12 };
        AddChild(_refresh);
        _refresh.Timeout += Refresh;
        _view.ItemSelected += _ => _refresh.Start();
        _axis.ItemSelected += _ => _refresh.Start();
        _depth.ValueChanged += _ => _refresh.Start();
        _changed = Callable.From(() => { if (IsInsideTree() && !IsQueuedForDeletion() && _refresh.IsStopped()) _refresh.Start(); });
        model.Connect("changed", _changed);
        TreeExiting += () => { if (IsInstanceValid(model) && model.IsConnected("changed", _changed)) model.Disconnect("changed", _changed); Snapshot?.Dispose(); Snapshot = null; };
        CloseRequested += QueueFree;
        Refresh();
        PopupCentered(new Vector2I(520, 520));
    }

    private void Refresh()
    {
        if (!IsInstanceValid(_model) || !IsInstanceValid(_actor) || !IsInstanceValid(_field) ||
            !_model!.actors.Contains(_actor!) || _animation.path_to_object(_actor!, _field!).Length == 0)
        { QueueFree(); return; }
        var path = _animation.path_to_object(_actor!, _field!);
        double time = _actor!.animation_time;
        using var sampledActor = double.IsFinite(time) ? _animation.sampled_values(_actor, time) : null;
        Variant current = sampledActor != null ? Variant.From(sampledActor) : default;
        foreach (string segment in path)
        {
            if (current.VariantType == Variant.Type.Object && current.AsGodotObject() is ActorObjectReference reference)
            {
                var resolved = _animation.resolve_reference(reference);
                current = resolved != null ? Variant.From(resolved) : default;
            }
            if (current.VariantType == Variant.Type.Object && current.AsGodotObject() is ActorObjectData data)
                current = data.values;
            if (current.VariantType != Variant.Type.Dictionary) { current = default; break; }
            current = current.AsGodotDictionary().GetValueOrDefault(segment, default);
        }
        if (current.VariantType == Variant.Type.Object && current.AsGodotObject() is ActorObjectReference finalReference)
        {
            var resolved = _animation.resolve_reference(finalReference);
            current = resolved != null ? Variant.From(resolved) : default;
        }
        var source = current.VariantType == Variant.Type.Object ? current.AsGodotObject() as ActorObjectData : null;
        using var settings = (source ?? _field!).Get("values").AsGodotDictionary();
        bool isMask = path.Length > 0 && path[^1] == "mask";
        using var prepared = isMask ? _fields.PrepareMaskCpu(settings) : _fields.prepare_cpu(settings, 0);
        bool combined = _view.Selected == 1;
        string error = prepared.GetValueOrDefault("error", "").AsString();
        if (!combined && error.Length > 0) { _status.Text = error; _image.Texture = null; Snapshot?.Dispose(); Snapshot = null; return; }
        var transform = Transform3D.Identity;
        var dimensions = new Vector3(4, 2, 4);
        FogVolume? runtimeFog = null;
        RefCounted? terrainController = null;
        foreach (var node in GetTree().GetNodesInGroup("actor_timeline_editors"))
        {
            if (node is not ActorTimelineEditor editor || editor.model != _model) continue;
            var clip = _model.clip_for_actor_id(_actor!.id);
            var runtime = clip != null ? editor._runtime_for_clip(clip.id) : null;
            if (runtime?.active == true && runtime.Get("content").AsGodotObject() is FogVolume fog)
            { transform = fog.GlobalTransform; dimensions = fog.Size; runtimeFog = fog; terrainController = editor.physics; }
            break;
        }
        if (!combined && runtimeFog == null && !isMask && settings.GetValueOrDefault("world_space", false).AsBool())
        {
            _status.Text = "Move the playhead into this fog actor's clip to preview its world-space field.";
            _image.Texture = null;
            Snapshot?.Dispose(); Snapshot = null;
            return;
        }
        void PrepareGround(Settings field, Settings values)
        {
            if (runtimeFog == null || !FogGroundSamplerOperations.UsesGround(values)) return;
            using var map = FogGroundSampler.prepare(terrainController, transform, dimensions, values);
            if (map.GetValueOrDefault("image", default(Variant)).AsGodotObject() is Image image) field["ground"] = image;
        }
        if (!isMask) PrepareGround(prepared, settings);
        var layers = new List<Settings>();
        if (combined)
        {
            ActorObjectData? Resolve(Variant value)
            {
                if (value.VariantType != Variant.Type.Object) return null;
                return value.AsGodotObject() switch
                {
                    ActorObjectData data => data,
                    ActorObjectReference reference => _animation.resolve_reference(reference) as ActorObjectData,
                    _ => null
                };
            }
            var actorValues = sampledActor ?? _actor!.values;
            void AddLayer(Variant value)
            {
                var layer = Resolve(value);
                if (layer == null || !layer.values.GetValueOrDefault("enabled", true).AsBool() ||
                    layer.values.GetValueOrDefault("target", 0).AsInt32() != 0) return;
                var layerData = _fields.prepare_cpu(layer.values, 0);
                PrepareGround(layerData, layer.values);
                layers.Add(layerData);
            }
            AddLayer(actorValues.GetValueOrDefault("field", default));
            var appearance = Resolve(actorValues.GetValueOrDefault("appearance", default));
            if (appearance != null)
                for (int i = 0; i < 4; i++) AddLayer(appearance.values.GetValueOrDefault("layer_" + i, default));
            foreach (var layer in layers)
            {
                string layerError = layer.GetValueOrDefault("error", "").AsString();
                using var layerSettings = layer["values"].AsGodotDictionary();
                if (layerError.Length == 0 && (runtimeFog != null || !layerSettings.GetValueOrDefault("world_space", false).AsBool())) continue;
                _status.Text = layerError.Length > 0 ? layerError : "Move the playhead into this fog actor's clip to preview world-space fields.";
                _image.Texture = null; Snapshot?.Dispose(); Snapshot = null;
                foreach (var item in layers) item.Dispose();
                return;
            }
        }
        const int size = 48;
        var image = Image.CreateEmpty(size, size, false, Image.Format.Rgba8);
        int axis = _axis.Selected;
        using var mask = prepared.GetValueOrDefault("mask", new Settings()).AsGodotDictionary();
        var motion = runtimeFog != null ? FogPaintGizmoOperations.MotionMapping(runtimeFog, isMask) : null;
        var combinedMotion = combined && runtimeFog != null ? FogPaintGizmoOperations.MotionMapping(runtimeFog, false) : null;
        var layerParameters = new List<(Settings Field, Settings Mask, double Strength, int Mode)>();
        foreach (var layer in layers)
        {
            using var values = layer["values"].AsGodotDictionary();
            layerParameters.Add((layer, layer.GetValueOrDefault("mask", new Settings()).AsGodotDictionary(),
                values.GetValueOrDefault("strength", 1.0).AsDouble(), values.GetValueOrDefault("combine", 1).AsInt32()));
        }
        double baseDensity = (sampledActor ?? _actor!.values).GetValueOrDefault("density", 1.0).AsDouble();
        for (int y = 0; y < size; y++) for (int x = 0; x < size; x++)
        {
            float u = (x + .5f) / size, v = (y + .5f) / size, d = (float)_depth.Value;
            var point = axis switch { 0 => new Vector3(d, u, v), 1 => new Vector3(u, d, v), _ => new Vector3(u, v, d) };
            var world = transform * ((point - Vector3.One * .5f) * dimensions);
            var sampled = motion != null ? motion(point) : (point, world);
            double value;
            if (combined)
            {
                value = baseDensity;
                var moved = combinedMotion != null ? combinedMotion(point) : (point, world);
                foreach (var layer in layerParameters)
                {
                    double amount = _fields.sample_prepared(layer.Field, moved.Item1, moved.Item2);
                    double influence = layer.Strength;
                    if (layer.Mask.Count > 0) influence *= Math.Clamp(_fields.sample_prepared(layer.Mask, point, point), 0, 1);
                    value = _fields.combine(value, amount, layer.Mode, influence);
                }
            }
            else
            {
                value = _fields.sample_prepared(prepared, sampled.Item1, isMask ? point : sampled.Item2);
                if (mask.Count > 0) value *= Math.Clamp(_fields.sample_prepared(mask, point, point), 0, 1);
            }
            float density = double.IsFinite(value) ? (float)Math.Clamp(value, 0, 1) : 0;
            image.SetPixel(x, y, new Color(density * .4f, density * .85f, density, 1));
        }
        foreach (var layer in layerParameters) layer.Mask.Dispose();
        foreach (var layer in layers) layer.Dispose();
        var previous = _image.Texture;
        _image.Texture = ImageTexture.CreateFromImage(image);
        previous?.Dispose();
        Snapshot?.Dispose();
        Snapshot = image;
        _status.Text = "Field and local mask · brighter means denser";
    }
}
