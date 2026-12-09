using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

internal sealed class ParticleWave : IParticleVisualLayer
{
    private static readonly Dictionary<(bool Canvas, bool Sphere, bool Refract), Shader> Shaders = new();
    private readonly ShaderMaterial _material;
    private readonly bool _canvas;
    private readonly ActorRuntime _owner;
    private readonly string _id;
    private readonly List<ParticleWave> _overlaps = new();
    private Vector3 _offset;
    private Color _color;
    private float _radius;
    private float _speed;
    private float _width;
    private float _lifetime;
    private float _refraction;
    private double _end;
    private bool _enabled;

    private readonly Node _node;
    public int Kind { get; }
    public double Start { get; private set; }
    internal double Lifetime => _lifetime;

    internal ParticleWave(ActorRuntime owner, string id, int kind, Mesh? sharedMesh = null)
    {
        _owner = owner;
        _id = id;
        Kind = kind;
        _canvas = owner is ActorUIRuntime;
        _material = new ShaderMaterial();
        if (owner is ActorUIRuntime ui)
        {
            var ring = new ColorRect { Color = Colors.White, MouseFilter = Control.MouseFilterEnum.Ignore,
                Material = _material, Visible = false };
            ui.anchor.AddChild(ring);
            _node = ring;
        }
        else
        {
            var wave = new MeshInstance3D
            {
                Mesh = sharedMesh ?? (kind == 2 ? (Mesh)new SphereMesh { Radius = 1, Height = 2, RadialSegments = 48, Rings = 24 } :
                    new QuadMesh { Size = Vector2.One * 2, Orientation = PlaneMesh.OrientationEnum.Y }),
                MaterialOverride = _material,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                Visible = false
            };
            owner.AddChild(wave);
            _node = wave;
        }
        _node.SetMeta("kiwi_particle_emitter_id", id);
    }

    private static Shader WaveShader(bool canvas, bool sphere, bool refract)
    {
        var key = (canvas, sphere, refract);
        if (Shaders.TryGetValue(key, out var cached)) return cached;
        string header = canvas ? "shader_type canvas_item;\nrender_mode unshaded;\n" :
            $"shader_type spatial;\nrender_mode unshaded, cull_{(sphere ? "back" : "disabled")}, shadows_disabled, depth_draw_never;\n";
        const string uniforms = """
            uniform vec4 wave_color : source_color = vec4(1.0);
            uniform float band = 0.1;
            uniform float pulse = 1.0;

            """;
        const string refractionUniforms = """
            uniform sampler2D scene_color : hint_screen_texture, repeat_disable, filter_linear;
            uniform float warp_pixels = 0.0;

            """;
        string profile = sphere ? """
            float facing = clamp(dot(normalize(NORMAL), normalize(VIEW)), 0.0, 1.0);
            float radius = sqrt(max(0.0, 1.0 - facing * facing));
            float profile = smoothstep(1.0 - band, 1.0, radius);

            """ : """
            float radius = length(UV * 2.0 - 1.0);
            float aa = max(fwidth(radius), 0.0001);
            float leading = 1.0 - smoothstep(1.0 - aa, 1.0, radius);
            float trailing = smoothstep(1.0 - band - aa, 1.0 - band * 0.15 + aa, radius);
            float profile = leading * trailing;

            """;
        string blend = "vec3 rgb = wave_color.rgb;\nfloat alpha = wave_color.a;\n";
        if (refract)
        {
            string texel = canvas ? "SCREEN_PIXEL_SIZE" : "(1.0 / VIEWPORT_SIZE)";
            blend += "vec2 slope = vec2(dFdx(radius), dFdy(radius));\n" +
                "vec2 normal = slope / max(0.0001, length(slope));\n" +
                $"vec4 shifted = texture(scene_color, SCREEN_UV - normal * {texel} * warp_pixels * pulse * profile);\n" +
                "rgb = mix(shifted.rgb, wave_color.rgb, wave_color.a);\nalpha = max(wave_color.a, shifted.a);\n";
        }
        string output = canvas ? "COLOR = vec4(rgb, alpha * pulse * profile);" : "ALBEDO = rgb; ALPHA = alpha * pulse * profile;";
        var shader = new Shader { Code = header + uniforms + (refract ? refractionUniforms : "") +
            "\nvoid fragment() {\n" + profile + blend + output + "\n}" };
        Shaders.Add(key, shader);
        return shader;
    }

