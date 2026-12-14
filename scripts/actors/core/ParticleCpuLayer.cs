using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

internal sealed class ParticleCpuLayer : IParticleVisualLayer
{
    internal const int LayerKind = 4;
    private readonly ActorRuntime _owner;
    private readonly bool _canvas;
    private readonly uint _seed;
    private readonly Node _node, _trailNode;
    private readonly MultiMesh _mesh, _trails;
    private readonly StandardMaterial3D? _material, _trailMaterial;
    private readonly ParticleCpuAppearance _appearance = new();
    private ShaderMaterial? _styled, _blendHead;
    private readonly ParticleCustomMaterial _customHead = new(), _customTrail = new();
    private Material? _headFallback, _trailFallback;
    private ParticleCpuMotion? _motion;
    private ParticleCpuMotion.Query? _eventQuery;
    private Transform3D _eventPose;
    private double _eventStart;
    internal float EventRetention => _motion == null ? 0 : _motion.Config.Lifetime + _motion.Config.TrailDuration;
    internal bool CanReceiveEvents => !_historical && _linkedActor.Length == 0;
    internal bool Historical => _historical;
    private bool _historical;
    private readonly ParticleLinkedSurface _linked = new();
    private readonly ParticleDissolveVisual _dissolve = new();
    private ActorRuntime? _linkedSource;
    private string _linkedActor = "";
    private bool _dissolveSource, _dissolveReverse;
    private int _dissolveAxis = 1, _linkedRevision = -1, _dissolveMode, _dissolveMaskChannel;
    private float _dissolveNoiseScale = 8, _dissolveNoiseMix = .45f;
    private string _dissolveMaskPath = "";
    private bool _dissolveMaskInvert;
    private float _dissolveDuration = 1, _dissolveEdge = .03f;
    private Color _dissolveColor = Colors.Orange;
    private Transform3D _linkedTransform = Transform3D.Identity;
    private Mesh? _source;
    private Action? _sourceChanged;
    private long _signature = -1, _motionSignature = -1;
    private Vector3 _authoredGravity, _worldWind;
    private float _windInfluence;
    internal bool UsesWind => _enabled && _windInfluence > 0;
    private int _collisionMask, _geometry, _trailKind, _trailProfile, _sortMode;
    private readonly record struct DrawEntry(ParticleRenderOrder.Key Key, int Slot);
    private readonly record struct TrailEntry(ParticleRenderOrder.Key Key, Transform3D Pose, Color Data, Color Tint);
    private static readonly Comparison<DrawEntry> CompareDraw = (a, b) => a.Key.CompareTo(b.Key);
    private static readonly Comparison<TrailEntry> CompareTrail = (a, b) => a.Key.CompareTo(b.Key);
    private List<DrawEntry>? _drawOrder;
    private List<TrailEntry>? _trailOrder;
    private Vector3 _depthAxis;
    private bool _sortTrails;
    private bool _enabled, _gradient, _fade, _sprite, _streak, _worldSpace, _wasBaked;
    private ParticleCpuBake? _bake;
    private long _poseRevision = long.MinValue;
    private Transform3D _renderInverse = Transform3D.Identity;
    internal bool HasBake => _bake != null;
    internal bool WorldSpace => _worldSpace;
    internal bool UsesCollision => _enabled && _motion?.Config.Collision > 0;
    private double _end, _time, _start;
    private float _endSize, _transition, _fadeStart, _trailWidth, _tailWidth, _taper, _amount, _streakLength;
    private Color _startColor, _endColor, _trailHead, _trailTail, _tint = Colors.White;
    private Vector3 _offset, _cueOffset;
    private Vector3? _hit, _direction;
    private string _eventId = "";
    private int _snapshot;
    public int Kind => LayerKind;
    public double Start { get; private set; }

    private static float N(Settings row, string key, float fallback, float min, float max) => ParticleEmitterStack.Number(row, key, fallback, min, max);
    private static Vector3 V(Settings row, string key, Vector3 fallback) => ParticleEmitterStack.Vector(row, key, fallback);
    private static Color C(Settings row, string key, Color fallback) => ParticleEmitterStack.Tint(row, key, fallback);

    internal static ParticleCpuMotion.Options OptionsFor(Settings row, bool canvas, uint seed, int capacity, int trailKind)
    {
        long authoredSeed = row.GetValueOrDefault("seed", -1).AsInt64();
        var config = new ParticleCpuMotion.Options
        {
            Canvas = canvas, Capacity = capacity, Burst = row.GetValueOrDefault("burst", false).AsBool(),
            Seed = authoredSeed < 0 ? seed : unchecked((uint)authoredSeed), Rate = N(row, "rate", -1, -1, 100000),
            Lifetime = N(row, "lifetime", 1, .05f, ParticleCpuMotion.MaximumLifetime),
            LifetimeVariation = N(row, "lifetime_randomness", 0, 0, .99f), SpawnVariation = N(row, "emission_randomness", 0, 0, 1),
            Shape = row.GetValueOrDefault("shape", 0).AsInt32(),
            Radius = N(row, "radius", canvas ? 18 : .2f, .001f, 10000), Box = V(row, "box_extents", Vector3.Zero).Abs(),
            RingAxis = V(row, "ring_axis", Vector3.Back), RingHeight = N(row, "ring_height", .5f, .001f, 10000),
            RingInner = N(row, "ring_inner_ratio", .995f, 0, .9999f), LineLength = N(row, "line_length", canvas ? 100 : 1, .001f, 10000),
            Direction = V(row, "direction", canvas ? Vector3.Down : Vector3.Up), Spread = N(row, "spread", 30, 0, 180),
            Speed = N(row, "velocity", canvas ? 120 : 2, 0, 5000), SpeedVariation = N(row, "speed_randomness", .15f, 0, 1),
            Size = N(row, "size", canvas ? 4 : .08f, .001f, 500), SizeVariation = N(row, "size_randomness", 0, 0, .99f),
            AngleMin = N(row, "angle_min", 0, -360, 360), AngleMax = N(row, "angle_max", 0, -360, 360),
            SpinMin = N(row, "spin_min", 0, -720, 720), SpinMax = N(row, "spin_max", 0, -720, 720),
            Radial = N(row, "radial_accel", 0, -1000, 1000), Tangential = N(row, "tangential_accel", 0, -1000, 1000),
            Orbit = canvas ? N(row, "orbit_velocity", 0, -20, 20) : 0,
            Gravity = V(row, "gravity", canvas ? Vector3.Up * 98 : Vector3.Down * 9.8f) + V(row, "force", Vector3.Zero)
                + V(row, "physical_force", Vector3.Zero) / N(row, "mass", 1, .001f, 10000),
            Damping = N(row, "damping", 0, 0, 100), Turbulence = N(row, "turbulence", 0, 0, 100), TurbulenceScale = N(row, "turbulence_scale", 1, .001f, 100),
            Collision = Math.Clamp(row.GetValueOrDefault("collision", 0).AsInt32(), 0, 3),
            Bounce = N(row, "bounce", .35f, 0, 1), Friction = N(row, "friction", .15f, 0, 1),
            CollisionSize = N(row, "collision_size", 1, .01f, 20),
            TrailSections = trailKind == 0 ? 0 : Math.Clamp(row.GetValueOrDefault("trail_sections", 6).AsInt32(), 2, ParticleCpuMotion.MaximumTrailSections),
            TrailDuration = trailKind == 0 ? 0 : N(row, "trail_time", .25f, .01f, 10),
            SurfaceNormals = row.GetValueOrDefault("surface_normals", false).AsBool()
        };
        if (canvas) { config.Direction.Z = 0; config.Gravity.Z = 0; }
        return config;
    }

