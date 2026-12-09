using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

internal sealed partial class ParticleGraphPreviewWindow : AcceptDialog
{
    private readonly ActorTimeline _model;
    private readonly ActorData _sample;
    private readonly ActorClip _clip;
    private readonly ActorRuntime _runtime;
    private readonly Func<Settings> _readStack;
    private readonly DragNumber _time = new() { MinValue = 0, MaxValue = 120, Step = .01, Suffix = " s" };
    private readonly Button _play = new() { Text = "Play" };
    private readonly Camera3D _camera = new();
    private readonly Settings _noOverrides = new();
    private readonly OptionButton _eventSource = new() { FitToLongestItem = false, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
    private readonly SpinBox _strength = new() { MinValue = 0, MaxValue = 100000, Value = 1, Step = .05 };
    private readonly SpinBox _speed = new() { MinValue = 0, MaxValue = 100000, Value = 2, Step = .1, Suffix = " m/s", TooltipText = "Synthetic impact speed for test events." };
    private readonly OptionButton _impactSurface = new() { TooltipText = "Surface orientation for the synthetic impact." };
    private readonly Button _trigger = new() { Text = "Send Test Event" };
    private readonly List<PreviewCue> _events = new();
    private readonly List<(string Id, string Actor, string Kind)> _eventChoices = new();
    private readonly record struct PreviewCue(string Actor, string Kind, double Time, double Strength, double? Speed, int Surface, Vector3 Position, string Id);
    private Vector3 _eventPosition = Vector3.Up;
    private bool _playing, _orbiting;
    private double _clock;
    private float _azimuth = .62f, _elevation = .46f, _distance = 8f;

    internal static void Open(Node owner, ActorDefinition definition, ActorTimeline model, Func<Settings> stack)
    {
        if (owner.GetNodeOrNull<ParticleGraphPreviewWindow>("VfxEffectPreview") is { } existing && !existing.IsQueuedForDeletion())
        {
            existing.GrabFocus();
            return;
        }
        var sample = definition.create_actor();
        if (definition.create_runtime(sample) is not { } runtime)
        {
            sample.Dispose();
            return;
        }
        var preview = new ParticleGraphPreviewWindow(model, sample, runtime, stack);
        owner.AddChild(preview);
        preview.PopupCentered(new Vector2I(530, 350));
    }

    private ParticleGraphPreviewWindow(ActorTimeline model, ActorData sample, ActorRuntime runtime, Func<Settings> stack)
    {
        Name = "VfxEffectPreview";
        Title = "VFX Effect Preview";
        OkButtonText = "Close";
        _model = model;
        _sample = sample;
        _runtime = runtime;
        _readStack = stack;
        _clip = ActorClip.create(_sample, 0, _time.MaxValue + 1);
        bool is2D = _sample.type_id == "particles_2d";
        if (!is2D) _sample.set_value("position", Vector3.Up);
        _sample.set_value("emitting", true);
        var layout = new VBoxContainer { CustomMinimumSize = new Vector2(470, 298) };
        AddChild(layout);
        var visual = new SubViewportContainer
        {
            Stretch = true, StretchShrink = 2, SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, 220),
            TooltipText = "Left-click the ground to position a test event. Right-drag to orbit; scroll to zoom."
        };
        layout.AddChild(visual);
        var viewport = new SubViewport { OwnWorld3D = true, RenderTargetUpdateMode = SubViewport.UpdateMode.WhenVisible };
        visual.AddChild(viewport);
        viewport.AddChild(new WorldEnvironment
        {
            Environment = new Godot.Environment
            {
                BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = new Color("17202a"),
                AmbientLightSource = Godot.Environment.AmbientSource.Color,
                AmbientLightColor = new Color("c7d9ef"), AmbientLightEnergy = .5f
            }
        });
        viewport.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-48, 27, 0), LightEnergy = .9f });
        viewport.AddChild(_camera);
        viewport.AddChild(_runtime);
        if (!is2D)
        {
            var marker = new MeshInstance3D
            {
                Mesh = new SphereMesh { Radius = .07f, Height = .14f },
                MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color("75f2d6"), ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded },
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                Position = _eventPosition
            };
            viewport.AddChild(marker);
            visual.GuiInput += input =>
            {
                if (input is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } press ||
                    visual.Size.X <= 0 || visual.Size.Y <= 0) return;
                Vector2 point = press.Position * (Vector2)viewport.Size / visual.Size;
                var ground = new Plane(Vector3.Up, 0);
                if (ground.IntersectsRay(_camera.ProjectRayOrigin(point), _camera.ProjectRayNormal(point)) is not { } hit || !hit.IsFinite()) return;
                _eventPosition = hit; marker.Position = hit + Vector3.Up * .07f;
            };
        }
        if (is2D) viewport.SizeChanged += () =>
        {
            if (IsQueuedForDeletion() || !IsInstanceValid(_sample)) return;
            _sample.set_value("position", (Vector2)viewport.Size / 2);
            Evaluate();
        };
        if (!is2D) visual.GuiInput += Orbit;
        else visual.TooltipText = "";
        var controls = new HBoxContainer();
        layout.AddChild(controls);
        controls.AddChild(_play);
        var restart = new Button { Text = "Restart" };
        var stop = new Button { Text = "Stop" };
        var step = new Button { Text = "Step" };
        controls.AddChild(restart);
        controls.AddChild(stop);
        controls.AddChild(step);
        controls.AddChild(_time);
        if (!is2D) AddPreviewSurfaces(viewport, controls);
        var events = new HFlowContainer();
        layout.AddChild(events);
        _eventSource.CustomMinimumSize = new Vector2(150, 0);
        events.AddChild(_eventSource);
        events.AddChild(new Label { Text = "Energy", VerticalAlignment = VerticalAlignment.Center });
        events.AddChild(_strength);
        events.AddChild(new Label { Text = "Speed", VerticalAlignment = VerticalAlignment.Center });
        events.AddChild(_speed);
        foreach (string surface in new[] { "Floor", "Left wall", "Right wall", "Ceiling" }) _impactSurface.AddItem(surface);
        events.AddChild(_impactSurface);
        events.AddChild(_trigger);
        layout.AddChild(new Label
        {
            Text = "Uses sample emitters. Test events are synthetic; scene events come from the actual scene.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        });
        _play.Pressed += () => SetPlaying(!_playing);
        restart.Pressed += () => Seek(0);
        stop.Pressed += () =>
        {
            _events.Clear();
            SetPlaying(false);
            Seek(0);
        };
        step.Pressed += () => { SetPlaying(false); Seek(_clock + 1d / 30); };
        _time.ValueChanged += Seek;
        _strength.TooltipText = "Synthetic event energy.";
        _eventSource.ItemSelected += _ => UpdateEventControls();
        _trigger.TooltipText = "Send a preview-only event at the current time. Impact direction follows the selected surface; wind events use horizontal velocity.";
        _trigger.Pressed += () =>
        {
            int selected = _eventSource.Selected;
            if (selected < 0 || selected >= _eventChoices.Count) return;
            var choice = _eventChoices[selected];
            if (choice.Kind == "wind_override_key" && _speed.Value < .01) return;
            if (_events.Count >= 16) _events.RemoveAt(0);
            double strength = FixedEnergy(choice.Kind) ? 1 : choice.Kind == "wind_override_key" ? _speed.Value : _strength.Value;
            _events.Add(new PreviewCue(choice.Actor, choice.Kind, _clock, strength,
                HasVelocityData(choice.Kind) ? _speed.Value : null, _impactSurface.Selected, _eventPosition, ActorData.new_id()));
            Evaluate();
        };
        Confirmed += QueueFree;
        Canceled += QueueFree;
    }

    private void AddPreviewSurfaces(SubViewport viewport, HBoxContainer controls)
    {
        var floor = MakeSurface(new Vector3(0, -.08f, 0), new Vector3(7, .16f, 7), new Color("3b4d58"));
        var block = MakeSurface(new Vector3(1.2f, .37f, -.45f), new Vector3(1.1f, .74f, 1.15f), new Color("507485"));
        var wall = MakeSurface(new Vector3(-.6f, 1.05f, -1.7f), new Vector3(2.6f, 2.1f, .2f), new Color("507485"));
        var scenes = new OptionButton { TooltipText = "Preview surfaces for 3D emitters with GPU collision enabled." };
        foreach (var title in new[] { "Floor", "Floor and Block", "Floor and Wall", "Empty" }) scenes.AddItem(title);
        controls.AddChild(scenes);
        scenes.ItemSelected += SelectSurfaces;
        SelectSurfaces(0);

        (MeshInstance3D Mesh, GpuParticlesCollisionBox3D Collision) MakeSurface(Vector3 position, Vector3 size, Color color)
        {
            var mesh = new MeshInstance3D
            {
                Position = position,
                Mesh = new BoxMesh { Size = size },
                MaterialOverride = new StandardMaterial3D { AlbedoColor = color, Roughness = 1 }
            };
            var collision = new GpuParticlesCollisionBox3D { Position = position, Size = size };
            viewport.AddChild(mesh);
            viewport.AddChild(collision);
            return (mesh, collision);
        }

        void SelectSurfaces(long index)
        {
            Show(floor, index != 3);
            Show(block, index == 1);
            Show(wall, index == 2);
            if (_runtime.IsNodeReady() && !_playing) _runtime.ParticleEmitters?.Seek(_clock, false, force: true);
        }

        static void Show((MeshInstance3D Mesh, GpuParticlesCollisionBox3D Collision) surface, bool visible)
        {
            surface.Mesh.Visible = visible;
            surface.Collision.CullMask = visible ? 1u : 0u;
        }
    }

    public override void _Ready()
    {
        _camera.MakeCurrent();
        PositionCamera();
        _model.changed += RefreshStack;
        RefreshStack();
        SetProcess(false);
    }

    private void RefreshStack()
    {
        using var stack = _readStack();
        using var preview = stack.Duplicate(true);
        preview["base_enabled"] = false;
        using var rows = preview.GetValueOrDefault("rows", new Settings()).AsGodotDictionary();
        preview["order"] = preview.GetValueOrDefault("order", Array.Empty<string>()).AsStringArray().Take(12).ToArray();
        foreach (var raw in rows.Values)
        {
            if (raw.VariantType != Variant.Type.Dictionary) continue;
            using var row = raw.AsGodotDictionary();
            row["amount"] = Math.Clamp(row.GetValueOrDefault("amount", 64).AsInt32(), 1, 256);
        }
        using var graph = preview.GetValueOrDefault("graph", new Settings()).AsGodotDictionary();
        RefreshEventChoices(graph);
        _sample.set_value(ParticleEmitterStack.Property, preview);
        Evaluate();
    }

    public override void _Process(double delta)
    {
        Seek(_clock + Math.Clamp(delta, 0, .1));
        if (_clock >= _time.MaxValue) SetPlaying(false);
    }

    private void SetPlaying(bool value)
    {
        _playing = value;
        _play.Text = value ? "Pause" : "Play";
        SetProcess(value);
        Evaluate();
    }

    private void Evaluate()
    {
        if (!_runtime.IsNodeReady()) return;
        _runtime.evaluate_clip(_clip, _clock, _noOverrides);
        if (_runtime.ParticleEmitters is not { } emitters) return;
        emitters.ApplySceneCues(_clock, PreviewEvents);
        emitters.Seek(_clock, _playing);
    }

    private void RefreshEventChoices(Settings graph)
    {
        int index = _eventSource.Selected;
        string selected = index >= 0 && index < _eventChoices.Count ? _eventChoices[index].Id : "";
        _eventSource.Clear();
        _eventChoices.Clear();
        using var nodes = ParticleCueGraph.Nodes(graph);
        foreach (var (key, raw) in nodes)
        {
            if (raw.VariantType != Variant.Type.Dictionary) continue;
            using var node = raw.AsGodotDictionary();
            if (node.GetValueOrDefault("kind", -1).AsInt32() != 6) continue;
            string kind = node.GetValueOrDefault("event_kind", "").AsString();
            string actor = node.GetValueOrDefault(kind == "timeline_marker" ? "marker_id" : "source_actor", "").AsString();
            string label = kind.Length > 0 ? kind.Replace('_', ' ').Capitalize() : "Destruction event";
            _eventChoices.Add((key.AsString(), actor, kind));
            _eventSource.AddItem(node.GetValueOrDefault("label", label).AsString());
            if (selected == key.AsString()) _eventSource.Select(_eventChoices.Count - 1);
        }
        bool available = _eventChoices.Count > 0;
        if (!available) _eventSource.AddItem("No scene event nodes");
        else if (_eventSource.Selected < 0) _eventSource.Select(0);
        _eventSource.Disabled = _trigger.Disabled = !available;
        UpdateEventControls();
    }

    private static bool HasVelocityData(string kind) => kind is not ("timeline_marker" or "clip_start" or "clip_end" or
        "keyframe_pulse" or "lightning" or "weather_override_key" or "rain_override_key");
    private static bool FixedEnergy(string kind) => kind is "timeline_marker" or "clip_start" or "clip_end" or "keyframe_pulse";

    private void UpdateEventControls()
    {
        int selected = _eventSource.Selected;
        bool available = selected >= 0 && selected < _eventChoices.Count;
        string kind = available ? _eventChoices[selected].Kind : "";
        _speed.Editable = available && HasVelocityData(kind);
        _impactSurface.Disabled = !available || !HasVelocityData(kind) || kind == "wind_override_key";
        _strength.Editable = available && !FixedEnergy(kind) && kind != "wind_override_key";
    }

    private IReadOnlyList<ParticleCueGraph.SceneCue> PreviewEvents(ParticleCueGraph.SceneQuery query)
    {
        if (_events.Count == 0) return [];
        var results = new List<ParticleCueGraph.SceneCue>();
        foreach (var cue in _events)
        {
            if (cue.Actor != query.Source.Actor || cue.Kind != query.Source.Kind || cue.Time < query.Earliest ||
                cue.Time > query.Latest || !query.Source.Accepts(cue.Strength) ||
                query.Source.Speed is { } filter && !filter.Accepts(cue.Speed)) continue;
            var info = new ParticleCueGraph.SceneEventInfo(cue.Id, cue.Actor, "", cue.Kind, null);
            bool wind = cue.Kind == "wind_override_key";
            Vector3 normal = cue.Surface switch { 1 => Vector3.Right, 2 => Vector3.Left, 3 => Vector3.Down, _ => Vector3.Up };
            Vector3? velocity = cue.Speed is > 0 ? (wind ? Vector3.Right : -normal) * (float)cue.Speed.Value : null;
            results.Add(new ParticleCueGraph.SceneCue(cue.Time, cue.Position, cue.Strength,
                Normal: cue.Speed.HasValue && !wind ? normal : null, Velocity: velocity?.Normalized(), Speed: cue.Speed,
                ImpactVelocity: velocity, Info: info));
        }
        if (!query.LatestOnly || results.Count < 2) return results;
        return [results.MaxBy(cue => cue.Time)];
    }

    private void Seek(double value)
    {
        _clock = Math.Clamp(value, _time.MinValue, _time.MaxValue);
        _time.SetValueNoSignal(_clock);
        Evaluate();
    }

    private void Orbit(InputEvent input)
    {
        if (input is InputEventMouseButton mouse)
        {
            if (mouse.ButtonIndex == MouseButton.Right) _orbiting = mouse.Pressed;
            if (mouse.Pressed && mouse.ButtonIndex is MouseButton.WheelUp or MouseButton.WheelDown)
            {
                _distance = Mathf.Clamp(_distance * (mouse.ButtonIndex == MouseButton.WheelUp ? .87f : 1.15f), 2, 24);
                PositionCamera();
            }
        }
        if (_orbiting && input is InputEventMouseMotion motion)
        {
            _azimuth -= motion.Relative.X * .009f;
            _elevation = Mathf.Clamp(_elevation + motion.Relative.Y * .009f, -.15f, 1.45f);
            PositionCamera();
        }
    }

    private void PositionCamera()
    {
        var target = Vector3.Up;
        float plane = Mathf.Cos(_elevation) * _distance;
        _camera.Position = target + new Vector3(Mathf.Sin(_azimuth) * plane, Mathf.Sin(_elevation) * _distance, Mathf.Cos(_azimuth) * plane);
        _camera.LookAt(target);
    }

    public override void _ExitTree()
    {
        if (GodotObject.IsInstanceValid(_model)) _model.changed -= RefreshStack;
        _noOverrides.Dispose();
        _clip.Dispose();
        _sample.Dispose();
    }
}