    public void Configure(Settings row, bool emitting)
    {
        Start = row.GetValueOrDefault("start", 0.0).AsDouble();
        _end = row.GetValueOrDefault("end", -1.0).AsDouble();
        _enabled = emitting && row.GetValueOrDefault("enabled", true).AsBool();
        _offset = row.GetValueOrDefault("offset", Vector3.Zero).AsVector3();
        _color = row.GetValueOrDefault("color", Colors.White).AsColor();
        _radius = Math.Clamp(row.GetValueOrDefault("radius", .1).AsSingle(), .001f, 10000);
        _speed = Math.Clamp(row.GetValueOrDefault("velocity", 4.0).AsSingle(), 0, 10000);
        _width = Math.Clamp(row.GetValueOrDefault("size", .15).AsSingle(), .001f, 10000);
        _lifetime = Math.Clamp(row.GetValueOrDefault("lifetime", .7).AsSingle(), .05f, 30);
        _refraction = Math.Clamp(row.GetValueOrDefault("wave_refraction", 0f).AsSingle(), 0, 48);
        foreach (var wave in _overlaps) CopyAppearance(wave);
    }

    public void Sample(double time, double start, float amount, Vector3? worldHit, Vector3 localOffset = default)
    {
        foreach (var wave in _overlaps) wave.HideNode();
        SampleWave(time, start, _lifetime, amount, worldHit, localOffset);
    }

    internal void SampleWindows(double time, List<ParticleCueGraph.WaveWindow> windows)
    {
        const int maximumVisible = 8;
        int active = 0;
        if (_enabled && (_end < 0 || time < _end))
        {
            for (int index = windows.Count - 1; index >= 0 && active < maximumVisible; index--)
            {
                var window = windows[index];
                double duration = _end >= 0 ? Math.Min(window.Lifetime, _end - window.Start) : window.Lifetime;
                if (duration <= 0 || time < window.Start || time >= window.Start + duration) continue;
                ParticleWave wave = this;
                if (active > 0)
                {
                    if (_overlaps.Count < active)
                    {
                        var next = new ParticleWave(_owner, _id, Kind, (_node as MeshInstance3D)?.Mesh);
                        CopyAppearance(next);
                        _overlaps.Add(next);
                    }
                    wave = _overlaps[active - 1];
                }
                wave.SampleWave(time, window.Start, duration, window.Amount, window.Position, window.Offset, window.Tint);
                active++;
            }
        }
        if (active == 0) HideNode();
        for (int index = Math.Max(0, active - 1); index < _overlaps.Count; index++) _overlaps[index].HideNode();
    }

    private void CopyAppearance(ParticleWave target)
    {
        target._enabled = _enabled;
        target._end = _end;
        target._offset = _offset;
        target._color = _color;
        target._radius = _radius;
        target._speed = _speed;
        target._width = _width;
        target._refraction = _refraction;
    }

    private void SampleWave(double time, double start, double lifetime, float amount, Vector3? worldHit, Vector3 localOffset, Color? tint = null)
    {
        double elapsed = time - start;
        if (!_enabled || amount <= 0 || !double.IsFinite(elapsed) || elapsed < 0 || elapsed >= lifetime ||
            (_end >= 0 && time >= _end))
        {
            HideNode();
            return;
        }
        float radius = _radius + _speed * (float)elapsed;
        var shader = WaveShader(_canvas, Kind == 2 && !_canvas, _refraction > 0);
        if (_material.Shader != shader) _material.Shader = shader;
        _material.SetShaderParameter("wave_color", _color * (tint ?? Colors.White));
        _material.SetShaderParameter("pulse", Mathf.SmoothStep(0, 1, 1 - (float)(elapsed / lifetime)) * amount);
        if (_refraction > 0) _material.SetShaderParameter("warp_pixels", _refraction);
        _material.SetShaderParameter("band", Math.Clamp(_width / radius, .001f, 1));
        var offset = _offset + localOffset;
        if (_node is MeshInstance3D spatial)
        {
            spatial.Scale = Vector3.One * radius;
            if (worldHit is { } point && spatial.GetParent() is Node3D parent)
                spatial.GlobalPosition = point + parent.GlobalBasis * offset;
            else spatial.Position = offset;
            spatial.Show();
        }
        else if (_node is ColorRect ring)
        {
            ring.Size = Vector2.One * radius * 2;
            var center = new Vector2(offset.X, offset.Y);
            var camera = _owner.GetViewport()?.GetCamera3D();
            if (worldHit is { } hit && hit.IsFinite() && camera != null && !camera.IsPositionBehind(hit) &&
                ring.GetParent() is Node2D parent)
            {
                var projected = parent.ToLocal(camera.UnprojectPosition(hit));
                if (projected.IsFinite()) center += projected;
            }
            ring.Position = center - ring.Size / 2;
            ring.Show();
        }
    }

    public void Hide()
    {
        HideNode();
        foreach (var wave in _overlaps) wave.HideNode();
    }

    private void HideNode()
    {
        if (_node is Node3D spatial) spatial.Hide();
        else if (_node is CanvasItem canvas) canvas.Hide();
    }

    public void Remove()
    {
        foreach (var wave in _overlaps) wave.Remove();
        _overlaps.Clear();
        _node.GetParent()?.RemoveChild(_node);
        _node.QueueFree();
    }
}
