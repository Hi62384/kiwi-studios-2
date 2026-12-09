using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

internal sealed class ParticleBolt : IParticleVisualLayer
{
    internal const int LayerKind = 3;
    private const int MainSteps = 16;
    private const int MaximumSteps = 64;
    private const int BranchSteps = 6;
    private const int MaximumBranches = 6;
    private readonly Node _node;
    private readonly Line2D[]? _lines;
    private readonly MultiMesh? _mesh;
    private readonly StandardMaterial3D? _material;
    private OmniLight3D? _light;
    private bool _enabled, _continuous;
    private double _end;
    private Vector3 _startPoint, _endPoint;
    private string _startActor = "", _endActor = "";
    private string[] _targets = Array.Empty<string>();
    private float _targetRadius;
    private float _duration, _width, _roughness, _flicker, _lightEnergy, _branchLength, _bend, _brightness, _fadeIn, _fadeOut, _pulseRate, _pulseDepth, _pulsePhase;
    private double _repeat;
    private int _seed, _branches, _segments;
    private Color _color;
    private (Vector3 Span, int Seed, int Branches, float Roughness, float Width, int Segments, float BranchLength, float Bend)? _rendered;
    public int Kind => LayerKind;
    public double Start { get; private set; }
    internal bool HasActorLinks => _startActor.Length > 0 || _endActor.Length > 0 || _targets.Length > 0;
    internal bool FollowedScene { get; private set; }

