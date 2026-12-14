using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Settings = Godot.Collections.Dictionary;

internal sealed partial class ParticleEmitterStack
{
    internal const string Property = "emitter_stack";
    internal const string ExportMarker = "kiwi_particle_stack_emitter";
    internal const int MaximumEmitters = 12;
    private static Texture2D? _softSprite;

    private static Gradient ParticleColorRamp(Color start, Color end, float transition, bool fade, float fadeStart)
    {
        var stops = new SortedSet<float> { 0, 1 };
        if (transition < .9999f) stops.Add(transition);
        if (fade && fadeStart > .0001f) stops.Add(fadeStart);
        if (fade && fadeStart < transition - .0002f) stops.Add((fadeStart + transition) * .5f);
        var offsets = new float[stops.Count];
        var colors = new Color[stops.Count];
        int index = 0;
        foreach (float at in stops)
        {
            offsets[index] = at;
            var color = start.Lerp(end, Math.Clamp(at / transition, 0, 1));
            if (fade && at > fadeStart) color.A *= Math.Clamp((1 - at) / (1 - fadeStart), 0, 1);
            colors[index++] = color;
        }
        return new Gradient { Offsets = offsets, Colors = colors };
    }

    private readonly ActorRuntime _owner;
    private readonly Dictionary<string, Emitter> _emitters = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IParticleVisualLayer> _visualLayers = new(StringComparer.Ordinal);
    private readonly List<ParticleCueGraph.WaveWindow> _waveWindows = new();
    private readonly bool _is2D;
    internal static bool SupportsTrails => RenderingServer.GetCurrentRenderingMethod() != "gl_compatibility";
    internal static bool SupportsCanvasCollision => RenderingServer.GetCurrentRenderingMethod() == "forward_plus";
    private long _graphKey = -1;
    private ParticleCueGraph? _graph;
    private ParticleCueGraph.NativeLink[] _nativeLinks = Array.Empty<ParticleCueGraph.NativeLink>();
    private bool _hadNativeLinks;

    private sealed class Emitter(Node node, ParticleProcessMaterial material, uint seed)
    {
        public readonly Node Node = node;
        public readonly ParticleProcessMaterial Material = material;
        public readonly uint Seed = seed;
        public uint AuthoredSeed = seed;
        public bool OverlapBursts, OverlapActive, BurstReplay;
        public int BurstIdentity;
        public long Signature = -1;
        public long SimulationSignature = -1;
        public long AppearanceSignature = -1;
        public StandardMaterial3D? DrawMaterial;
        public int MeshKind = -1;
        public (bool Fade, bool Gradient, Color Start, Color End, float Transition, float FadeStart)? Ramp;
        public (bool Soft, bool Additive)? Style;
        public (float Length, bool Soft)? CanvasStreakStyle;
        public Texture2D? CanvasStreakTexture;
        public string SpriteSheetPath = "";
        public KiwiSpriteSheet? SpriteSheet;
        public ShaderMaterial? SpatialSheetMaterial, StylizedMaterial, BlendHead;
        public readonly ParticleCustomMaterial CustomHead = new(), CustomTrail = new();
        public Material? DefaultDrawOverride;
        public ParticleCustomMaterial.ClockBinding ShaderClock;
        public long CustomAppearanceRevision;
        public (int Kind, int Sections, float Width)? TrailMesh;
        public (float Tail, float Taper)? TrailTaper;
        public Curve? TrailCurve;
        public RibbonTrailMesh.ShapeEnum DefaultRibbonShape;
        public string TrailTexturePath = "";
        public Texture2D? TrailTexture;
        public ulong TrailTextureChecked;
        public ulong TrailTextureStamp;
        public ulong TrailTextureRetryAt;
        public bool TrailTextureExists;
        public ParticleTrailTint? TrailTint;
        public string TrailMaterialPath = "";
        public ulong TrailMaterialChecked;
        public ulong TrailMaterialStamp;
        public ulong TrailMaterialRetryAt;
        public bool TrailMaterialExists;
        public StandardMaterial3D? TrailMaterial;
        public int TrailMaterialPriority;
        public BaseMaterial3D.TransparencyEnum TrailMaterialTransparency = BaseMaterial3D.TransparencyEnum.Alpha;
        public BaseMaterial3D.BlendModeEnum TrailMaterialBlend = BaseMaterial3D.BlendModeEnum.Mix;
        public Texture2D? TrailMaterialTexture;
        public Vector3 TrailMaterialUvScale = Vector3.One;
        public Vector3 TrailMaterialUvOffset;
        public float EndSize = float.NaN;
        public Mesh? PointSource;
        private Action? _pointSourceChanged;
        private bool _pointSourceCleanupAttached;
        public uint MeshSeed;
        public int MeshShape = -1;
        public (Texture2D Points, Texture2D? Normals, int Count)? MeshPoints;
        public double Start;
        public double End;
        public double CurrentStart = double.NegativeInfinity;
        public float AmountRatio = 1;
        public float RateRatio = 1;
        public float GraphAmount = 1;
        public Color AuthoredColor = Colors.White;
        public Vector3 AuthoredDirection = Vector3.Up;
        public float AuthoredSpeedMin;
        public float AuthoredSpeedMax, AuthoredSpread;
        public bool Enabled;
        public bool AuthoredEnabled;
        public bool AuthoredLocal;
        public Vector3 AuthoredOffset;
        public bool PositionFromGraph;
        public Vector3? GraphOffset;
        public Vector3? GraphPoint;
        public Vector3? GraphProjectionPoint;
        public Vector3? GraphDirection, GraphInheritedVelocity;
        public string GraphEventId = "";
        public float WindInfluence;
        public Vector3 AuthoredAcceleration;
        public double LastSeek = double.NaN;
        public ParticleTimelineReplay.Plan? LastReplay;
        public Emitter? Secondary;
        public bool IsSecondary;
        public ParticleCueGraph.NativeLink? Route;

        public void SetPointSource(Mesh? source)
        {
            if (PointSource == source) return;
            if (PointSource != null && GodotObject.IsInstanceValid(PointSource) && _pointSourceChanged != null)
                PointSource.Changed -= _pointSourceChanged;
            PointSource = source;
            if (source == null) { _pointSourceChanged = null; return; }
            if (!_pointSourceCleanupAttached)
            {
                _pointSourceCleanupAttached = true;
                Node.TreeExiting += () => SetPointSource(null);
            }
            _pointSourceChanged = () => { MeshShape = -1; Signature = -1; SimulationSignature = -1; };
            source.Changed += _pointSourceChanged;
        }
    }

    internal ParticleEmitterStack(ActorRuntime owner)
    {
        _owner = owner;
        _is2D = owner is ActorUIRuntime;
    }

    internal static Settings NewEmitter(bool is2D, string title) => new()
    {
        ["title"] = title, ["render_mode"] = 0, ["backend"] = 0, ["enabled"] = true, ["amount"] = 64, ["lifetime"] = 1.0,
        ["start"] = 0.0, ["end"] = -1.0, ["burst"] = false, ["local"] = true,
        ["overlap_bursts"] = false,
        ["rate"] = -1.0, ["seed"] = -1, ["lifetime_randomness"] = 0.0, ["emission_randomness"] = 0.0,
        ["shape"] = 0, ["radius"] = is2D ? 18.0 : .2,
        ["emission_actor"] = "", ["dissolve_source"] = false, ["dissolve_duration"] = 1.0,
        ["dissolve_axis"] = 1, ["dissolve_reverse"] = false, ["dissolve_edge_width"] = .03,
        ["dissolve_mode"] = 0, ["dissolve_noise_scale"] = 8.0, ["dissolve_noise_mix"] = .45,
        ["dissolve_mask"] = "", ["dissolve_mask_channel"] = 0, ["dissolve_mask_invert"] = false,
        ["dissolve_edge_color"] = new Color(1, .35f, .05f, 1),
        ["box_extents"] = Vector3.Zero, ["ring_axis"] = Vector3.Back, ["ring_height"] = is2D ? 1.0 : .5,
        ["ring_inner_ratio"] = .995, ["line_length"] = is2D ? 100.0 : 1.0,
        ["offset"] = Vector3.Zero, ["direction"] = is2D ? Vector3.Down : Vector3.Up,
        ["spread"] = 30.0, ["velocity"] = is2D ? 120.0 : 2.0, ["speed_randomness"] = .15,
        ["angle_min"] = 0.0, ["angle_max"] = 0.0, ["spin_min"] = 0.0, ["spin_max"] = 0.0,
        ["radial_accel"] = 0.0, ["tangential_accel"] = 0.0, ["orbit_velocity"] = 0.0,
        ["gravity"] = is2D ? Vector3.Up * 98 : Vector3.Down * 9.8f,
        ["size"] = is2D ? 4.0 : .08, ["size_randomness"] = 0.0, ["end_size"] = 1.0, ["fade"] = true,
        ["color"] = Colors.White, ["mesh"] = 0, ["streak_length"] = 4.0, ["canvas_streak"] = false, ["surface_normals"] = false,
        ["force"] = Vector3.Zero, ["physical_force"] = Vector3.Zero, ["mass"] = 1.0, ["damping"] = 0.0, ["turbulence"] = 0.0,
        ["turbulence_scale"] = 1.0, ["collision"] = 0, ["bounce"] = .35, ["friction"] = .15,
        ["collision_size"] = 1.0, ["cpu_collision_mask"] = 1,
        ["cpu_self_collision"] = false, ["cpu_rigid_feedback"] = false,
        ["cpu_fog_actor"] = "", ["cpu_fog_mass_rate"] = 0.0, ["cpu_fog_velocity"] = 1.0, ["cpu_fog_temperature"] = 0.0,
        ["cpu_fluid_actor"] = "", ["cpu_fluid_drag"] = 0.0, ["cpu_fluid_buoyancy"] = 0.0, ["cpu_fluid_feedback"] = false,
        ["cpu_powder_actor"] = "", ["cpu_powder_feedback"] = false,
        ["cpu_deformable_actor"] = "", ["cpu_deformable_feedback"] = false,
        ["appearance_style"] = 0, ["style_outline"] = new Color(.08f, .08f, .13f, 1), ["style_outline_width"] = .1, ["style_detail"] = .6,
        ["style_bands"] = 3.0, ["style_pixel_grid"] = 12.0, ["style_emission"] = 0.0,
        ["sprite"] = false, ["sprite_sheet"] = "", ["additive"] = false, ["gradient"] = false, ["end_color"] = Colors.White, ["color_transition_speed"] = 1.0, ["fade_start"] = -1.0,
        ["depth_fade"] = 0.0, ["lighting"] = false,
        [ParticleBlend.BlendField] = 0, [ParticleBlend.CoverageField] = 0, [ParticleBlend.CutoffField] = .5,
        [ParticleCustomMaterial.HeadField] = "", [ParticleCustomMaterial.TrailField] = "",
        [ParticleRenderOrder.SortField] = 0, [ParticleRenderOrder.PriorityField] = 0, [ParticleRenderOrder.PrepassField] = false,
        ["trail"] = 0, ["trail_time"] = .25, ["trail_width"] = 1.0, ["trail_sections"] = 6,
        ["trail_tail_width"] = .02, ["trail_taper"] = 1.0, ["trail_ribbon_shape"] = 0,
        ["trail_texture"] = "", ["trail_repeat"] = 1.0, ["trail_subdivisions"] = 2,
        ["trail_material"] = "",
        ["trail_head_tint"] = Colors.White, ["trail_tail_tint"] = new Color(1, 1, 1, 0),
        ["wind_influence"] = 0.0, ["use_attractors"] = true,
        ["wave_physics"] = false, ["wave_impulse"] = 8.0, ["wave_falloff"] = 1.0, ["wave_mask"] = 1, ["wave_shape_contact"] = true, ["wave_fluid"] = true, ["wave_powder"] = true,
        ["wave_occlusion"] = 0.0, ["wave_refraction"] = 0.0,
        ["bolt_end"] = is2D ? new Vector3(112, -80, 0) : new Vector3(2, 1, 0),
        ["bolt_start_actor"] = "", ["bolt_end_actor"] = "",
        ["bolt_targets"] = Array.Empty<string>(), ["bolt_target_radius"] = is2D ? 150.0 : 10.0,
        ["bolt_branches"] = 3, ["bolt_roughness"] = .36, ["bolt_flicker"] = 12.0,
        ["bolt_segments"] = 16, ["bolt_branch_length"] = 1.0, ["bolt_bend"] = 0.0, ["bolt_brightness"] = 1.0,
        ["bolt_continuous"] = false, ["bolt_repeat"] = 0.0, ["bolt_fade_in"] = 0.0, ["bolt_fade_out"] = -1.0,
        ["bolt_pulse_rate"] = 0.0, ["bolt_pulse_depth"] = 0.0, ["bolt_pulse_phase"] = 0.0,
        ["bolt_seed"] = 1, ["bolt_light_energy"] = 0.0,
        ["bolt_damage_energy"] = 0.0, ["bolt_damage_mask"] = 1
    };