    internal ParticleCpuLayer(ActorRuntime owner, string id)
    {
        _owner = owner;
        _canvas = owner is ActorUIRuntime;
        _seed = unchecked((uint)GD.Hash(id));
        _mesh = new MultiMesh { TransformFormat = _canvas ? MultiMesh.TransformFormatEnum.Transform2D : MultiMesh.TransformFormatEnum.Transform3D, UseColors = true, UseCustomData = true };
        _trails = new MultiMesh { TransformFormat = _mesh.TransformFormat, UseColors = true, UseCustomData = true };
        if (owner is ActorUIRuntime ui)
        {
            var main = new MultiMeshInstance2D { Multimesh = _mesh, Visible = false };
            var trail = new MultiMeshInstance2D { Multimesh = _trails };
            ui.anchor.AddChild(main); main.AddChild(trail);
            _node = main; _trailNode = trail;
        }
        else
        {
            _material = Material();
            _trailMaterial = Material();
            var main = new MultiMeshInstance3D { Multimesh = _mesh, MaterialOverride = _material, Visible = false, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
            var trail = new MultiMeshInstance3D { Multimesh = _trails, MaterialOverride = _trailMaterial, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
            owner.AddChild(main); main.AddChild(trail);
            _node = main; _trailNode = trail;
        }
        _node.SetMeta("kiwi_particle_emitter_id", id);
        _node.TreeExiting += DetachSource;
        _node.TreeExiting += ClearLinked;
    }

    private static StandardMaterial3D Material() => new()
    {
        VertexColorUseAsAlbedo = true, ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
        Transparency = BaseMaterial3D.TransparencyEnum.Alpha, CullMode = BaseMaterial3D.CullModeEnum.Disabled
    };

    public void Configure(Settings row, bool emitting) => Configure(row, emitting, Math.Clamp(row.GetValueOrDefault("amount", 64).AsInt32(), 1, ParticleCpuMotion.MaximumParticles));

    internal void Configure(Settings row, bool emitting, int capacity)
    {
        _enabled = emitting && row.GetValueOrDefault("enabled", true).AsBool();
        Start = N(row, "start", 0, 0, 86400);
        _end = N(row, "end", -1, -1, 86400);
        long signature = unchecked((uint)GD.Hash(row)) * 257L + capacity;
        if (_signature == signature) { ApplyCustomAppearance(row); return; }
        _signature = signature;
        _offset = V(row, "offset", Vector3.Zero);
        string linkedActor = row.GetValueOrDefault("emission_actor", "").AsString();
        if (_linkedActor != linkedActor) { ClearLinked(); _linkedActor = linkedActor; }
        _dissolveSource = row.GetValueOrDefault("dissolve_source", false).AsBool();
        _dissolveReverse = row.GetValueOrDefault("dissolve_reverse", false).AsBool();
        _dissolveAxis = Math.Clamp(row.GetValueOrDefault("dissolve_axis", 1).AsInt32(), 0, _canvas ? 1 : 2);
        _dissolveDuration = N(row, "dissolve_duration", 1, .05f, 30);
        _dissolveMode = Math.Clamp(row.GetValueOrDefault("dissolve_mode", 0).AsInt32(), 0, 4);
        _dissolveNoiseScale = N(row, "dissolve_noise_scale", 8, 1, 64);
        _dissolveNoiseMix = N(row, "dissolve_noise_mix", .45f, 0, 1);
        _dissolveMaskPath = row.GetValueOrDefault("dissolve_mask", "").AsString();
        _dissolveMaskChannel = Math.Clamp(row.GetValueOrDefault("dissolve_mask_channel", 0).AsInt32(), 0, 4);
        _dissolveMaskInvert = row.GetValueOrDefault("dissolve_mask_invert", false).AsBool();
        _dissolveEdge = N(row, "dissolve_edge_width", .03f, 0, .5f);
        _dissolveColor = C(row, "dissolve_edge_color", Colors.Orange);
        if (!_dissolveSource) _dissolve.Restore();
        _historical = !_canvas && row.GetValueOrDefault("backend", 0).AsInt32() == 2;
        _worldSpace = !_canvas && (_historical || !row.GetValueOrDefault("local", true).AsBool());
        _bake = row.GetValueOrDefault(ParticleCpuBake.Field, default(Variant)).AsGodotObject() as ParticleCpuBake;
        _windInfluence = N(row, "wind_influence", 0, 0, 20);
        int previousGeometry = _geometry, previousTrail = _trailKind, previousProfile = _trailProfile;
        float previousStreak = _streakLength;
        _geometry = Math.Clamp(row.GetValueOrDefault("mesh", 0).AsInt32(), 0, 3);
        _trailKind = Math.Clamp(row.GetValueOrDefault("trail", 0).AsInt32(), 0, _canvas ? 1 : 2);
        _trailProfile = !_canvas && _trailKind == 1 ? Math.Clamp(row.GetValueOrDefault("trail_ribbon_shape", 0).AsInt32(), 0, 2) : 0;
        _collisionMask = row.GetValueOrDefault("cpu_collision_mask", 1).AsInt32();
        _gradient = row.GetValueOrDefault("gradient", false).AsBool();
        _fade = row.GetValueOrDefault("fade", true).AsBool();
        _sprite = row.GetValueOrDefault("sprite", false).AsBool();
        var blend = ParticleBlend.Resolve(row);
        bool additive = blend == ParticleBlend.Mode.Add;
        int coverage = ParticleBlend.Coverage(row);
        float cutoff = ParticleBlend.Cutoff(row);
        bool lighting = row.GetValueOrDefault("lighting", false).AsBool();
        float depth = N(row, "depth_fade", 0, 0, 1000);
        _sortMode = ParticleRenderOrder.Mode(row, _canvas);
        bool prepass = ParticleRenderOrder.Prepass(row, _canvas);
        int priority = ParticleRenderOrder.Priority(row);
        _appearance.ConfigureSheet(row.GetValueOrDefault("sprite_sheet", "").AsString(), _canvas, additive, lighting, depth, prepass, priority, blend, coverage, cutoff);
        int style = _appearance.HasSheet ? 0 : ParticleRenderStyle.Mode(row);
        _styled = _appearance.HasSheet ? null : ParticleRenderStyle.Configure(row, _canvas, false, _styled);
        if (!_canvas && (_appearance.HasSheet || style != 0)) _geometry = style == 5 ? 4 : 1;
        _streak = !_appearance.HasSheet && style == 0 && (_canvas ? row.GetValueOrDefault("canvas_streak", false).AsBool() : _geometry == 3);
        _streakLength = N(row, "streak_length", 4, .5f, 100);
        _startColor = C(row, "color", Colors.White); _endColor = C(row, "end_color", Colors.White);
        _endSize = N(row, "end_size", 1, .01f, 4);
        _transition = N(row, "color_transition_speed", 1, .25f, 4);
        _fadeStart = N(row, "fade_start", -1, -1, .99f);
        _trailWidth = N(row, "trail_width", 1, .01f, 20);
        _tailWidth = N(row, "trail_tail_width", .02f, 0, 1);
        _taper = N(row, "trail_taper", 1, .1f, 8);
        _trailHead = C(row, "trail_head_tint", Colors.White); _trailTail = C(row, "trail_tail_tint", new Color(1, 1, 1, 0));
        // Only changes to simulation inputs invalidate reconstructed particle state.
        // Appearance animation must not regenerate mesh samples or particle arrays.
        using var inputs = row.Duplicate();
        ParticleCpuBakeDependencies.RemoveAppearance(inputs);
        foreach (string key in new[] { "enabled", "start", "end", ParticleCpuBake.Field }) inputs.Remove(key);
        long motionSignature = unchecked((uint)GD.Hash(inputs)) * 257L + capacity;
        if (_motion == null || _motionSignature != motionSignature)
        {
        _motionSignature = motionSignature;
        var config = OptionsFor(row, _canvas, _seed, capacity, _trailKind);
        var raw = row.GetValueOrDefault("emission_mesh", default(Variant));
        var mesh = !_canvas && config.Shape is 4 or 6 && raw.VariantType == Variant.Type.Object ? raw.AsGodotObject() as Mesh : null;
        if (_source != mesh)
        {
            DetachSource();
            _source = mesh;
            if (_source != null)
            {
                _sourceChanged = () => { _signature = -1; _motionSignature = -1; };
                _source.Changed += _sourceChanged;
            }
        }
        if (mesh != null)
        {
            var samples = ParticleMeshEmission.ReadSamples(mesh, config.Seed, config.Shape == 6);
            config.Points = samples.Points; config.Normals = samples.Normals;
        }
        _authoredGravity = config.Gravity;
        _motion = new ParticleCpuMotion(config);
        _linkedRevision = -1;
        _snapshot = 0;
        }
        var simulation = _motion!.Config;
        _appearance.ConfigureTrail(_trailKind, _canvas, additive, lighting, depth,
            row.GetValueOrDefault("trail_texture", "").AsString(), N(row, "trail_repeat", 1, .1f, 64),
            _tailWidth, _taper, _trailHead, _trailTail, row.GetValueOrDefault("trail_material", "").AsString(), prepass, priority, blend, coverage, cutoff);
        if (_canvas)
        {
            _mesh.Mesh ??= new QuadMesh { Size = Vector2.One * 2 };
            _trails.Mesh ??= new QuadMesh { Size = Vector2.One };
            var main = (MultiMeshInstance2D)_node;
            main.ZIndex = priority;
            main.Texture = _appearance.HasSheet || _styled != null ? null : _sprite ? ParticleEmitterStack.SoftSprite() : null;
            if (_appearance.HasSheet) main.Material = _appearance.SheetMaterial;
            else if (_styled != null) main.Material = _styled;
            else main.Material = ParticleBlend.CanvasHead(row, main.Material);
            ((MultiMeshInstance2D)_trailNode).Material = _appearance.TrailMaterial;
        }
        else
        {
            if (_mesh.Mesh == null || previousGeometry != _geometry || (_geometry == 3 && previousStreak != _streakLength))
            _mesh.Mesh = _geometry switch
            {
                1 => new QuadMesh { Size = Vector2.One * 2 },
                2 => new BoxMesh { Size = Vector3.One * 2 },
                3 => new CapsuleMesh { Radius = .25f, Height = _streakLength, RadialSegments = 6, Rings = 2 },
                4 => ParticleRenderStyle.FacetedMesh(),
                _ => new SphereMesh { Radius = 1, Height = 2, RadialSegments = 6, Rings = 3 }
            };
            if (_trails.Mesh == null || previousTrail != _trailKind || previousProfile != _trailProfile)
                _trails.Mesh = _trailKind == 2 ? new CylinderMesh { TopRadius = .5f, BottomRadius = .5f, Height = 1, RadialSegments = 6 } :
                    _trailProfile == 2 ? CrossedRibbon() : new QuadMesh { Size = Vector2.One };
            _material!.AlbedoTexture = _geometry == 1 && _sprite ? ParticleEmitterStack.SoftSprite() : null;
            _material.RenderPriority = priority;
            ParticleBlend.ApplyStandard(_material, row, prepass);
            _trailMaterial!.RenderPriority = priority;
            ParticleBlend.ApplyStandard(_trailMaterial, row, prepass);
            _material.ShadingMode = lighting || style == 5 ? BaseMaterial3D.ShadingModeEnum.PerPixel : BaseMaterial3D.ShadingModeEnum.Unshaded;
            float emission = style == 5 ? N(row, "style_emission", 0, 0, 8) : 0;
            _material.EmissionEnabled = emission > 0;
            _material.Emission = Colors.White;
            _material.EmissionEnergyMultiplier = emission;
            _blendHead = !_appearance.HasSheet && _styled == null && ParticleBlend.RequiresSpatialShader(row)
                ? ParticleBlend.SpatialHead(row, false, _material.AlbedoTexture, _blendHead) : null;
            ((MultiMeshInstance3D)_node).MaterialOverride = _appearance.HasSheet ? _appearance.SheetMaterial : (Material?)_styled ?? (Material?)_blendHead ?? _material;
            ((MultiMeshInstance3D)_trailNode).MaterialOverride = _appearance.TrailMaterial ?? (Material)_trailMaterial;
            _material.ProximityFadeEnabled = depth > 0;
            if (depth > 0) _material.ProximityFadeDistance = depth;
        }
        _headFallback = _canvas ? ((MultiMeshInstance2D)_node).Material : ((MultiMeshInstance3D)_node).MaterialOverride;
        _trailFallback = _canvas ? ((MultiMeshInstance2D)_trailNode).Material : ((MultiMeshInstance3D)_trailNode).MaterialOverride;
        ApplyCustomAppearance(row);
        if (_mesh.InstanceCount != capacity)
        {
            _mesh.VisibleInstanceCount = 0;
            _mesh.InstanceCount = capacity;
        }
        int trailCapacity = _trailKind == 0 ? 0 : capacity * (simulation.TrailSections + 2);
        if (_trails.InstanceCount != trailCapacity)
        {
            _trails.VisibleInstanceCount = 0;
            _trails.InstanceCount = trailCapacity;
        }
    }

    private void ClearLinked()
    {
        _dissolve.Restore(); _linked.Clear(); _linkedSource = null; _linkedRevision = -1;
    }

    internal void ResolveSource(Func<string, ActorRuntime?>? lookup)
    {
        ActorRuntime? next = _linkedActor.Length == 0 || lookup == null ? null : lookup(_linkedActor);
        if (next == _owner || next != null && !GodotObject.IsInstanceValid(next)) next = null;
        if (_linkedSource == next) return;
        ClearLinked();
        _linkedSource = next;
        _motion?.Reset();
    }

    private void DetachSource()
    {
        if (_source != null && GodotObject.IsInstanceValid(_source) && _sourceChanged != null) _source.Changed -= _sourceChanged;
        _source = null; _sourceChanged = null;
    }

    public void Sample(double time, double start, float amount, Vector3? worldHit, Vector3 localOffset = default) =>
        QueueSample(time, start, amount, worldHit, localOffset, null, null, "");

    internal void QueueSample(double time, double start, float amount, Vector3? hit, Vector3 offset, Vector3? direction, Color? tint, string eventId)
    {
        if (_start != start || _eventId != eventId) _motion?.Reset();
        _time = time; _start = start; _amount = amount; _hit = hit; _cueOffset = offset; _direction = direction;
        _tint = tint ?? Colors.White; _eventId = eventId;
    }

    private Transform3D Pose()
    {
        if (_owner is ActorUIRuntime ui)
        {
            Transform2D t = ui.anchor.GlobalTransform;
            return new Transform3D(new Basis(new Vector3(t.X.X, t.X.Y, 0), new Vector3(t.Y.X, t.Y.Y, 0), Vector3.Back),
                new Vector3(t.Origin.X, t.Origin.Y, 0));
        }
        return _owner.GlobalTransform;
    }

    private static int Snapshot(KiwiPhysicsCollisionWorld? world, Transform3D pose)
    {
        var hash = new HashCode();
        hash.Add(pose);
        if (world != null && world.space.IsValid)
        {
            hash.Add(world.GetInstanceId());
            foreach (var key in world.bodies.Keys)
            {
                if (key.AsString().StartsWith("@probe:", StringComparison.Ordinal)) continue;
                using var body = world.bodies[key].AsGodotDictionary();
                hash.Add(key.AsString()); hash.Add(body.GetValueOrDefault("pose", Transform3D.Identity).AsTransform3D());
                hash.Add(body.GetValueOrDefault("enabled", false).AsBool());
                hash.Add(body.GetValueOrDefault("rid", default(Variant)).AsRid());
            }
        }
        return hash.ToHashCode();
    }

    internal void ApplyWind(Vector3 wind) => _worldWind = wind.IsFinite() ? wind : Vector3.Zero;

    internal void Evaluate(KiwiPhysicsCollisionWorld? world, bool force, Func<double, Transform3D>? authoredPose = null,
        long poseRevision = 0, double sceneTime = double.NaN, Func<string>? dependency = null, bool ignoreBake = false,
        ParticleSceneColliders? sceneColliders = null, Func<string, double, Transform3D>? linkedPose = null,
        IReadOnlyList<ParticleCpuMotion.Spawn>? external = null, double effectTime = double.NaN)
    {
        _eventQuery = null;
        double sampleTime = external == null ? _time : effectTime;
        double sampleStart = external == null ? _start : Start;
        float sampleAmount = external == null ? _amount : 1;
        SampleShaderClocks(sampleTime, sampleStart);
        if (!_enabled || _motion == null || !double.IsFinite(sampleTime) || !double.IsFinite(sampleStart) || sampleTime < sampleStart ||
            sampleAmount <= 0 || external != null && !CanReceiveEvents)
        { Hide(); return; }
        var pose = Pose();
        if (!pose.IsFinite() || Math.Abs(pose.Basis.Determinant()) < 1e-8f) { Hide(); return; }
        Transform3D inverse = pose.AffineInverse();
        _renderInverse = _worldSpace ? inverse : Transform3D.Identity;
        var config = _motion.Config;
        ParticleLinkedSurface.Snapshot? linked = null;
        if (_linkedActor.Length > 0)
        {
            linked = _linked.Read(_linkedSource, _canvas, config.Seed, _motion.Particles.Length,
                _dissolveAxis, _dissolveReverse, sceneTime, poseRevision,
                _dissolveSource ? _dissolveMode : 0, _dissolveNoiseScale, _dissolveNoiseMix,
                _dissolveMaskPath, _dissolveMaskChannel, _dissolveMaskInvert);
            if (linked == null) { Hide(); return; }
            if (_dissolveSource && _linkedSource != null)
                _dissolve.Apply(_linkedSource, linked, (float)Math.Clamp((_time - _start) / _dissolveDuration, 0, 1),
                    _dissolveEdge, _dissolveColor);
            else _dissolve.Restore();
            Transform3D transform = _worldSpace ? Transform3D.Identity : inverse * linked.Pose;
            if (_linkedRevision != linked.Revision || _linkedTransform != transform)
            {
                if (!transform.IsFinite() || Math.Abs(transform.Basis.Determinant()) < 1e-8f) { Hide(); return; }
                var normalBasis = transform.Basis.Inverse().Transposed();
                config.Points = new Vector3[linked.Points.Length];
                config.Normals = new Vector3[linked.Normals.Length];
                for (int i = 0; i < config.Points.Length; i++) config.Points[i] = transform * linked.Points[i];
                for (int i = 0; i < config.Normals.Length; i++) config.Normals[i] = (normalBasis * linked.Normals[i]).Normalized();
                config.LinkedSurface = true;
                config.BirthFractions = _dissolveSource ? linked.Fractions : Array.Empty<float>();
                config.BurstSpan = _dissolveSource ? _dissolveDuration : 0;
                _linkedRevision = linked.Revision; _linkedTransform = transform;
                _motion.Reset();
            }
        }
        else _dissolve.Restore();
        bool useBake = !ignoreBake && _bake != null && dependency != null && _bake.world_space == _worldSpace &&
            _bake.Contains(sceneTime) && _bake.dependency == dependency();
        if (_wasBaked && !useBake) { _motion.Reset(); _wasBaked = false; }
        Vector3 wind = _canvas ? new Vector3(_worldWind.X, -_worldWind.Z, 0) : _worldWind;
        Vector3 acceleration = _authoredGravity + (_worldSpace ? wind : pose.Basis.Orthonormalized().Inverse() * wind) * _windInfluence;
        if (_canvas) acceleration.Z = 0;
        if (!config.Gravity.IsEqualApprox(acceleration))
        {
            config.Gravity = acceleration;
            _motion.Reset();
        }
        Vector3 origin = _offset + (external == null ? _cueOffset : Vector3.Zero);
        if (external == null && linked == null && _hit is { } hit && hit.IsFinite())
        {
            if (_canvas)
            {
                var camera = _owner.GetViewport().GetCamera3D();
                if (camera != null && !camera.IsPositionBehind(hit))
                {
                    Vector2 projected = camera.UnprojectPosition(hit);
                    origin += inverse * new Vector3(projected.X, projected.Y, 0);
                }
            }
            else if (!_worldSpace) origin += inverse * hit;
        }
        Vector3 direction = config.Direction;
        Vector3? worldDirection = null;
        float speedScale = 1;
        if (external == null && !_canvas && _direction is { } heading && heading.IsFinite() && !heading.IsZeroApprox())
        {
            speedScale = Math.Clamp(heading.Length(), 0, 1000);
            if (_worldSpace) worldDirection = heading.Normalized();
            else direction = (inverse.Basis * heading).Normalized();
        }
        else if (external == null && _canvas && _direction is { } canvasHeading && canvasHeading.IsFinite() && !canvasHeading.IsZeroApprox() &&
                 _hit is { } screenOrigin && _owner.GetViewport().GetCamera3D() is { } camera &&
                 !camera.IsPositionBehind(screenOrigin) && !camera.IsPositionBehind(screenOrigin + canvasHeading.Normalized()))
        {
            Vector2 delta = camera.UnprojectPosition(screenOrigin + canvasHeading.Normalized()) - camera.UnprojectPosition(screenOrigin);
            Vector3 local = inverse.Basis * new Vector3(delta.X, delta.Y, 0);
            if (local.IsFinite() && !local.IsZeroApprox())
            { direction = local.Normalized(); speedScale = Math.Clamp(canvasHeading.Length(), 0, 1000); }
        }
        // World-space particles sample the authored hierarchy at each birth,
        // independent of the current emitter transform. Moving colliders and
        // weather still use the evaluated scene snapshot.
        Transform3D AtBirth(double birth)
        {
            Transform3D result = linked != null ? linkedPose?.Invoke(_linkedActor, sampleStart + birth) ?? linked.Pose :
                authoredPose?.Invoke(sampleStart + birth) ?? pose;
            if (!result.IsFinite() || Math.Abs(result.Basis.Determinant()) < 1e-8f) result = linked?.Pose ?? pose;
            if (external == null && linked == null && _hit is { } point && point.IsFinite()) result.Origin = point;
            return result;
        }
        Transform3D collisionPose = _worldSpace ? Transform3D.Identity : pose;
        Transform3D collisionInverse = _worldSpace ? Transform3D.Identity : inverse;
        int snapshot = config.Collision == 0 ? 0 : HashCode.Combine(Snapshot(world, collisionPose), sceneColliders?.Signature ?? 0);
        if (_worldSpace && (linked == null ? authoredPose == null : linkedPose == null))
            snapshot = HashCode.Combine(snapshot, linked?.Pose ?? pose);
        if (force || snapshot != _snapshot || _worldSpace && poseRevision != _poseRevision ||
            config.Collision != 0 && (_canvas || world == null || !world.space.IsValid))
        { _motion.Reset(); _snapshot = snapshot; _poseRevision = poseRevision; }

        bool Sweep(Vector3 from, Vector3 to, float radius, out ParticleCpuMotion.Contact contact)
        {
            contact = default;
            Vector3 a = collisionPose * from, b = collisionPose * to;
            Vector3 scale = collisionPose.Basis.Scale.Abs();
            float worldRadius = radius * Math.Max(.0001f, Math.Max(scale.X, Math.Max(scale.Y, scale.Z)));
            ParticleCpuMotion.Contact authoredContact = default;
            bool authoredHit = sceneColliders != null && sceneColliders.Sweep(_canvas, a, b, worldRadius,
                unchecked((uint)_collisionMask), out authoredContact);
            if (authoredHit)
                contact = new(collisionInverse * authoredContact.Position,
                    (collisionPose.Basis.Transposed() * authoredContact.Normal).Normalized());
            if (!_canvas && world != null && world.space.IsValid)
            {
                using var excluded = new Godot.Collections.Array();
                using var result = world.point_motion(_owner.actor?.id ?? "", a, b, worldRadius, 0, _collisionMask, excluded);
                using var hits = result["hits"].AsGodotArray();
                if (hits.Count > 0)
                {
                    using var entry = hits[0].AsGodotDictionary();
                    var normal = collisionPose.Basis.Transposed() * entry["normal"].AsVector3();
                    Vector3 position = result["position"].AsVector3();
                    if (!authoredHit || position.DistanceSquaredTo(a) < authoredContact.Position.DistanceSquaredTo(a))
                        contact = new(collisionInverse * position, normal.Normalized());
                    return true;
                }
            }
            if (authoredHit || a.IsEqualApprox(b)) return authoredHit;
            if (_canvas && _owner is ActorUIRuntime ui)
            {
                using var query = PhysicsRayQueryParameters2D.Create(new Vector2(a.X, a.Y), new Vector2(b.X, b.Y), unchecked((uint)_collisionMask));
                using var result = ui.anchor.GetWorld2D().DirectSpaceState.IntersectRay(query);
                if (result.Count == 0) return false;
                Vector2 p = result["position"].AsVector2(), n = result["normal"].AsVector2();
                var normal = new Vector3(n.X, n.Y, 0);
                contact = new(collisionInverse * (new Vector3(p.X, p.Y, 0) + normal * worldRadius), (collisionPose.Basis.Transposed() * normal).Normalized());
                return true;
            }
            if (!_canvas)
            {
                using var query = PhysicsRayQueryParameters3D.Create(a, b, unchecked((uint)_collisionMask));
                using var result = _owner.GetWorld3D().DirectSpaceState.IntersectRay(query);
                if (result.Count == 0) return false;
                Vector3 n = result["normal"].AsVector3();
                contact = new(collisionInverse * (result["position"].AsVector3() + n * worldRadius), (collisionPose.Basis.Transposed() * n).Normalized());
                return true;
            }
            return false;
        }
        double stop = _end < 0 ? double.PositiveInfinity : _end - sampleStart;
        List<ParticleCpuMotion.Spawn>? localBirths = null;
        if (external != null)
        {
            localBirths = new List<ParticleCpuMotion.Spawn>(Math.Min(external.Count, ParticleCpuMotion.MaximumEventBirths));
            foreach (var birth in external)
            {
                if (localBirths.Count >= ParticleCpuMotion.MaximumEventBirths) break;
                localBirths.Add(new ParticleCpuMotion.Spawn(birth.Time - sampleStart, birth.Id,
                    _worldSpace ? birth.Position : inverse * birth.Position,
                    _worldSpace ? birth.Velocity : inverse.Basis * birth.Velocity));
            }
        }
        _eventStart = sampleStart;
        _eventPose = _worldSpace ? Transform3D.Identity : pose;
        _eventQuery = new ParticleCpuMotion.Query(stop, sampleAmount, origin, direction, config.Collision == 0 ? null : Sweep,
            _worldSpace ? AtBirth : null, worldDirection, speedScale, localBirths);
        if (useBake && _bake!.TryApply(_motion, sceneTime))
        {
            _wasBaked = true;
            Draw();
            return;
        }
        if (_wasBaked) { _motion.Reset(); _wasBaked = false; }
        if (localBirths != null) _motion.SampleExternal(sampleTime - sampleStart, _eventQuery);
        else _motion.Sample(sampleTime - sampleStart, stop, sampleAmount, origin, direction, _eventQuery.Sweep,
            _eventQuery.PoseAtBirth, worldDirection, speedScale);
        Draw();
    }

    internal List<ParticleCpuMotion.Event> CollectRoute(ParticleCueGraph.NativeLink link, double earliest, double latest)
    {
        if (_motion == null || _eventQuery == null) return new();
        var events = _motion.CollectEvents(_eventQuery, (int)link.Mode, link.Interval, earliest - _eventStart, latest - _eventStart);
        for (int i = 0; i < events.Count; i++)
        {
            var hit = events[i];
            events[i] = hit with { Time = hit.Time + _eventStart, Position = _eventPose * hit.Position,
                Velocity = _eventPose.Basis * hit.Velocity, Normal = (_eventPose.Basis.Inverse().Transposed() * hit.Normal).Normalized() };
        }
        return events;
    }

    private Color ColorAt(ParticleCpuMotion.Particle p)
    {
        float t = Math.Clamp(p.Age / p.Life, 0, 1);
        float transition = Math.Clamp((_fade ? .64f : 1) / _transition, .01f, 1);
        Color color = _gradient ? _startColor.Lerp(_endColor, Math.Clamp(t / transition, 0, 1)) : _startColor;
        float fadeStart = _fadeStart < 0 ? (_gradient ? .64f : 0) : _fadeStart;
        if (_fade && t > fadeStart) color.A *= Math.Clamp((1 - t) / Math.Max(.001f, 1 - fadeStart), 0, 1);
        return color * _tint;
    }

    private void Draw()
    {
        if (_motion == null) return;
        int particles = 0, trails = 0;
        var camera = !_canvas ? _owner.GetViewport().GetCamera3D() : null;
        Basis cameraBasis = camera == null ? Basis.Identity :
            _worldSpace ? camera.GlobalBasis : _owner.GlobalBasis.Inverse() * camera.GlobalBasis;
        var slots = _motion.Particles;
        bool depthSort = _sortMode == ParticleRenderOrder.ViewDepth && camera != null && _node is Node3D;
        _depthAxis = depthSort ? ParticleRenderOrder.DepthAxis(((Node3D)_node).GlobalTransform * _renderInverse,
            -camera!.GlobalBasis.Z.Normalized()) : Vector3.Zero;
        bool sort = _sortMode is ParticleRenderOrder.Lifetime or ParticleRenderOrder.ReverseLifetime || depthSort;
        _sortTrails = depthSort && _trailKind != 0;
        _trailOrder?.Clear();
        if (sort)
        {
            _drawOrder ??= new List<DrawEntry>(ParticleCpuMotion.MaximumParticles);
            _drawOrder.Clear();
            for (int slot = 0; slot < slots.Length; slot++)
            {
                var p = slots[slot];
                if (p.Generation == long.MinValue) continue;
                _drawOrder.Add(new DrawEntry(ParticleRenderOrder.SortKey(_sortMode, p.Position, _depthAxis,
                    p.Life - p.Age, slot), slot));
            }
            _drawOrder.Sort(CompareDraw);
        }
        int count = sort ? _drawOrder!.Count : slots.Length;
        for (int index = 0; index < count; index++)
        {
            var p = slots[sort ? _drawOrder![index].Slot : index];
            if (p.Generation == long.MinValue) continue;
            if (p.Visible)
            {
                float scale = p.Size * Mathf.Lerp(1, _endSize, Math.Clamp(p.Age / p.Life, 0, 1));
                float angle = p.Angle + p.Spin * p.Age;
                if (_canvas)
                {
                    float stretch = _streak ? _streakLength : 1;
                    if (_streak && !p.Velocity.IsZeroApprox()) angle = Mathf.Atan2(p.Velocity.Y, p.Velocity.X) - Mathf.Pi / 2;
                    var x = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * scale;
                    var y = new Vector2(-x.Y, x.X) * stretch;
                    _mesh.SetInstanceTransform2D(particles, new Transform2D(x, y, new Vector2(p.Position.X, p.Position.Y)));
                }
                else
                {
                    Basis b = _geometry == 1 ? cameraBasis.Orthonormalized() * new Basis(Vector3.Back, angle) :
                        _geometry == 3 && !p.Velocity.IsZeroApprox() ? AxisBasis(p.Velocity.Normalized()) : new Basis(Vector3.Up, angle);
                    _mesh.SetInstanceTransform(particles, _renderInverse * new Transform3D(b.Scaled(Vector3.One * scale), p.Position));
                }
                if (_appearance.HasSheet) _mesh.SetInstanceCustomData(particles, _appearance.FrameData(p.Age));
                _mesh.SetInstanceColor(particles++, ColorAt(p));
            }
            if (_trailKind == 0 || p.TrailCount == 0) continue;
            for (int i = 1; i < p.TrailCount; i++)
                Segment(p, p.History(i - 1), p.History(i), cameraBasis.Z, ref trails);
            if (p.Visible)
                Segment(p, p.History(p.TrailCount - 1), new ParticleCpuMotion.TrailPoint(p.Position, p.Age), cameraBasis.Z, ref trails);
        }
        // Sort each depth-varying trail segment independently; sorting only
        // the particle heads would leave long crossing ribbons in slot order.
        if (_sortTrails && _trailOrder != null)
        {
            _trailOrder.Sort(CompareTrail);
            for (int i = 0; i < _trailOrder.Count; i++)
            {
                var entry = _trailOrder[i];
                _trails.SetInstanceTransform(i, entry.Pose);
                _trails.SetInstanceCustomData(i, entry.Data);
                _trails.SetInstanceColor(i, entry.Tint);
            }
        }
        _mesh.VisibleInstanceCount = particles;
        _trails.VisibleInstanceCount = trails;
        _node.Set("visible", particles > 0 || trails > 0);
    }

    private static ArrayMesh? _crossedRibbon;
    internal static ArrayMesh CrossedRibbon()
    {
        if (_crossedRibbon != null && GodotObject.IsInstanceValid(_crossedRibbon)) return _crossedRibbon;
        using var surface = new SurfaceTool();
        surface.Begin(Mesh.PrimitiveType.Triangles);
        foreach (bool second in new[] { false, true })
        {
            Vector3 cross = second ? Vector3.Back : Vector3.Up;
            Vector3 normal = Vector3.Right.Cross(cross);
            Vector2[] coordinates = [new(0, 0), new(1, 0), new(1, 1), new(0, 0), new(1, 1), new(0, 1)];
            foreach (var uv in coordinates)
            {
                surface.SetNormal(normal);
                surface.SetUV(uv);
                surface.AddVertex(Vector3.Right * (uv.X - .5f) + cross * (.5f - uv.Y));
            }
        }
        return _crossedRibbon = surface.Commit();
    }

    private static Basis AxisBasis(Vector3 y)
    {
        Vector3 x = y.Cross(Math.Abs(y.Z) < .95f ? Vector3.Back : Vector3.Right).Normalized();
        return new Basis(x, y, x.Cross(y).Normalized());
    }

    private void Segment(ParticleCpuMotion.Particle p, ParticleCpuMotion.TrailPoint a, ParticleCpuMotion.TrailPoint b, Vector3 cameraNormal, ref int count)
    {
        if (count >= _trails.InstanceCount) return;
        float duration = _motion!.Config.TrailDuration;
        float oldest = p.Age - duration;
        if (b.Age <= oldest) return;
        if (a.Age < oldest && b.Age > a.Age)
            a = new ParticleCpuMotion.TrailPoint(a.Position.Lerp(b.Position, (oldest - a.Age) / (b.Age - a.Age)), oldest);
        Vector3 delta = b.Position - a.Position;
        float length = delta.Length();
        if (length < .00001f || !float.IsFinite(length)) return;
        float weightA = Math.Clamp(1 - (p.Age - a.Age) / Math.Max(.001f, duration), 0, 1);
        float weightB = Math.Clamp(1 - (p.Age - b.Age) / Math.Max(.001f, duration), 0, 1);
        float width = p.Size * _trailWidth;
        Vector3 mid = (a.Position + b.Position) * .5f;
        var data = new Color(weightA, weightB, 0, 1);
        var tint = _startColor * _tint;
        if (_canvas)
        {
            Vector2 x = new(delta.X, delta.Y);
            Vector2 y = new Vector2(-x.Y, x.X).Normalized() * width;
            _trails.SetInstanceTransform2D(count, new Transform2D(x, y, new Vector2(mid.X, mid.Y)));
        }
        else
        {
            Basis basis;
            if (_trailKind == 2)
            {
                Basis axes = AxisBasis(delta / length);
                basis = new Basis(axes.X * width, delta, axes.Z * width);
            }
            else
            {
                Vector3 x = delta / length;
                Vector3 y = (_trailProfile == 1 ? Vector3.Up : cameraNormal).Cross(x).Normalized();
                if (y.IsZeroApprox()) y = AxisBasis(x).X;
                basis = new Basis(delta, y * width, x.Cross(y));
            }
            Transform3D pose = _renderInverse * new Transform3D(basis, mid);
            if (_sortTrails)
            {
                _trailOrder ??= new List<TrailEntry>();
                _trailOrder.Add(new TrailEntry(ParticleRenderOrder.SortKey(ParticleRenderOrder.ViewDepth, mid, _depthAxis, 0, count++),
                    pose, data, tint));
                return;
            }
            _trails.SetInstanceTransform(count, pose);
        }
        _trails.SetInstanceCustomData(count, data);
        _trails.SetInstanceColor(count++, tint);
    }

    private void ApplyCustomAppearance(Settings row)
    {
        int priority = ParticleRenderOrder.Priority(row);
        Material? head = _customHead.Resolve(row.GetValueOrDefault(ParticleCustomMaterial.HeadField, "").AsString(), _canvas, false, priority) ?? _headFallback;
        Material? trail = _trailKind == 0 ? _trailFallback :
            _customTrail.Resolve(row.GetValueOrDefault(ParticleCustomMaterial.TrailField, "").AsString(), _canvas, false, priority) ?? _trailFallback;
        if (_canvas)
        {
            var main = (MultiMeshInstance2D)_node; var tail = (MultiMeshInstance2D)_trailNode;
            if (main.Material != head) main.Material = head;
            if (tail.Material != trail) tail.Material = trail;
        }
        else
        {
            var main = (MultiMeshInstance3D)_node; var tail = (MultiMeshInstance3D)_trailNode;
            if (main.MaterialOverride != head) main.MaterialOverride = head;
            if (tail.MaterialOverride != trail) tail.MaterialOverride = trail;
        }
    }

    private void SampleShaderClocks(double time, double start)
    {
        _customHead.Clock.Sample(time, time - start);
        if (_trailKind != 0) _customTrail.Clock.Sample(time, time - start);
    }

    internal void RenderHistorical(byte[] frame)
    {
        SampleShaderClocks(_time, _start);
        _eventQuery = null;
        _dissolve.Restore();
        if (_motion == null || frame.Length < sizeof(int)) { Hide(); return; }
        Transform3D pose = _node is Node3D spatial ? spatial.GlobalTransform : Pose();
        if (!pose.IsFinite() || Math.Abs(pose.Basis.Determinant()) < 1e-8f) { Hide(); return; }
        using var stream = new System.IO.MemoryStream(frame, false);
        using var reader = new System.IO.BinaryReader(stream);
        if (!_motion.ReadFrame(reader, stream.Length)) { Hide(); return; }
        _renderInverse = pose.AffineInverse();
        _tint = Colors.White;
        Draw();
    }

    internal bool Capture(System.IO.BinaryWriter writer)
    {
        if (_motion == null) return false;
        _motion.WriteFrame(writer);
        return true;
    }

    public void Hide()
    {
        _eventQuery = null;
        _dissolve.Restore();
        _node.Set("visible", false);
        _motion?.Reset();
        _wasBaked = false;
        _mesh.VisibleInstanceCount = _trails.VisibleInstanceCount = 0;
    }

    public void Remove()
    {
        ClearLinked();
        DetachSource();
        _node.GetParent()?.RemoveChild(_node);
        _node.QueueFree();
    }
}