    internal ParticleBolt(ActorRuntime owner, string id)
    {
        if (owner is ActorUIRuntime canvas)
        {
            var root = new Node2D { Visible = false };
            _lines = new Line2D[1 + MaximumBranches];
            for (int i = 0; i < _lines.Length; i++)
            {
                _lines[i] = new Line2D
                {
                    Antialiased = true, JointMode = Line2D.LineJointMode.Round,
                    BeginCapMode = Line2D.LineCapMode.Round, EndCapMode = Line2D.LineCapMode.Round
                };
                root.AddChild(_lines[i]);
            }
            canvas.anchor.AddChild(root);
            _node = root;
        }
        else
        {
            _material = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, BlendMode = BaseMaterial3D.BlendModeEnum.Add,
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha
            };
            _mesh = new MultiMesh
            {
                TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, VisibleInstanceCount = 0,
                Mesh = new CylinderMesh { TopRadius = 1, BottomRadius = 1, Height = 1, RadialSegments = 5, Material = _material },
                InstanceCount = MaximumSteps + MaximumBranches * BranchSteps
            };
            var root = new MultiMeshInstance3D
            {
                Multimesh = _mesh, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, Visible = false
            };
            owner.AddChild(root);
            _node = root;
        }
        _node.SetMeta("kiwi_particle_emitter_id", id);
    }

    public void Configure(Settings row, bool emitting)
    {
        _enabled = emitting && row.GetValueOrDefault("enabled", true).AsBool();
        Start = row.GetValueOrDefault("start", 0.0).AsDouble();
        _end = row.GetValueOrDefault("end", -1.0).AsDouble();
        _duration = FiniteNumber(row, "lifetime", .45f, .05f, 30);
        _continuous = row.GetValueOrDefault("bolt_continuous", false).AsBool();
        _repeat = row.GetValueOrDefault("bolt_repeat", 0d).AsDouble();
        if (!double.IsFinite(_repeat) || _repeat < .05) _repeat = 0;
        _fadeIn = FiniteNumber(row, "bolt_fade_in", 0, 0, 30);
        _fadeOut = FiniteNumber(row, "bolt_fade_out", -1, -1, 30);
        _pulseRate = FiniteNumber(row, "bolt_pulse_rate", 0, 0, 60);
        _pulseDepth = FiniteNumber(row, "bolt_pulse_depth", 0, 0, 1);
        _pulsePhase = FiniteNumber(row, "bolt_pulse_phase", 0, 0, 1);
        _width = FiniteNumber(row, "size", .08f, .001f, 1000);
        _startPoint = row.GetValueOrDefault("offset", Vector3.Zero).AsVector3();
        _endPoint = row.GetValueOrDefault("bolt_end", new Vector3(2, 1, 0)).AsVector3();
        _startActor = row.GetValueOrDefault("bolt_start_actor", "").AsString();
        _endActor = row.GetValueOrDefault("bolt_end_actor", "").AsString();
        _targets = row.GetValueOrDefault("bolt_targets", Array.Empty<string>()).AsStringArray();
        _targetRadius = FiniteNumber(row, "bolt_target_radius", _lines != null ? 150 : 10, .01f, 10000);
        _branches = Math.Clamp(row.GetValueOrDefault("bolt_branches", 3).AsInt32(), 0, MaximumBranches);
        _segments = Math.Clamp(row.GetValueOrDefault("bolt_segments", MainSteps).AsInt32(), 8, MaximumSteps);
        _branchLength = FiniteNumber(row, "bolt_branch_length", 1, .1f, 3);
        _bend = FiniteNumber(row, "bolt_bend", 0, -1, 1);
        _brightness = FiniteNumber(row, "bolt_brightness", 1, 0, 8);
        _roughness = FiniteNumber(row, "bolt_roughness", .36f, 0, 1);
        _flicker = FiniteNumber(row, "bolt_flicker", 12, 0, 60);
        _lightEnergy = FiniteNumber(row, "bolt_light_energy", 0, 0, 32);
        _seed = row.GetValueOrDefault("bolt_seed", 1).AsInt32();
        _color = row.GetValueOrDefault("color", Colors.White).AsColor();
    }

    private static float FiniteNumber(Settings row, string key, float fallback, float minimum, float maximum)
    {
        float value = row.GetValueOrDefault(key, fallback).AsSingle();
        return float.IsFinite(value) ? Math.Clamp(value, minimum, maximum) : fallback;
    }

    public void Sample(double time, double start, float amount, Vector3? worldHit, Vector3 localOffset = default) =>
        SampleLinked(time, start, amount, worldHit, null, localOffset);

    internal void SampleLinked(double time, double start, float amount, Vector3? worldHit,
        Func<string, ActorRuntime?>? lookup, Vector3 localOffset, Color? tint = null)
    {
        if (lookup != null) FollowedScene = true;
        double elapsed = time - start;
        if (!_enabled || amount <= 0 || !double.IsFinite(elapsed) || elapsed < 0 ||
            (_end >= 0 && time >= _end))
        {
            Hide();
            return;
        }
        int pulse = 0;
        if (!_continuous && _repeat > 0)
        {
            pulse = (int)Math.Min(int.MaxValue, Math.Floor(elapsed / _repeat));
            elapsed %= _repeat;
        }
        if (!_continuous && elapsed >= _duration)
        {
            Hide();
            return;
        }
        var origin = _startPoint + localOffset;
        var end = _endPoint + localOffset;
        if (worldHit is { } hit && _node.GetParent() is Node3D parent)
        {
            var shift = parent.ToLocal(hit);
            origin += shift;
            end += shift;
        }
        else if (worldHit is { } canvasHit && canvasHit.IsFinite() && _node.GetParent() is Node2D canvasParent)
        {
            var camera = _node.GetViewport()?.GetCamera3D();
            if (camera != null && !camera.IsPositionBehind(canvasHit))
            {
                var point = canvasParent.ToLocal(camera.UnprojectPosition(canvasHit));
                if (point.IsFinite())
                {
                    var shift = new Vector3(point.X, point.Y, 0);
                    origin += shift;
                    end += shift;
                }
            }
        }
        if (lookup != null)
        {
            if (_startActor.Length > 0) origin = LocalEndpoint(lookup(_startActor)) ?? origin;
            if (_endActor.Length > 0) end = LocalEndpoint(lookup(_endActor)) ?? end;
            float nearest = _targetRadius * _targetRadius;
            string selected = "";
            for (int i = 0; i < Math.Min(32, _targets.Length); i++)
            {
                string id = _targets[i];
                if (id.Length == 0 || id == _startActor || LocalEndpoint(lookup(id)) is not { } point) continue;
                float distance = point.DistanceSquaredTo(origin);
                if (!(distance > .000001f) || distance > nearest ||
                    distance == nearest && selected.Length > 0 && StringComparer.Ordinal.Compare(id, selected) >= 0) continue;
                nearest = distance;
                selected = id;
                end = point;
            }
        }
        var span = end - origin;
        if (_lines != null) span.Z = 0;
        if (!span.IsFinite() || span.LengthSquared() < .000001)
        {
            Hide();
            return;
        }
        int phase = (int)Math.Min(int.MaxValue, Math.Floor(elapsed * _flicker));
        int seed = unchecked(_seed + phase * 1597334677 + pulse * 486187739);
        var key = (span, seed, _branches, _roughness, _width, _segments, _branchLength, _bend);
        if (_rendered != key)
        {
            Build(span, seed);
            _rendered = key;
        }
        var color = _color * (tint ?? Colors.White);
        float fadeIn = _fadeIn > 0 ? Mathf.SmoothStep(0, 1, (float)(elapsed / _fadeIn)) : 1;
        double length = _continuous ? (_end >= 0 ? Math.Max(0, _end - start) : double.PositiveInfinity) : _duration;
        float outTime = _fadeOut < 0 ? (_continuous ? 0 : _duration) : _fadeOut;
        float fadeOut = outTime > 0 && double.IsFinite(length)
            ? Mathf.SmoothStep(0, 1, (float)((length - elapsed) / outTime)) : 1;
        float pulseBrightness = _pulseRate > 0 && _pulseDepth > 0
            ? 1 - _pulseDepth * (float)(.5 - .5 * Math.Cos((Math.IEEERemainder(elapsed, 1.0 / _pulseRate) * _pulseRate + _pulsePhase) * Math.Tau)) : 1;
        color.A *= amount * fadeIn * fadeOut * pulseBrightness;
        var glow = new Color(color.R * _brightness, color.G * _brightness, color.B * _brightness, color.A);
        if (_node is Node2D canvas && _lines != null)
        {
            canvas.Position = new Vector2(origin.X, origin.Y);
            canvas.Modulate = glow;
            canvas.Show();
        }
        else if (_node is Node3D spatial && _material != null)
        {
            spatial.Position = origin;
            _material.AlbedoColor = glow;
            if (_lightEnergy > 0)
            {
                if (_light == null)
                {
                    _light = new OmniLight3D();
                    spatial.AddChild(_light);
                }
                _light.Position = span * .5f;
                _light.OmniRange = Math.Max(.1f, span.Length() * .85f);
                _light.LightColor = color with { A = 1 };
                _light.LightEnergy = _lightEnergy * color.A;
                _light.Show();
            }
            else _light?.Hide();
            spatial.Show();
        }
    }

    private Vector3? LocalEndpoint(ActorRuntime? target)
    {
        if (target is not { active: true }) return null;
        if (target is ActorUIRuntime ui && _node.GetParent() is Node2D canvas)
        {
            var point = canvas.ToLocal(ui.anchor.GlobalPosition);
            return point.IsFinite() ? new Vector3(point.X, point.Y, 0) : null;
        }
        if (target is not ActorUIRuntime && _node.GetParent() is Node3D spatial && target.supports_remote_transform())
        {
            var point = spatial.ToLocal(target.remote_transform().Origin);
            return point.IsFinite() ? point : null;
        }
        return null;
    }

    private void Build(Vector3 span, int seed)
    {
        var paths = Paths(span, seed, _branches, _roughness, _lines != null, _segments, _branchLength, _bend);
        if (_lines != null)
        {
            for (int i = 0; i < _lines.Length; i++)
            {
                var line = _lines[i];
                if (i >= paths.Length) { line.Hide(); continue; }
                var points = paths[i];
                var canvas = new Vector2[points.Length];
                for (int vertex = 0; vertex < points.Length; vertex++) canvas[vertex] = new Vector2(points[vertex].X, points[vertex].Y);
                line.Points = canvas;
                line.Width = _width * (i == 0 ? 1f : .42f);
                line.Show();
            }
        }
        else if (_mesh != null)
        {
            int instances = 0;
            for (int i = 0; i < paths.Length; i++)
            {
                var points = paths[i];
                for (int segment = 1; segment < points.Length; segment++)
                {
                    float taper = Mathf.Lerp(1, .3f, segment / (float)(points.Length - 1));
                    float radius = _width * taper * (i == 0 ? .5f : .21f);
                    _mesh.SetInstanceTransform(instances++, EnvironmentLightningBolt.SegmentTransform(points[segment - 1], points[segment], radius));
                }
            }
            _mesh.VisibleInstanceCount = instances;
        }
    }

    internal static Vector3[][] Paths(Vector3 span, int seed, int branches, float roughness, bool canvas,
        int segments = MainSteps, float branchLength = 1, float bend = 0)
    {
        using var rng = new RandomNumberGenerator { Seed = unchecked((ulong)seed) };
        var axis = span.Normalized();
        Vector3 side = canvas ? new Vector3(-axis.Y, axis.X, 0) :
            axis.Cross(Math.Abs(axis.Y) < .9f ? Vector3.Up : Vector3.Right).Normalized();
        var other = canvas ? Vector3.Zero : axis.Cross(side);
        float length = span.Length();
        Vector3[] Line(Vector3 start, Vector3 end, int steps, float variance, float curve = 0)
        {
            var points = new Vector3[steps + 1];
            points[0] = start;
            points[^1] = end;
            for (int i = 1; i < steps; i++)
            {
                float at = i / (float)steps;
                float envelope = Mathf.Sin(at * Mathf.Pi);
                float spread = envelope * variance;
                points[i] = start.Lerp(end, at) + side * rng.RandfRange(-spread, spread) + other * rng.RandfRange(-spread, spread);
                if (curve != 0) points[i] += side * (envelope * curve);
            }
            return points;
        }
        branches = Math.Clamp(branches, 0, MaximumBranches);
        segments = Math.Clamp(segments, 8, MaximumSteps);
        var paths = new Vector3[branches + 1][];
        paths[0] = Line(Vector3.Zero, span, segments, length * roughness * .17f, length * bend * .4f);
        for (int i = 0; i < branches; i++)
        {
            int rootIndex = Math.Clamp(Mathf.RoundToInt((3 + i * 2) * segments / (float)MainSteps), 1, segments - 1);
            var root = paths[0][rootIndex];
            float angle = canvas ? (i % 2 == 0 ? 0 : Mathf.Pi) : rng.RandfRange(0, Mathf.Tau);
            var along = (side * Mathf.Cos(angle) + other * Mathf.Sin(angle)) * length * rng.RandfRange(.10f, .24f);
            var end = root + (axis * length * .24f + along) * branchLength;
            paths[i + 1] = Line(root, end, BranchSteps, length * roughness * .052f * branchLength);
        }
        return paths;
    }

    public void Hide()
    {
        if (_node is Node3D spatial) spatial.Hide();
        else if (_node is CanvasItem canvas) canvas.Hide();
    }

    public void Remove()
    {
        _node.GetParent()?.RemoveChild(_node);
        _node.QueueFree();
    }
}