    private static Variant Value(Settings row, string key, Variant fallback = default) =>
        row.TryGetValue(key, out var value) ? value : fallback;

    // Saved dictionaries and animation keys are not restricted to the inspector's
    // bounds. Keep invalid values out of native particle resources.
    internal static float Number(Settings row, string key, float fallback, float min, float max)
    {
        float value = Value(row, key, fallback).AsSingle();
        return float.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
    }

    internal static Vector3 Vector(Settings row, string key, Vector3 fallback, float limit = 10000)
    {
        Vector3 value = Value(row, key, fallback).AsVector3();
        if (!value.IsFinite()) return fallback;
        return new Vector3(Math.Clamp(value.X, -limit, limit), Math.Clamp(value.Y, -limit, limit),
            Math.Clamp(value.Z, -limit, limit));
    }

    internal static Color Tint(Settings row, string key, Color fallback)
    {
        Color value = Value(row, key, fallback).AsColor();
        return float.IsFinite(value.R) && float.IsFinite(value.G) && float.IsFinite(value.B) && float.IsFinite(value.A)
            ? new Color(Math.Clamp(value.R, 0, 16), Math.Clamp(value.G, 0, 16), Math.Clamp(value.B, 0, 16), Math.Clamp(value.A, 0, 1))
            : fallback;
    }

    private long _linkedGraphRevision = -1;
    private long _authoredGraphKey = -1;

    internal static bool BaseEnabled(Settings values)
    {
        if (!values.TryGetValue(Property, out var raw) || raw.VariantType != Variant.Type.Dictionary) return true;
        using var stack = raw.AsGodotDictionary();
        return Value(stack, "base_enabled", true).AsBool();
    }

    internal void Update(Settings values, double localTime)
    {
        using var stack = Value(values, Property, new Settings()).AsGodotDictionary();
        using var rows = Value(stack, "rows", new Settings()).AsGodotDictionary();
        string[] order = Value(stack, "order", Array.Empty<string>()).AsStringArray();
        using var graph = Value(stack, "graph", new Settings()).AsGodotDictionary();
        long authoredKey = unchecked((uint)GD.Hash(graph));
        long linkedRevision = ParticleLinkedSubgraph.Revision;
        if (_authoredGraphKey != authoredKey || _linkedGraphRevision != linkedRevision)
        {
            _authoredGraphKey = authoredKey;
            long executionKey = RuntimeGraphKey(graph);
            if (_graphKey != executionKey || _linkedGraphRevision != linkedRevision)
            {
                _graphKey = executionKey;
                _linkedGraphRevision = linkedRevision;
                _graph = graph.Count == 0 ? null : ParticleCueGraph.Compile(graph);
                _nativeLinks = ParticleCueGraph.NativeLinks(graph);
            }
        }
        var live = new HashSet<string>(StringComparer.Ordinal);
        var liveVisuals = new HashSet<string>(StringComparer.Ordinal);
        int budget = 16384;
        int cpuBudget = 512;
        bool globalEnabled = Value(values, "emitting", true).AsBool();

        foreach (string id in order)
        {
            if (live.Count + liveVisuals.Count >= MaximumEmitters) break;
            if (!rows.TryGetValue(id, out var item) || item.VariantType != Variant.Type.Dictionary ||
                live.Contains(id) || liveVisuals.Contains(id)) continue;
            using var authoredRow = item.AsGodotDictionary();
            using var row = ParticleAppearanceLinks.IsLinked(authoredRow) ? ParticleAppearanceLinks.EffectiveRow(authoredRow, _is2D) : item.AsGodotDictionary();
            int kind = row.GetValueOrDefault("render_mode", 0).AsInt32();
            if (kind == 0 && Value(row, "backend", 0).AsInt32() is 1 or 2)
            {
                if (cpuBudget <= 0) continue;
                kind = ParticleCpuLayer.LayerKind;
            }
            if (kind == 1 || kind == 2 && !_is2D || kind == ParticleBolt.LayerKind || kind == ParticleCpuLayer.LayerKind)
            {
                liveVisuals.Add(id);
                if (_visualLayers.TryGetValue(id, out var prior) && prior.Kind != kind)
                {
                    prior.Remove();
                    _visualLayers.Remove(id);
                }
                if (!_visualLayers.TryGetValue(id, out var layer))
                {
                    layer = kind switch
                    {
                        ParticleCpuLayer.LayerKind => new ParticleCpuLayer(_owner, id),
                        ParticleBolt.LayerKind => new ParticleBolt(_owner, id),
                        _ => new ParticleWave(_owner, id, kind)
                    };
                    _visualLayers.Add(id, layer);
                }
                if (layer is ParticleCpuLayer cpu)
                {
                    int capacity = Math.Clamp(Value(row, "amount", 64).AsInt32(), 1, Math.Min(cpuBudget, ParticleCpuMotion.MaximumParticles));
                    cpuBudget -= capacity;
                    cpu.Configure(row, globalEnabled, capacity);
                }
                else layer.Configure(row, globalEnabled);
                if (_graph?.HasSceneSource(id) != true && layer is not ParticleBolt { HasActorLinks: true, FollowedScene: true })
                    ApplyVisualWindow(layer, id, localTime, null);
                continue;
            }
            if (budget <= 0) continue;
            live.Add(id);
            int amount = Math.Clamp(Value(row, "amount", 64).AsInt32(), 1, Math.Min(4096, budget));
            budget -= amount;
            if (!_emitters.TryGetValue(id, out var emitter))
            {
                emitter = Create(id);
                _emitters.Add(id, emitter);
            }

            long signature = unchecked((uint)GD.Hash(row)) * 4097L + amount;
            if (emitter.Signature != signature)
            {
                using var simulation = row.Duplicate();
                simulation.Remove("title");
                simulation.Remove("enabled");
                simulation.Remove("depth_fade");
                simulation.Remove("lighting");
                simulation.Remove("trail_tail_width");
                simulation.Remove("trail_taper");
                simulation.Remove("trail_ribbon_shape");
                simulation.Remove("trail_texture");
                simulation.Remove("trail_material");
                simulation.Remove("trail_repeat");
                simulation.Remove("trail_head_tint");
                simulation.Remove("trail_tail_tint");
                simulation.Remove("color_transition_speed");
                simulation.Remove("fade_start");
                simulation.Remove("streak_length");
                simulation.Remove(ParticleRenderOrder.SortField);
                simulation.Remove(ParticleRenderOrder.PriorityField);
                simulation.Remove(ParticleRenderOrder.PrepassField);
                simulation.Remove(ParticleBlend.BlendField);
                simulation.Remove(ParticleBlend.CoverageField);
                simulation.Remove(ParticleBlend.CutoffField);
                simulation.Remove(ParticleCustomMaterial.HeadField);
                simulation.Remove(ParticleCustomMaterial.TrailField);
                foreach (string key in ParticleRenderStyle.Fields) simulation.Remove(key);
                long simulationSignature = unchecked((uint)GD.Hash(simulation)) * 4097L + amount;
                using var appearance = new Godot.Collections.Array
                {
                    Value(row, "color_transition_speed", 1.0), Value(row, "fade_start", -1.0), Value(row, "streak_length", 4.0)
                };
                long appearanceSignature = unchecked((uint)GD.Hash(appearance));
                bool simulationChanged = emitter.SimulationSignature != simulationSignature;
                if (simulationChanged || emitter.AppearanceSignature != appearanceSignature)
                {
                    foreach (string key in new[] { "color_transition_speed", "fade_start", "streak_length" })
                        if (row.TryGetValue(key, out var authored)) simulation[key] = authored;
                    Apply(emitter, simulation, amount);
                    emitter.SimulationSignature = simulationSignature;
                    emitter.AppearanceSignature = appearanceSignature;
                    // Native particle state may contain already evaluated color and
                    // scale data. Re-evaluate paused effects after appearance edits.
                    emitter.LastSeek = double.NaN;
                }
                if (emitter.DrawMaterial is { } defaultMaterial)
                    ApplyParticleAppearance(emitter, row, defaultMaterial);
                else if (emitter.Node is GpuParticles2D canvas)
                {
                    if (emitter.SpriteSheet is { } sprite)
                    {
                        emitter.StylizedMaterial = null;
                        canvas.Material = sprite.ParticleMaterial(false, canvas.Material as ShaderMaterial,
                            ParticleBlend.Resolve(row), ParticleBlend.Coverage(row), ParticleBlend.Cutoff(row));
                    }
                    else if (ParticleRenderStyle.Mode(row) != 0)
                    {
                        emitter.StylizedMaterial = ParticleRenderStyle.Configure(row, true, true, emitter.StylizedMaterial);
                        canvas.Material = emitter.StylizedMaterial;
                    }
                    else canvas.Material = ParticleBlend.CanvasHead(row, canvas.Material);
                }
                emitter.DefaultDrawOverride = emitter.Node is GpuParticles2D canvasNode ? canvasNode.Material : ((GpuParticles3D)emitter.Node).MaterialOverride;
                ParticleRenderOrder.ApplyNative(emitter.Node, row);
                emitter.Signature = signature;
            }
            else if (emitter.DrawMaterial is { UseParticleTrails: true } trailMaterial &&
                (emitter.TrailTexturePath.Length > 0 && Time.GetTicksMsec() - emitter.TrailTextureChecked >= 1000 ||
                 emitter.TrailMaterialPath.Length > 0 && Time.GetTicksMsec() - emitter.TrailMaterialChecked >= 1000))
            {
                // Refresh edited project assets without resetting simulation.
                ApplyParticleAppearance(emitter, row, trailMaterial);
                emitter.DefaultDrawOverride = ((GpuParticles3D)emitter.Node).MaterialOverride;
            }
            ApplyCustomAppearance(emitter, row);
            emitter.AuthoredEnabled = globalEnabled && Value(row, "enabled", true).AsBool();
        }

        foreach (string id in new List<string>(_emitters.Keys))
        {
            if (live.Contains(id)) continue;
            ClearOverlap(id);
            _emitters[id].TrailTint?.Dispose();
            _emitters[id].SetPointSource(null);
            var node = _emitters[id].Node;
            node.GetParent()?.RemoveChild(node);
            node.QueueFree();
            _emitters.Remove(id);
        }
        foreach (string id in new List<string>(_visualLayers.Keys))
        {
            if (liveVisuals.Contains(id)) continue;
            _visualLayers[id].Remove();
            _visualLayers.Remove(id);
        }

        ApplyNativeLinks();
        ConfigureCpuGpuRoutes();
        PrepareOverlapBudget(16384 - budget);
        foreach (var (id, emitter) in _emitters)
            if (!emitter.IsSecondary && !_cpuGpuTargets.Contains(id) && _graph?.HasSceneSource(id) != true) ApplyWindow(emitter, id, localTime, null);
    }

    private static uint RuntimeGraphKey(Settings graph)
    {
        using var runtime = graph.Duplicate(false);
        runtime.Remove("comments");
        runtime.Remove("editor_view");
        using var source = ParticleCueGraph.Nodes(graph);
        using var nodes = new Settings();
        foreach (var (id, raw) in source)
        {
            if (raw.VariantType != Variant.Type.Dictionary) continue;
            using var authored = raw.AsGodotDictionary();
            using var node = authored.Duplicate(false);
            node.Remove("position");
            node.Remove("label");
            node.Remove("collapsed");
            nodes[id] = node;
        }
        runtime["nodes"] = nodes;
        return unchecked((uint)GD.Hash(runtime));
    }

    internal void ApplySceneCues(double localTime, Func<ParticleCueGraph.SceneQuery, IReadOnlyList<ParticleCueGraph.SceneCue>> source,
        Func<string, ActorRuntime?>? lookup = null)
    {
        foreach (var (id, emitter) in _emitters)
            if (!emitter.IsSecondary && !_cpuGpuTargets.Contains(id) && _graph?.HasSceneSource(id) == true) ApplyWindow(emitter, id, localTime, source);
        foreach (var (id, layer) in _visualLayers)
        {
            if (layer is ParticleCpuLayer cpu) cpu.ResolveSource(lookup);
            if (_graph?.HasSceneSource(id) == true || layer is ParticleBolt { HasActorLinks: true })
                ApplyVisualWindow(layer, id, localTime, source, lookup);
        }
    }

    private void ApplyVisualWindow(IParticleVisualLayer visual, string id, double time,
        Func<ParticleCueGraph.SceneQuery, IReadOnlyList<ParticleCueGraph.SceneCue>>? source,
        Func<string, ActorRuntime?>? lookup = null)
    {
        double start = visual.Start;
        if (visual is ParticleCpuLayer cpu)
        {
            if (_graph != null && _graph.InspectWindow(id, time, start, source, out var cue))
                cpu.QueueSample(time, cue.Start, cue.Amount, cue.Position, cue.Offset ?? Vector3.Zero, cue.Direction, cue.Tint,
                    cue.Event?.Info?.Id ?? "");
            else cpu.Sample(time, start, 1, null);
            return;
        }
        if (visual is ParticleWave wave && _graph != null &&
            _graph.TryWaveWindows(id, time, time, start, wave.Lifetime, source, _waveWindows))
        {
            wave.SampleWindows(time, _waveWindows);
            return;
        }
        float amount = 1;
        Vector3? point = null, offset = null;
        Color? tint = null;
        if (_graph != null && _graph.TryWindow(id, time, start, source, out double eventTime, out _, out point, out amount, out offset, out tint))
            start = eventTime;
        if (visual is ParticleBolt bolt) bolt.SampleLinked(time, start, amount, point, lookup, offset ?? Vector3.Zero, tint);
        else visual.Sample(time, start, amount, point, offset ?? Vector3.Zero);
    }

    private void ApplyWindow(Emitter emitter, string id, double localTime,
        Func<ParticleCueGraph.SceneQuery, IReadOnlyList<ParticleCueGraph.SceneCue>>? source)
    {
        if (ApplyOverlappingBursts(emitter, id, localTime, source)) return;
        ClearOverlap(id);
        RestoreBurstSeed(emitter);
        double start = emitter.Start;
        float amount = 1;
        Vector3? point = null, offset = null, worldDirection = null, projectionPoint = null;
        Color? tint = null;
        string eventId = "";
        if (_graph != null && _graph.InspectWindow(id, localTime, emitter.Start, source, out var cue))
        {
            start = cue.Start;
            point = cue.Position;
            amount = cue.Amount;
            offset = cue.Offset;
            tint = cue.Tint;
            worldDirection = cue.Direction;
            projectionPoint = cue.Event?.Point;
            eventId = cue.Event?.Info?.Id ?? "";
        }
        ApplyCue(emitter, localTime, start, amount, point, offset, worldDirection, projectionPoint, tint, eventId, false);
    }

    private void ApplyCue(Emitter emitter, double localTime, double start, float amount, Vector3? point,
        Vector3? offset, Vector3? worldDirection, Vector3? projectionPoint, Color? tint, string eventId, bool retainTail,
        bool canvasWorld = false, Vector3? inheritedVelocity = null)
    {
        SetAmount(emitter, amount);
        var color = emitter.AuthoredColor * (tint ?? Colors.White);
        if (emitter.Material.Color != color)
        {
            emitter.Material.Color = color;
            emitter.LastSeek = double.NaN;
        }
        var position = emitter.AuthoredOffset + (offset ?? Vector3.Zero);
        if (emitter.Node is GpuParticles3D spatial)
        {
            if (point is { } hit) spatial.GlobalPosition = hit + _owner.GlobalBasis * position;
            else if (offset.HasValue || emitter.PositionFromGraph) spatial.Position = position;
            var direction = emitter.AuthoredDirection;
            if (worldDirection is { } heading && Math.Abs(spatial.GlobalBasis.Determinant()) > 1e-8)
            {
                var localDirection = spatial.GlobalBasis.Inverse() * heading;
                if (localDirection.IsFinite() && !localDirection.IsZeroApprox()) direction = localDirection.Normalized();
            }
            if (emitter.Material.Direction != direction) emitter.Material.Direction = direction;
            float factor = worldDirection is { } eventDirection && eventDirection.IsFinite() && !eventDirection.IsZeroApprox()
                ? Math.Clamp(eventDirection.Length(), 0, 1000) : 1;
            float minSpeed = Math.Clamp(emitter.AuthoredSpeedMin * factor, 0, 5000);
            float maxSpeed = Math.Clamp(emitter.AuthoredSpeedMax * factor, 0, 5000);
            if (emitter.Material.InitialVelocityMin != minSpeed) emitter.Material.InitialVelocityMin = minSpeed;
            if (emitter.Material.InitialVelocityMax != maxSpeed) emitter.Material.InitialVelocityMax = maxSpeed;
        }
        else if (emitter.Node is GpuParticles2D canvas && _owner is ActorUIRuntime ui)
        {
            // Scene events carry 3D world coordinates. Project them through the
            // camera of the actual output viewport instead of treating world
            // units as canvas pixels. Behind-camera events keep the authored
            // canvas position and direction.
            var camera = _owner.GetViewport()?.GetCamera3D();
            Vector3? projectionOrigin = point ?? projectionPoint;
            bool project = !canvasWorld && projectionOrigin is { } hit && hit.IsFinite() && camera != null && !camera.IsPositionBehind(hit);
            if (canvasWorld && point is { } canvasHit && canvasHit.IsFinite())
            {
                var localOffset = new Vector2(position.X, position.Y);
                var transformedOffset = ui.anchor.ToGlobal(localOffset) - ui.anchor.GlobalPosition;
                canvas.GlobalPosition = new Vector2(canvasHit.X, canvasHit.Y) + transformedOffset;
            }
            else if (project && point.HasValue)
            {
                Vector2 localOffset = new(position.X, position.Y);
                Vector2 transformedOffset = ui.anchor.ToGlobal(localOffset) - ui.anchor.GlobalPosition;
                canvas.GlobalPosition = camera!.UnprojectPosition(point!.Value) + transformedOffset;
            }
            else if (offset.HasValue || emitter.PositionFromGraph)
                canvas.Position = new Vector2(position.X, position.Y);

            Vector3 direction = emitter.AuthoredDirection;
            float factor = 1;
            if (project && worldDirection is { } heading && heading.IsFinite() && !heading.IsZeroApprox())
            {
                Vector3 origin = projectionOrigin!.Value;
                Vector3 endpoint = origin + heading.Normalized();
                if (!camera!.IsPositionBehind(endpoint))
                {
                    Vector2 screenDirection = camera.UnprojectPosition(endpoint) - camera.UnprojectPosition(origin);
                    if (screenDirection.IsFinite() && !screenDirection.IsZeroApprox())
                    {
                        // Convert a screen vector to the emitter's local axes.
                        Vector2 local = ui.anchor.ToLocal(ui.anchor.GlobalPosition + screenDirection) - ui.anchor.ToLocal(ui.anchor.GlobalPosition);
                        if (local.IsFinite() && !local.IsZeroApprox())
                        {
                            local = local.Normalized();
                            direction = new Vector3(local.X, local.Y, 0);
                            factor = Math.Clamp(heading.Length(), 0, 1000);
                        }
                    }
                }
            }
            if (emitter.Material.Direction != direction) emitter.Material.Direction = direction;
            float minSpeed = Math.Clamp(emitter.AuthoredSpeedMin * factor, 0, 5000);
            float maxSpeed = Math.Clamp(emitter.AuthoredSpeedMax * factor, 0, 5000);
            if (emitter.Material.InitialVelocityMin != minSpeed) emitter.Material.InitialVelocityMin = minSpeed;
            if (emitter.Material.InitialVelocityMax != maxSpeed) emitter.Material.InitialVelocityMax = maxSpeed;
        }
        emitter.Material.Spread = emitter.AuthoredSpread;
        if (inheritedVelocity is { } inherited && inherited.IsFinite() && CanInheritFixedVelocity(emitter))
        {
            Vector3 local = Vector3.Zero;
            bool valid = false;
            if (emitter.Node is GpuParticles3D spatialNode && Math.Abs(spatialNode.GlobalBasis.Determinant()) > 1e-8)
            { local = spatialNode.GlobalBasis.Inverse() * inherited; valid = local.IsFinite(); }
            else if (emitter.Node is GpuParticles2D canvasNode && Math.Abs(canvasNode.GlobalTransform.Determinant()) > 1e-8)
            {
                Vector2 v = canvasNode.ToLocal(canvasNode.GlobalPosition + new Vector2(inherited.X, inherited.Y));
                local = new Vector3(v.X, v.Y, 0); valid = local.IsFinite();
            }
            if (valid)
            {
                var velocity = emitter.AuthoredDirection * emitter.AuthoredSpeedMax + local;
                float speed = velocity.Length();
                if (float.IsFinite(speed))
                {
                    emitter.Material.Direction = speed > .000001f ? velocity / speed : emitter.AuthoredDirection;
                    emitter.Material.InitialVelocityMin = emitter.Material.InitialVelocityMax = Math.Min(5000, speed);
                    emitter.Material.Spread = 0;
                }
            }
        }
        emitter.PositionFromGraph = point.HasValue || offset.HasValue;
        bool enabled = emitter.AuthoredEnabled && amount > 0 && double.IsFinite(start) && localTime >= start &&
            (emitter.End < 0 || (retainTail ? start : localTime) < emitter.End);
        bool changed = emitter.CurrentStart != start || emitter.GraphOffset != offset ||
            emitter.GraphEventId != eventId || emitter.GraphPoint != point || emitter.GraphDirection != worldDirection ||
            emitter.GraphInheritedVelocity != inheritedVelocity ||
            _is2D && emitter.GraphProjectionPoint != projectionPoint;
        if (retainTail && enabled && (changed || !emitter.Enabled)) emitter.BurstReplay = true;
        if (enabled && emitter.Enabled && changed)
        {
            emitter.Node.Call("restart", true);
            ResetSecondaryParticles(emitter);
            emitter.LastSeek = double.NaN;
        }
        emitter.GraphOffset = offset;
        emitter.GraphPoint = point;
        emitter.GraphProjectionPoint = projectionPoint;
        emitter.GraphDirection = worldDirection;
        emitter.GraphInheritedVelocity = inheritedVelocity;
        emitter.GraphEventId = eventId;
        emitter.CurrentStart = start;
        SetEnabled(emitter, enabled);
        for (var secondary = emitter.Secondary; secondary != null; secondary = secondary.Secondary)
        {
            enabled &= secondary.AuthoredEnabled;
            SetEnabled(secondary, enabled);
        }
    }

    private static void SetAmount(Emitter emitter, float amount)
    {
        emitter.GraphAmount = float.IsFinite(amount) ? Math.Clamp(amount, 0, 1) : 0;
        float ratio = emitter.GraphAmount * emitter.RateRatio;
        if (emitter.AmountRatio == ratio) return;
        emitter.AmountRatio = ratio;
        emitter.LastSeek = double.NaN;
        if (emitter.Node is GpuParticles3D spatial) spatial.AmountRatio = ratio;
        else if (emitter.Node is GpuParticles2D canvas) canvas.AmountRatio = ratio;
    }

    private void ApplyNativeLinks()
    {
        if (_nativeLinks.Length == 0 && !_hadNativeLinks) return;
        var links = new Dictionary<Emitter, (Emitter Target, ParticleCueGraph.NativeLink Data)>();
        var targets = new HashSet<Emitter>();
        foreach (var link in _nativeLinks)
        {
            if (!_emitters.TryGetValue(link.Source, out var source) || !_emitters.TryGetValue(link.Target, out var target)
                || links.ContainsKey(source) || targets.Contains(target)) continue;
            var tail = target;
            while (links.TryGetValue(tail, out var next)) tail = next.Target;
            if (tail == source) continue;
            targets.Add(target);
            links.Add(source, (target, link));
        }
        bool supported = ParticleCueGraph.SupportsSubEmitters;
        _hadNativeLinks = links.Count > 0;
        foreach (var emitter in _emitters.Values)
        {
            // Unsupported renderers cannot route native sub-emissions. Keep
            // the target's ordinary timeline emission available instead of
            // silently disabling it as a secondary emitter.
            bool secondary = supported && targets.Contains(emitter);
            if (secondary != emitter.IsSecondary)
            {
                SetEnabled(emitter, false);
                emitter.IsSecondary = secondary;
                if (secondary) SetAmount(emitter, 1);
                emitter.Node.Call("restart", true);
                emitter.Node.Set("emitting", false);
            }
            bool routed = links.TryGetValue(emitter, out var link);
            Emitter? target = routed && supported ? link.Target : null;
            // RenderingDevice clears the downstream emission buffer on every simulation dispatch.
            // A routed source must dispatch once per rendered frame so low frame rates cannot overwrite a burst.
            int fixedFps = target == null ? 60 : 0;
            if (emitter.Node is GpuParticles3D spatial && spatial.FixedFps != fixedFps) spatial.FixedFps = fixedFps;
            else if (emitter.Node is GpuParticles2D canvas && canvas.FixedFps != fixedFps) canvas.FixedFps = fixedFps;
            if (emitter.Secondary != target)
            {
                emitter.Secondary = target;
                using NodePath path = target == null ? new NodePath() : emitter.Node.GetPathTo(target.Node);
                emitter.Node.Set("sub_emitter", path);
                emitter.LastSeek = double.NaN;
            }
            bool local = emitter.AuthoredLocal && !(supported && (routed || secondary)) &&
                !_cpuGpuTargets.Any(id => _emitters.TryGetValue(id, out var child) && child == emitter);
            if (emitter.Node.Get("local_coords").AsBool() != local) emitter.Node.Set("local_coords", local);
            var material = emitter.Material;
            material.SubEmitterMode = routed && supported && link.Target.AuthoredEnabled ? link.Data.Mode : 0;
            ParticleCueGraph.NativeLink? route = routed ? link.Data : null;
            if (emitter.Route == route) continue;
            emitter.Route = route;
            emitter.LastSeek = double.NaN;
            if (!routed) continue;
            material.SubEmitterKeepVelocity = link.Data.InheritVelocity;
            material.SubEmitterFrequency = link.Data.Interval;
            material.SubEmitterAmountAtStart = link.Data.Count;
            material.SubEmitterAmountAtEnd = link.Data.Count;
            material.SubEmitterAmountAtCollision = link.Data.Count;
        }
    }

    private Emitter Create(string id)
    {
        var process = new ParticleProcessMaterial { ParticleFlagDisableZ = _is2D };
        Node node;
        if (_owner is ActorUIRuntime ui)
        {
            node = new GpuParticles2D { Visible = false, Emitting = false, ProcessMaterial = process, UseFixedSeed = true, FixedFps = 60 };
            ui.anchor.AddChild(node);
        }
        else
        {
            node = new GpuParticles3D
            {
                Visible = false, Emitting = false, ProcessMaterial = process, UseFixedSeed = true, FixedFps = 60,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            _owner.AddChild(node);
        }
        node.SetMeta(ExportMarker, true);
        node.SetMeta("kiwi_particle_emitter_id", id);
        return new Emitter(node, process, unchecked((uint)GD.Hash(id)));
    }

    private void Apply(Emitter emitter, Settings row, int amount)
    {
        var node = emitter.Node;
        double lifetime = Value(row, "lifetime", 1.0).AsDouble();
        lifetime = double.IsFinite(lifetime) ? Math.Clamp(lifetime, .05, 30) : 1;
        bool burst = Value(row, "burst", false).AsBool();
        emitter.OverlapBursts = burst && Value(row, "overlap_bursts", false).AsBool();
        bool local = Value(row, "local", true).AsBool();
        emitter.AuthoredLocal = local;
        emitter.Start = Math.Max(0, Value(row, "start", 0.0).AsDouble());
        emitter.End = Value(row, "end", -1.0).AsDouble();
        if (!double.IsFinite(emitter.Start)) emitter.Start = 0;
        if (!double.IsFinite(emitter.End)) emitter.End = -1;
        var offset = Vector(row, "offset", Vector3.Zero);
        emitter.AuthoredOffset = offset;
        var process = emitter.Material;
        var direction = Vector(row, "direction", _is2D ? Vector3.Down : Vector3.Up);
        if (_is2D) direction.Z = 0;
        emitter.AuthoredDirection = direction.IsZeroApprox() ? (_is2D ? Vector3.Down : Vector3.Up) : direction.Normalized();
        process.Direction = emitter.AuthoredDirection;
        process.Spread = emitter.AuthoredSpread = Number(row, "spread", 30, 0, 180);
        float velocity = Number(row, "velocity", _is2D ? 120 : 2, 0, 5000);
        process.InitialVelocityMin = velocity * (1 - Number(row, "speed_randomness", .15f, 0, 1));
        process.InitialVelocityMax = velocity;
        emitter.AuthoredSpeedMin = process.InitialVelocityMin;
        emitter.AuthoredSpeedMax = process.InitialVelocityMax;
        emitter.AuthoredAcceleration = Vector(row, "gravity", _is2D ? Vector3.Up * 98 : Vector3.Down * 9.8f)
            + Vector(row, "force", Vector3.Zero) + Vector(row, "physical_force", Vector3.Zero) / Number(row, "mass", 1, .001f, 10000);
        if (_is2D) emitter.AuthoredAcceleration.Z = 0;
        process.Gravity = emitter.AuthoredAcceleration;
        emitter.WindInfluence = Number(row, "wind_influence", 0, 0, 20);
        float damping = Number(row, "damping", 0, 0, 100);
        process.LifetimeRandomness = Number(row, "lifetime_randomness", 0, 0, .99f);
        float angleMin = Number(row, "angle_min", 0, -360, 360), angleMax = Number(row, "angle_max", 0, -360, 360);
        process.AngleMin = Math.Min(angleMin, angleMax);
        process.AngleMax = Math.Max(angleMin, angleMax);
        float spinMin = Number(row, "spin_min", 0, -720, 720), spinMax = Number(row, "spin_max", 0, -720, 720);
        process.AngularVelocityMin = Math.Min(spinMin, spinMax);
        process.AngularVelocityMax = Math.Max(spinMin, spinMax);
        process.RadialAccelMin = process.RadialAccelMax = Number(row, "radial_accel", 0, -1000, 1000);
        process.TangentialAccelMin = process.TangentialAccelMax = Number(row, "tangential_accel", 0, -1000, 1000);
        // Native orbit is a planar motion control; don't imply arbitrary 3D axes.
        process.OrbitVelocityMin = process.OrbitVelocityMax = _is2D ? Number(row, "orbit_velocity", 0, -20, 20) : 0;
        float rate = Number(row, "rate", -1, -1, 100000);
        emitter.RateRatio = burst || rate < 0 ? 1 : (float)Math.Clamp(rate * lifetime / amount, 0, 1);
        SetAmount(emitter, emitter.GraphAmount);
        process.DampingMin = damping;
        process.DampingMax = damping;
        float turbulence = Number(row, "turbulence", 0, 0, 100);
        process.TurbulenceEnabled = turbulence > 0;
        process.TurbulenceNoiseStrength = turbulence;
        process.TurbulenceNoiseScale = Number(row, "turbulence_scale", 1, .001f, 100);
        process.TurbulenceInfluenceMin = .6f;
        process.TurbulenceInfluenceMax = 1;
        Color color = Tint(row, "color", Colors.White);
        bool gradient = Value(row, "gradient", false).AsBool();
        emitter.AuthoredColor = gradient ? Colors.White : color;
        process.Color = emitter.AuthoredColor;

        float radius = Number(row, "radius", _is2D ? 18 : .2f, .001f, 10000);
        int shape = Value(row, "shape", 0).AsInt32();
        long seedValue = Value(row, "seed", -1).AsInt64();
        uint seed = seedValue < 0 ? emitter.Seed : unchecked((uint)seedValue);
        emitter.AuthoredSeed = seed;
        emitter.BurstIdentity = 0;
        emitter.BurstReplay = emitter.OverlapActive;
        process.EmissionShape = shape switch
        {
            1 or 2 when _is2D => ParticleProcessMaterial.EmissionShapeEnum.Ring,
            1 => ParticleProcessMaterial.EmissionShapeEnum.Sphere,
            2 => ParticleProcessMaterial.EmissionShapeEnum.SphereSurface,
            3 => ParticleProcessMaterial.EmissionShapeEnum.Box,
            4 when _is2D => ParticleProcessMaterial.EmissionShapeEnum.Box,
            8 when !_is2D => ParticleProcessMaterial.EmissionShapeEnum.Box,
            5 or 7 => ParticleProcessMaterial.EmissionShapeEnum.Ring,
            _ => ParticleProcessMaterial.EmissionShapeEnum.Point
        };
        process.EmissionSphereRadius = radius;
        Vector3 box = Vector(row, "box_extents", Vector3.Zero).Abs();
        if (box.IsZeroApprox()) box = Vector3.One * radius;
        if (_is2D) box.Z = 0;
        if ((_is2D && shape == 4) || (!_is2D && shape == 8))
            box = new Vector3(Number(row, "line_length", _is2D ? 100 : 1, .001f, 10000) * .5f, 0, 0);
        process.EmissionBoxExtents = box;
        if (shape is 5 or 7 || _is2D && (shape is 1 or 2))
        {
            Vector3 axis = _is2D ? Vector3.Back : Vector(row, "ring_axis", Vector3.Back);
            process.EmissionRingAxis = axis.IsZeroApprox() ? Vector3.Back : axis.Normalized();
            process.EmissionRingHeight = shape == 7 && !_is2D ? Number(row, "ring_height", .5f, .001f, 10000) : .001f;
            process.EmissionRingRadius = radius;
            process.EmissionRingInnerRadius = shape is 2 or 5 ? radius * Number(row, "ring_inner_ratio", .995f, 0, .9999f) : 0;
        }
        if (!_is2D && shape is 4 or 6)
        {
            var source = Value(row, "emission_mesh");
            var mesh = source.VariantType == Variant.Type.Object ? source.AsGodotObject() as Mesh : null;
            if (emitter.PointSource != mesh || emitter.MeshSeed != seed || emitter.MeshShape != shape)
            {
                emitter.SetPointSource(mesh);
                emitter.MeshSeed = seed;
                emitter.MeshShape = shape;
                emitter.MeshPoints = mesh == null ? null : shape == 4
                    ? ParticleMeshEmission.Prepare(mesh, seed)
                    : ParticleMeshEmission.PrepareVolume(mesh, seed);
            }
            if (emitter.MeshPoints is { } samples)
            {
                process.EmissionPointTexture = samples.Points;
                process.EmissionNormalTexture = samples.Normals;
                process.EmissionPointCount = samples.Count;
                process.EmissionShape = shape == 4 && Value(row, "surface_normals", false).AsBool()
                    ? ParticleProcessMaterial.EmissionShapeEnum.DirectedPoints
                    : ParticleProcessMaterial.EmissionShapeEnum.Points;
            }
            else
            {
                process.EmissionPointTexture = null;
                process.EmissionNormalTexture = null;
            }
        }
        else if (emitter.PointSource != null)
        {
            emitter.SetPointSource(null);
            emitter.MeshPoints = null;
            emitter.MeshShape = -1;
            process.EmissionPointTexture = null;
            process.EmissionNormalTexture = null;
        }
        bool fade = Value(row, "fade", true).AsBool();
        Color endColor = Tint(row, "end_color", Colors.White);
        float transitionSpeed = Value(row, "color_transition_speed", 1f).AsSingle();
        transitionSpeed = float.IsFinite(transitionSpeed) ? Math.Clamp(transitionSpeed, .25f, 4) : 1;
        float transition = gradient ? Math.Clamp((fade ? .64f : 1f) / transitionSpeed, .01f, fade ? .99f : 1f) : 1;
        float fadeStart = Value(row, "fade_start", -1f).AsSingle();
        fadeStart = !float.IsFinite(fadeStart) || fadeStart < 0 ? (gradient ? .64f : 0) : Math.Clamp(fadeStart, 0, .99f);
        var ramp = (Fade: fade, Gradient: gradient, Start: gradient ? color : Colors.White, End: gradient ? endColor : Colors.White, Transition: transition, FadeStart: fadeStart);
        if (emitter.Ramp != ramp)
        {
            process.ColorRamp = fade || gradient
                ? new GradientTexture1D
                {
                    Gradient = ParticleColorRamp(ramp.Start, ramp.End, transition, fade, fadeStart)
                }
                : null;
            emitter.Ramp = ramp;
        }
        float endSize = Number(row, "end_size", 1, .01f, 4);
        if (emitter.EndSize != endSize)
        {
            var sizeCurve = new Curve { MaxValue = 4 };
            sizeCurve.AddPoint(new Vector2(0, 1));
            sizeCurve.AddPoint(new Vector2(1, endSize));
            process.ScaleCurve = new CurveTexture { Curve = sizeCurve };
            emitter.EndSize = endSize;
        }
        float size = Number(row, "size", _is2D ? 4 : .08f, .001f, 500);
        bool soft = Value(row, "sprite", false).AsBool();
        bool additive = Value(row, "additive", false).AsBool();
        int trail = SupportsTrails ? Math.Clamp(Value(row, "trail", 0).AsInt32(), 0, _is2D ? 1 : 2) : 0;
        double trailTime = Math.Clamp(Value(row, "trail_time", .25).AsDouble(), .01, 10);
        if (!double.IsFinite(trailTime)) trailTime = .25;
        int sections = Math.Clamp(Value(row, "trail_sections", 6).AsInt32(), 2, 24);
        float trailWidth = Math.Clamp(Value(row, "trail_width", 1.0).AsSingle(), .01f, 20);
        if (!float.IsFinite(trailWidth)) trailWidth = 1;
        bool changedStyle = emitter.Style != (soft, additive);
        emitter.Style = (soft, additive);
        float materialScale = _is2D && soft ? size / 32 : size;
        float scaleRatio = 1 - Number(row, "size_randomness", 0, 0, .99f);
        process.ScaleMin = materialScale * scaleRatio;
        process.ScaleMax = materialScale;
        float streakLength = Value(row, "streak_length", 4f).AsSingle();
        streakLength = float.IsFinite(streakLength) ? Math.Clamp(streakLength, .5f, 100) : 4;
        bool canvasStreak = _is2D && Value(row, "canvas_streak", false).AsBool();
        float visualRadius = (!_is2D && Value(row, "mesh", 0).AsInt32() == 3 || canvasStreak)
            ? size * Math.Max(1, streakLength * .5f) : size;
        float emissionExtent = Math.Max(radius, box.Length());
        if (shape == 7) emissionExtent += process.EmissionRingHeight * .5f;
        if (emitter.PointSource != null && emitter.MeshPoints.HasValue)
        {
            var bounds = emitter.PointSource.GetAabb();
            if (bounds.Position.IsFinite() && bounds.Size.IsFinite())
                emissionExtent = Math.Max(emissionExtent, bounds.GetCenter().Length() + bounds.Size.Length() * .5f);
        }
        float acceleration = process.Gravity.Length() + Math.Abs(process.RadialAccelMax) + Math.Abs(process.TangentialAccelMax);
        float range = Math.Clamp(emissionExtent + visualRadius * Math.Max(1, endSize) +
            velocity * (float)(lifetime + (trail > 0 ? trailTime : 0)) +
            .5f * acceleration * (float)(lifetime * lifetime), 1, 100000);
        int collision = !_is2D || SupportsCanvasCollision ? Value(row, "collision", 0).AsInt32() : 0;
        process.CollisionMode = collision switch
        {
            1 => ParticleProcessMaterial.CollisionModeEnum.Rigid,
            2 => ParticleProcessMaterial.CollisionModeEnum.HideOnContact,
            _ => ParticleProcessMaterial.CollisionModeEnum.Disabled
        };
        process.CollisionBounce = Number(row, "bounce", .35f, 0, 1);
        process.CollisionFriction = Number(row, "friction", .15f, 0, 1);
        float collisionSize = Number(row, "collision_size", 1, .01f, 20);
        float randomness = Number(row, "emission_randomness", 0, 0, 1);

        string sheetPath = Value(row, "sprite_sheet", "").AsString();
        if (sheetPath != emitter.SpriteSheetPath)
        {
            emitter.SpriteSheetPath = sheetPath;
            var sheet = sheetPath.Length > 0 && ResourceLoader.Exists(sheetPath)
                ? ResourceLoader.Load<KiwiSpriteSheet>(sheetPath, cacheMode: ResourceLoader.CacheMode.Ignore) : null;
            emitter.SpriteSheet = sheet is { IsUsable: true } ? sheet : null;
            changedStyle = true;
        }
        int style = ParticleRenderStyle.Mode(row);
        if (node is GpuParticles2D canvas)
        {
            if (emitter.SpriteSheet is { } spriteSheet)
            {
                process.ParticleFlagAlignY = false;
                if (changedStyle)
                {
                    canvas.Texture = spriteSheet.Atlas;
                    // Appearance is configured from the full resolved row after simulation.
                }
                process.ScaleMax = size / Math.Max(spriteSheet.FrameSize.X, spriteSheet.FrameSize.Y);
                process.ScaleMin = process.ScaleMax * scaleRatio;
                process.AnimSpeedMin = process.AnimSpeedMax = (float)(spriteSheet.FramesPerSecond * lifetime);
                trail = 0;
            }
            else if (style != 0)
            {
                canvas.Texture = null;
                process.ParticleFlagAlignY = false;
                process.ScaleMax = size; process.ScaleMin = size * scaleRatio;
                process.AnimSpeedMin = process.AnimSpeedMax = 0;
                trail = 0;
            }
            else
            {
                if (emitter.StylizedMaterial != null) changedStyle = true;
                emitter.StylizedMaterial = null;
                bool canvasStreakEnabled = canvasStreak && trail == 0;
                process.ParticleFlagAlignY = canvasStreakEnabled;
                if (canvasStreakEnabled)
                {
                    var streakStyle = (streakLength, soft);
                    if (emitter.CanvasStreakStyle != streakStyle || emitter.CanvasStreakTexture == null)
                    {
                        if (emitter.CanvasStreakStyle is { } previous && previous.Soft == soft &&
                            emitter.CanvasStreakTexture is GradientTexture2D existing)
                        {
                            int height = Math.Clamp(Mathf.RoundToInt(32 * streakLength), 16, 3200);
                            if (existing.Height != height) existing.Height = height;
                        }
                        else emitter.CanvasStreakTexture = CanvasStreak(streakLength, soft);
                        emitter.CanvasStreakStyle = streakStyle;
                    }
                    canvas.Texture = emitter.CanvasStreakTexture;
                    process.ScaleMax = size / 32;
                    process.ScaleMin = process.ScaleMax * scaleRatio;
                }
                else canvas.Texture = soft ? SoftSprite() : null;
                // Appearance is configured from the full resolved row after simulation.
                process.AnimSpeedMin = process.AnimSpeedMax = 0;
            }
            canvas.Position = new Vector2(offset.X, offset.Y);
            canvas.Amount = amount;
            canvas.Lifetime = lifetime;
            canvas.LocalCoords = local && !emitter.IsSecondary && emitter.Secondary == null;
            canvas.OneShot = burst;
            canvas.Explosiveness = burst ? 1 : 0;
            canvas.Randomness = randomness;
            canvas.Seed = seed;
            float textureDiameter = process.ParticleFlagAlignY ? 32 : canvas.Texture == null ? 2 : (canvas.Texture.GetWidth() + canvas.Texture.GetHeight()) * .5f;
            canvas.CollisionBaseSize = collisionSize * size / Math.Max(1, textureDiameter);
            canvas.TrailLifetime = trailTime;
            canvas.TrailSections = sections;
            canvas.TrailSectionSubdivisions = Math.Clamp(Value(row, "trail_subdivisions", 2).AsInt32(), 1, 6);
            canvas.TrailEnabled = trail > 0;
            canvas.VisibilityRect = new Rect2(-Vector2.One * range, Vector2.One * range * 2);
            return;
        }

        var spatial = (GpuParticles3D)node;
        if (emitter.SpriteSheet is { } spatialSheet)
        {
            // Native trail meshes and animated billboard UVs are distinct.
            trail = 0;
            process.AnimSpeedMin = process.AnimSpeedMax = (float)(spatialSheet.FramesPerSecond * lifetime);
        }
        else
        {
            process.AnimSpeedMin = process.AnimSpeedMax = 0;
            emitter.SpatialSheetMaterial = null;
            spatial.MaterialOverride = null;
        }
        if (style != 0) trail = 0;
        spatial.Position = offset;
        spatial.Amount = amount;
        spatial.Lifetime = lifetime;
        spatial.LocalCoords = local && !emitter.IsSecondary && emitter.Secondary == null;
        spatial.OneShot = burst;
        spatial.Explosiveness = burst ? 1 : 0;
        spatial.Randomness = randomness;
        spatial.CollisionBaseSize = collisionSize * size;
        spatial.Seed = seed;
        spatial.TrailLifetime = trailTime;
        spatial.TrailEnabled = trail > 0;
        spatial.VisibilityAabb = new Aabb(-Vector3.One * range, Vector3.One * range * 2);
        process.AttractorInteractionEnabled = Value(row, "use_attractors", true).AsBool();
        int meshKind = emitter.SpriteSheet != null ? 1 : style == 5 ? 4 : style != 0 ? 1 : Math.Clamp(Value(row, "mesh", 0).AsInt32(), 0, 3);
        process.ParticleFlagAlignY = meshKind == 3 && trail == 0;
        var selectedTrail = trail > 0 ? (trail, sections, trailWidth) : (0, 0, 0f);
        if (meshKind == 3 && trail == 0 && emitter.MeshKind == 3 && spatial.DrawPass1 is CapsuleMesh streak && streak.Height != streakLength)
            streak.Height = streakLength;
        if (meshKind == emitter.MeshKind && !changedStyle && emitter.TrailMesh == selectedTrail) return;
        emitter.TrailMesh = selectedTrail;
        emitter.MeshKind = meshKind;
        var material = new StandardMaterial3D
        {
            VertexColorUseAsAlbedo = true, Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            BlendMode = additive ? BaseMaterial3D.BlendModeEnum.Add : BaseMaterial3D.BlendModeEnum.Mix,
            BillboardMode = meshKind == 1 && trail == 0 ? BaseMaterial3D.BillboardModeEnum.Particles : BaseMaterial3D.BillboardModeEnum.Disabled,
            AlbedoTexture = meshKind == 1 && trail == 0 && soft ? SoftSprite() : null,
            UseParticleTrails = trail > 0
        };
        emitter.DrawMaterial = material;
        if (trail > 0)
        {
            spatial.DrawPass1 = trail == 1
                ? new RibbonTrailMesh { Size = trailWidth, Sections = sections, SectionSegments = 2, Material = material }
                : new TubeTrailMesh { Radius = trailWidth * .5f, Sections = sections, SectionRings = 2, RadialSteps = 6,
                    CapTop = false, CapBottom = false, Material = material };
            if (spatial.DrawPass1 is RibbonTrailMesh ribbon)
                emitter.DefaultRibbonShape = ribbon.Shape;
            return;
        }
        spatial.DrawPass1 = meshKind switch
        {
            1 => new QuadMesh { Size = Vector2.One * 2, Material = material },
            2 => new BoxMesh { Size = Vector3.One * 2, Material = material },
            3 => new CapsuleMesh { Radius = .25f, Height = streakLength, RadialSegments = 6, Rings = 2, Material = material },
            4 => ParticleRenderStyle.FacetedMesh(),
            _ => new SphereMesh { Radius = 1, Height = 2, RadialSegments = 6, Rings = 3, Material = material }
        };
    }

    private static void ApplyParticleAppearance(Emitter emitter, Settings row, StandardMaterial3D basis)
    {
        var material = ApplyTrailAppearance(emitter, row, basis);
        bool prepass = ParticleRenderOrder.Prepass(row, false);
        int priority = ParticleRenderOrder.Priority(row);
        basis.RenderPriority = priority;
        ParticleBlend.ApplyStandard(basis, row, prepass);
        if (material != basis)
        {
            material.RenderPriority = ParticleRenderOrder.Priority(row, emitter.TrailMaterialPriority);
            ParticleBlend.ApplyStandard(material, row, prepass, emitter.TrailMaterialBlend, emitter.TrailMaterialTransparency);
        }
        float fade = Value(row, "depth_fade", 0.0).AsSingle();
        fade = float.IsFinite(fade) ? Math.Clamp(fade, 0, 1000) : 0;
        material.ProximityFadeEnabled = fade > 0;
        if (fade > 0) material.ProximityFadeDistance = fade;
        bool lit = Value(row, "lighting", false).AsBool();
        material.ShadingMode = lit ? BaseMaterial3D.ShadingModeEnum.PerPixel : BaseMaterial3D.ShadingModeEnum.Unshaded;
        if (emitter.Node is GpuParticles3D spatial && emitter.SpriteSheet is { } sheet)
        {
            emitter.SpatialSheetMaterial = sheet.SpatialParticleMaterial(Value(row, "additive", false).AsBool(), lit, fade,
                emitter.SpatialSheetMaterial, prepass, priority, ParticleBlend.Resolve(row), ParticleBlend.Coverage(row), ParticleBlend.Cutoff(row));
            spatial.MaterialOverride = emitter.SpatialSheetMaterial;
            emitter.StylizedMaterial = null;
        }
        else if (emitter.Node is GpuParticles3D styled)
        {
            int style = ParticleRenderStyle.Mode(row);
            emitter.StylizedMaterial = ParticleRenderStyle.Configure(row, false, true, emitter.StylizedMaterial);
            emitter.BlendHead = !basis.UseParticleTrails && emitter.StylizedMaterial == null && ParticleBlend.RequiresSpatialShader(row)
                ? ParticleBlend.SpatialHead(row, emitter.MeshKind == 1, basis.AlbedoTexture, emitter.BlendHead) : null;
            styled.MaterialOverride = (Material?)emitter.StylizedMaterial ?? (Material?)emitter.BlendHead ?? (style == 5 ? basis : null);
            if (style == 5)
            {
                basis.ShadingMode = BaseMaterial3D.ShadingModeEnum.PerPixel;
                basis.EmissionEnabled = Number(row, "style_emission", 0, 0, 8) > 0;
                basis.Emission = Colors.White; basis.EmissionEnergyMultiplier = Number(row, "style_emission", 0, 0, 8);
            }
            else basis.EmissionEnabled = false;
        }
    }

    private static void ApplyCustomAppearance(Emitter emitter, Settings row)
    {
        bool canvas = emitter.Node is GpuParticles2D;
        bool nativeTrail = emitter.Node.Get("trail_enabled").AsBool();
        int priority = ParticleRenderOrder.Priority(row);
        // A native trail is one draw mesh. Its shader must explicitly support
        // the renderer's trail vertex path; otherwise retain the builtin material.
        Material? custom = nativeTrail
            ? emitter.CustomTrail.Resolve(Value(row, ParticleCustomMaterial.TrailField, "").AsString(), canvas, true, priority)
            : emitter.CustomHead.Resolve(Value(row, ParticleCustomMaterial.HeadField, "").AsString(), canvas, false, priority);
        emitter.ShaderClock = nativeTrail ? emitter.CustomTrail.Clock : emitter.CustomHead.Clock;
        Material? desired = custom ?? emitter.DefaultDrawOverride;
        if (emitter.Node is GpuParticles2D item)
        {
            if (item.Material != desired) { item.Material = desired; emitter.CustomAppearanceRevision++; }
        }
        else if (emitter.Node is GpuParticles3D spatial && spatial.MaterialOverride != desired)
        { spatial.MaterialOverride = desired; emitter.CustomAppearanceRevision++; }
    }

    private static StandardMaterial3D ApplyTrailAppearance(Emitter emitter, Settings row, StandardMaterial3D material)
    {
        if (!material.UseParticleTrails)
        {
            emitter.TrailTint?.Dispose();
            emitter.TrailTint = null;
            emitter.TrailMaterial = null;
            emitter.TrailMaterialTexture = null;
            emitter.TrailMaterialPath = "";
            return material;
        }
        if (emitter.Node is not GpuParticles3D spatial)
            return material;

        string materialPath = Value(row, "trail_material", "").AsString();
        ulong materialNow = Time.GetTicksMsec();
        if (materialPath != emitter.TrailMaterialPath || materialNow - emitter.TrailMaterialChecked >= 1000)
        {
            bool fileExists = materialPath.Length > 0 && Godot.FileAccess.FileExists(materialPath);
            bool exists = materialPath.Length > 0 && (fileExists || ResourceLoader.Exists(materialPath, "StandardMaterial3D"));
            ulong stamp = fileExists ? Godot.FileAccess.GetModifiedTime(materialPath) : 0;
            bool reload = materialPath != emitter.TrailMaterialPath || exists != emitter.TrailMaterialExists ||
                stamp != emitter.TrailMaterialStamp || exists && emitter.TrailMaterial == null && materialNow >= emitter.TrailMaterialRetryAt;
            emitter.TrailMaterialChecked = materialNow;
            if (reload)
            {
                emitter.TrailMaterialPath = materialPath;
                emitter.TrailMaterialExists = exists;
                emitter.TrailMaterialStamp = stamp;
                emitter.TrailMaterialRetryAt = materialNow + 3000;
                var source = exists && ResourceLoader.Exists(materialPath, "StandardMaterial3D")
                    ? ResourceLoader.Load<StandardMaterial3D>(materialPath, cacheMode: ResourceLoader.CacheMode.Ignore) : null;
                emitter.TrailMaterial = source?.Duplicate(false) as StandardMaterial3D;
                emitter.TrailMaterialTexture = source?.AlbedoTexture;
                emitter.TrailMaterialUvScale = source?.Uv1Scale ?? Vector3.One;
                emitter.TrailMaterialUvOffset = source?.Uv1Offset ?? Vector3.Zero;
                if (emitter.TrailMaterial is { } authored)
                {
                    authored.VertexColorUseAsAlbedo = true;
                    authored.UseParticleTrails = true;
                    if (authored.Transparency == BaseMaterial3D.TransparencyEnum.Disabled)
                        authored.Transparency = BaseMaterial3D.TransparencyEnum.Alpha;
                    emitter.TrailMaterialPriority = authored.RenderPriority;
                    emitter.TrailMaterialTransparency = authored.Transparency;
                    emitter.TrailMaterialBlend = authored.BlendMode;
                }
            }
        }
        material = emitter.TrailMaterial ?? material;
        if (spatial.DrawPass1 is PrimitiveMesh primitive && primitive.Material != material)
            primitive.Material = material;

        float Number(string key, float fallback, float minimum, float maximum)
        {
            float amount = Value(row, key, fallback).AsSingle();
            return float.IsFinite(amount) ? Math.Clamp(amount, minimum, maximum) : fallback;
        }

        float tail = Number("trail_tail_width", .02f, 0, 1);
        float exponent = Number("trail_taper", 1, .1f, 8);
        if (emitter.TrailTaper != (tail, exponent))
        {
            var curve = new Curve();
            if (exponent == 1)
            {
                curve.AddPoint(new Vector2(0, 1));
                curve.AddPoint(new Vector2(1, tail));
            }
            else
            {
                for (int i = 0; i <= 8; i++)
                {
                    float t = i / 8f;
                    curve.AddPoint(new Vector2(t, Mathf.Lerp(tail, 1, Mathf.Pow(1 - t, exponent))),
                        0, 0, Curve.TangentMode.Linear, Curve.TangentMode.Linear);
                }
            }
            emitter.TrailCurve = curve;
            emitter.TrailTaper = (tail, exponent);
        }
        if (spatial.DrawPass1 is RibbonTrailMesh ribbon)
        {
            ribbon.Curve = emitter.TrailCurve;
            ribbon.Shape = Value(row, "trail_ribbon_shape", 0).AsInt32() switch
            {
                1 => RibbonTrailMesh.ShapeEnum.Flat,
                2 => RibbonTrailMesh.ShapeEnum.Cross,
                _ => emitter.DefaultRibbonShape
            };
        }
        else if (spatial.DrawPass1 is TubeTrailMesh tube)
        {
            tube.Curve = emitter.TrailCurve;
        }

        string path = Value(row, "trail_texture", "").AsString();
        ulong now = Time.GetTicksMsec();
        bool checkTexture = path != emitter.TrailTexturePath || now - emitter.TrailTextureChecked >= 1000;
        if (checkTexture)
        {
            bool fileExists = path.Length > 0 && Godot.FileAccess.FileExists(path);
            bool exists = path.Length > 0 && (fileExists || ResourceLoader.Exists(path, "Texture2D"));
            ulong stamp = fileExists ? Godot.FileAccess.GetModifiedTime(path) : 0;
            if (path != emitter.TrailTexturePath || exists != emitter.TrailTextureExists || stamp != emitter.TrailTextureStamp ||
                exists && emitter.TrailTexture == null && now >= emitter.TrailTextureRetryAt)
            {
                emitter.TrailTexturePath = path;
                emitter.TrailTextureExists = exists;
                emitter.TrailTextureStamp = stamp;
                emitter.TrailTexture = exists && ResourceLoader.Exists(path, "Texture2D")
                    ? ResourceLoader.Load<Texture2D>(path, cacheMode: ResourceLoader.CacheMode.Ignore) : null;
                if (emitter.TrailTexture == null && fileExists &&
                    path.GetExtension().ToLowerInvariant() is "png" or "jpg" or "jpeg" or "webp" or "bmp" or "tga")
                {
                    using var image = Image.LoadFromFile(path);
                    if (image != null && !image.IsEmpty()) emitter.TrailTexture = ImageTexture.CreateFromImage(image);
                }
                emitter.TrailTextureRetryAt = now + 3000;
            }
            emitter.TrailTextureChecked = now;
        }
        float repeat = Number("trail_repeat", 1, .1f, 64);
        var head = Value(row, "trail_head_tint", Colors.White).AsColor();
        var tailTint = Value(row, "trail_tail_tint", Colors.White).AsColor();
        var texture = emitter.TrailTexture ?? emitter.TrailMaterialTexture;
        var uvScale = emitter.TrailMaterial == null ? Vector3.One : emitter.TrailMaterialUvScale;
        var uvOffset = emitter.TrailMaterial == null ? Vector3.Zero : emitter.TrailMaterialUvOffset;
        if (head == Colors.White && tailTint == Colors.White)
        {
            emitter.TrailTint?.Dispose();
            emitter.TrailTint = null;
            material.AlbedoTexture = texture;
            material.TextureRepeat = true;
            material.Uv1Scale = uvScale * new Vector3(1, repeat, 1);
            material.Uv1Offset = uvOffset;
        }
        else
        {
            if (emitter.TrailTint == null)
            {
                emitter.TrailTint = new ParticleTrailTint();
                emitter.Node.TreeExiting += () => emitter.TrailTint?.Dispose();
            }
            var tint = emitter.TrailTint;
            float textureRepeat = float.IsFinite(uvScale.Y) ? Math.Clamp(repeat * Math.Abs(uvScale.Y), .1f, 64) : repeat;
            material.AlbedoTexture = tint.Update(texture, head, tailTint, textureRepeat);
            material.TextureRepeat = false;
            material.Uv1Scale = new Vector3(uvScale.X, 1, uvScale.Z);
            material.Uv1Offset = new Vector3(uvOffset.X, 0, uvOffset.Z);
        }
        return material;
    }

    internal bool UsesWind()
    {
        foreach (var emitter in _emitters.Values)
            if (emitter.Enabled && emitter.WindInfluence > 0) return true;
        foreach (var layer in _visualLayers.Values)
            if (layer is ParticleCpuLayer { UsesWind: true }) return true;
        return false;
    }

    internal void ApplyWind(Vector3 worldWind)
    {
        if (!worldWind.IsFinite()) worldWind = Vector3.Zero;
        foreach (var layer in _visualLayers.Values)
            if (layer is ParticleCpuLayer cpu) cpu.ApplyWind(worldWind);
        foreach (var emitter in _emitters.Values)
        {
            if (!emitter.Enabled || !(emitter.WindInfluence > 0)) continue;
            bool local = emitter.Node.Get("local_coords").AsBool();
            Vector3 wind = worldWind;
            if (_owner is ActorUIRuntime overlay)
            {
                var projected = new Vector2(wind.X, -wind.Z);
                if (local) projected = projected.Rotated(-overlay.anchor.GlobalRotation);
                wind = new Vector3(projected.X, projected.Y, 0);
            }
            else if (local) wind = _owner.GlobalBasis.Orthonormalized().Inverse() * wind;
            var acceleration = emitter.AuthoredAcceleration + wind * emitter.WindInfluence;
            if (acceleration.IsEqualApprox(emitter.Material.Gravity)) continue;
            emitter.Material.Gravity = acceleration;
            emitter.LastSeek = double.NaN;
            if (emitter.OverlapActive) emitter.BurstReplay = true;
        }
        SyncOverlapWind();
    }

    internal static Texture2D SoftSprite()
    {
        return _softSprite ??= new GradientTexture2D
        {
            Width = 32, Height = 32, Fill = GradientTexture2D.FillEnum.Radial, FillFrom = Vector2.One * .5f,
            FillTo = new Vector2(1, .5f),
            Gradient = new Gradient
            {
                Offsets = new[] { 0f, .58f, 1f },
                Colors = new[] { Colors.White, new Color(1, 1, 1, .7f), new Color(1, 1, 1, 0) }
            }
        };
    }

    private static Texture2D CanvasStreak(float length, bool soft)
    {
        return new GradientTexture2D
        {
            Width = 32, Height = Math.Clamp(Mathf.RoundToInt(32 * length), 16, 3200),
            Fill = GradientTexture2D.FillEnum.Radial, FillFrom = Vector2.One * .5f, FillTo = new Vector2(1, .5f),
            Gradient = new Gradient
            {
                Offsets = soft ? new[] { 0f, .58f, 1f } : new[] { 0f, .97f, 1f },
                Colors = soft ? new[] { Colors.White, new Color(1, 1, 1, .7f), new Color(1, 1, 1, 0) }
                    : new[] { Colors.White, Colors.White, new Color(1, 1, 1, 0) }
            }
        };
    }

    private static void SetEnabled(Emitter emitter, bool enabled)
    {
        if (emitter.Enabled == enabled) return;
        emitter.Enabled = enabled;
        emitter.LastSeek = double.NaN;
        Node node = emitter.Node;
        node.Set("visible", enabled);
        if (enabled && !emitter.IsSecondary) node.Call("restart", true);
        else node.Set("emitting", false);
    }

    private static void ResetSecondaryParticles(Emitter emitter)
    {
        for (var child = emitter.Secondary; child != null; child = child.Secondary)
        {
            child.Node.Call("restart", true);
            child.Node.Set("emitting", false);
        }
    }

    internal void Hide()
    {
        foreach (var id in new List<string>(_burstPools.Keys)) ClearOverlap(id);
        foreach (var emitter in _emitters.Values) { RestoreBurstSeed(emitter); SetEnabled(emitter, false); }
        foreach (var visual in _visualLayers.Values) visual.Hide();
    }

    internal bool HasCpuCollisions()
    {
        foreach (var layer in _visualLayers.Values)
            if (layer is ParticleCpuLayer { UsesCollision: true }) return true;
        return false;
    }

    internal bool HasCpuBake()
    {
        foreach (var layer in _visualLayers.Values)
            if (layer is ParticleCpuLayer { HasBake: true }) return true;
        return false;
    }

    internal bool CaptureCpuFrame(string id, System.IO.BinaryWriter writer, out bool worldSpace)
    {
        worldSpace = false;
        if (!_visualLayers.TryGetValue(id, out var layer) || layer is not ParticleCpuLayer cpu) return false;
        worldSpace = cpu.WorldSpace;
        return cpu.Capture(writer);
    }

    internal string CaptureReplayError { get; private set; } = "";

    internal string ReplayStatus(string id)
    {
        if (!_emitters.TryGetValue(id, out var emitter) || emitter.LastReplay is not { Limited: true } plan) return "";
        return FormattableString.Invariant($"Native GPU preview replay budget: sampled {plan.Processed:F3} of {plan.Requested:F3} s. Convert to CPU or use a shorter/lower-capacity effect for authoritative motion.");
    }

    internal void Seek(double localTime, bool playing, bool force = false, KiwiPhysicsCollisionWorld? world = null,
        Func<double, Transform3D>? authoredPose = null, long poseRevision = 0, double sceneTime = double.NaN,
        Func<string>? dependency = null, bool ignoreBake = false, ParticleSceneColliders? sceneColliders = null,
        Func<string, double, Transform3D>? linkedPose = null, Settings? historical = null, bool captureReplay = false)
    {
        CaptureReplayError = "";
        SeekCpuLayers(localTime, force, world, authoredPose, poseRevision, sceneTime, dependency, ignoreBake, sceneColliders, linkedPose, historical);
        ApplyCpuGpuRoutes(localTime);
        foreach (var emitter in _emitters.Values) SeekEmitter(emitter, localTime, playing, force, captureReplay);
        foreach (var pool in _burstPools.Values)
            foreach (var instance in pool.Instances.Values) SeekEmitter(instance, localTime, playing, force, captureReplay);
    }

    private void SeekEmitter(Emitter emitter, double localTime, bool playing, bool force, bool captureReplay)
    {
            if (!emitter.Enabled) { emitter.LastReplay = null; return; }
            var node = emitter.Node;
            node.Set("speed_scale", playing ? 1.0 : 0.0);
            if (emitter.IsSecondary) { emitter.LastReplay = null; return; }
            int chainAmount = 0;
            for (Emitter? item = emitter; item != null; item = item.Secondary)
                chainAmount += Math.Max(1, item.Node.Get("amount").AsInt32());
            double elapsed = Math.Max(0, localTime - emitter.CurrentStart);
            // Clock values belong to the requested timeline sample, never to
            // the bounded native simulation warm-up time.
            for (Emitter? item = emitter; item != null; item = item.Secondary)
            {
                item.ShaderClock.Sample(localTime, elapsed);
                if (item != emitter) item.Node.Set("speed_scale", playing ? 1.0 : 0.0);
            }
            double completion = GpuBurstRetention(emitter);
            bool expired = node.Get("one_shot").AsBool() && elapsed >= completion;
            if (playing)
            {
                node.Set("visible", !expired);
                for (var child = emitter.Secondary; child != null; child = child.Secondary)
                    child.Node.Set("visible", !expired && child.Enabled);
                emitter.LastReplay = emitter.BurstReplay && !expired ? ParticleTimelineReplay.Seek(node, elapsed, chainAmount) : null;
                emitter.BurstReplay = false;
                emitter.LastSeek = double.NaN;
                return;
            }
            if (!captureReplay && !force && !emitter.BurstReplay && Math.Abs(elapsed - emitter.LastSeek) < .000001) return;
            emitter.LastSeek = elapsed;
            emitter.BurstReplay = false;
            ResetSecondaryParticles(emitter);
            // A one-shot can emit throughout its first lifetime and its last
            // particles can then live for another lifetime. Once all trails
            // have expired there is no need for an inaccurate bounded replay.
            node.Set("visible", !expired);
            for (var child = emitter.Secondary; child != null; child = child.Secondary)
                child.Node.Set("visible", !expired && child.Enabled && elapsed >= 1.0 / 60);
            if (expired)
            {
                emitter.LastReplay = null;
                node.Set("emitting", false);
                return;
            }
            var plan = ParticleTimelineReplay.Seek(node, elapsed, chainAmount, captureReplay);
            emitter.LastReplay = plan;
            if (captureReplay && plan.Limited && CaptureReplayError.Length == 0)
            {
                string id = node.GetMeta("kiwi_particle_emitter_id", node.GetMeta("kiwi_particle_burst_instance", "")).AsString();
                CaptureReplayError = FormattableString.Invariant($"GPU replay budget exceeded for layer {id}: requested {plan.Requested:F3} s, supported {plan.Budget:F3} s at this chain capacity. Use CPU motion, lower capacity, or shorten the effect. Previous output preserved.");
            }
    }
}
