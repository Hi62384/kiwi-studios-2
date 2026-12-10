using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiGroomTool : RefCounted
{
    private readonly SurfaceGrowthGeometry _operations = new();

    public Color paint_color { get; set; } = Colors.White;
    public int selected_preset { get; set; } = -1;
    public double clump_start { get; set; } = 0.0;
    public double clump_end { get; set; } = 1.0;
    public double clump_variation { get; set; } = .15;
    public KiwiModelViewport? canvas { get; set; }
    public bool enabled { get; set; } = false;
    public string tool { get; set; } = "Comb";
    public double radius { get; set; } = .35;
    public double strength { get; set; } = .3;
    public double falloff { get; set; } = .65;
    public double spacing { get; set; } = .12;
    public double value { get; set; } = .3;
    public double frequency { get; set; } = 3.0;
    public int symmetry { get; set; } = -1;
    public double symmetry_offset { get; set; }
    public bool through { get; set; } = false;
    public bool replace { get; set; } = false;
    public bool target_cut { get; set; } = false;
    public int reset_channel { get; set; }
    public bool drawing { get; set; } = false;
    public Vector2 cursor { get; set; } = Vector2.Zero;
    public Vector3 previous { get; set; } = Vector3.Zero;
    public Vector3 last_world { get; set; } = Vector3.Inf;
    public string component_id { get; set; } = "";
    public TriangleMesh? triangle_mesh { get; set; }
    public TriangleMesh? occlusion_mesh { get; set; }
    public long hit_key { get; set; } = 0;
    public Settings last_hit { get; set; } = new();
    public string stroke_id { get; set; } = "";
    public int touched { get; set; } = 0;
    internal string MaskMode { get; set; } = "";
    internal string MaskComponent { get; set; } = "";
    private string _maskStroke = "", _builtMode = "";
    private KiwiSurfaceGrowthData? _maskData;
    private HashSet<long>? _maskRoots;
    public Basis distance_metric { get; set; } = Basis.Identity;
    private KiwiSurfaceGrowthData? _posedBrushData;
    private long _posedBrushHitKey, _posedBrushGeneration;
    private Vector3[] _posedBrushAnchors = Array.Empty<Vector3>();

    internal Vector3[] PosedBrushAnchors(KiwiSurfaceGrowthData data, Vector3[] points)
    {
        if (_posedBrushData == data && _posedBrushHitKey == hit_key &&
            _posedBrushGeneration == data.generation_key && _posedBrushAnchors.Length == data.roots.Count)
            return _posedBrushAnchors;
        _posedBrushData = data;
        _posedBrushHitKey = hit_key;
        _posedBrushGeneration = data.generation_key;
        _posedBrushAnchors = new Vector3[data.roots.Count];
        for (int i = 0; i < data.roots.Count; i++)
            _posedBrushAnchors[i] = _operations.point_frame(data, data.roots[i], points).Origin;
        return _posedBrushAnchors;
    }
    public int selected_root { get; set; } = -1;
    public string selected_guide { get; set; } = "";
    public int guide_point { get; set; } = -1;
    internal int ControlPoint { get; set; } = 1;
    internal string ControlPointGuide { get; set; } = "";
    public bool rotate_guide { get; set; }
    internal GuideRotation? RotationDrag { get; set; }
    internal readonly record struct GuideRotation(int Axis, Plane Plane, Vector3 Pivot, Vector3 Start,
        Basis Initial, float Handedness, Resource Data, string Guide);
    public Settings guide_before { get; set; } = new();
    public Plane guide_plane { get; set; } = new();

    public KiwiModelComponent? item() => _operations.item(this) as KiwiModelComponent;
    public bool active() => _operations.active(this);
    public Settings hit(Vector2 position) => _operations.hit(this, position);
    public void build_grid(KiwiSurfaceGrowthData data) => _operations.build_grid(data);
    public Godot.Collections.Array<int> query(KiwiSurfaceGrowthData data, Vector3 center, double local_radius) => _operations.query(data, center, local_radius);
    public int apply_at(KiwiSurfaceGrowthData data, Vector3 center, Vector3 movement, Vector3 normal, bool invert) => _operations.apply_at(this, data, center, movement, normal, invert);
    public int apply_at(KiwiSurfaceGrowthData data, Vector3 center, Vector3 movement, Vector3 normal) => apply_at(data, center, movement, normal, false);
    public void stroke(Vector2 position, bool invert) => _operations.stroke(this, position, invert);
    public void stroke(Vector2 position) => stroke(position, false);
    public void finish(bool cancel) => _operations.finish(this, cancel);
    public void finish() => finish(false);
    public bool handle(InputEvent input) => _operations.handle(this, input);
    public void draw() => _operations.draw(this);
    public void create_guide(int root_index) => _operations.create_guide(this, root_index);
    internal string DuplicateGuide() => _operations.DuplicateGuide(this);
    public Transform3D guide_frame() => _operations.guide_frame(this);
    public void draw_guide() => _operations.draw_guide(this);
    public bool guide_event(InputEvent input) => _operations.guide_event(this, input);

    internal HashSet<long>? MaskFor(KiwiSurfaceGrowthData data)
    {
        if (MaskMode.Length == 0 || (MaskComponent.Length > 0 && component_id != MaskComponent)) return null;
        if (drawing && data == _maskData && _maskStroke == stroke_id && _builtMode == MaskMode) return _maskRoots;
        var ids = new HashSet<long>();
        if (MaskMode.StartsWith('@'))
        {
            Settings? selected = null;
            foreach (var root in data.roots)
                if (root["id"].AsInt64() == selected_root) { selected = root; break; }
            int face = selected?["face"].AsInt32() ?? -1;
            string clump = "";
            if (MaskMode == "@clump" && selected != null)
            {
                using var style = _operations.PreparedStyle(data, selected);
                clump = style.GetValueOrDefault("clump_id", "").AsString();
            }
            foreach (var root in data.roots)
            {
                bool match = false;
                if (MaskMode == "@face")
                    match = face >= 0 && root["face"].AsInt32() == face;
                else if ((MaskMode == "@clump" && clump.Length > 0) ||
                    (MaskMode == "@guide" && selected_guide.Length > 0))
                {
                    using var style = _operations.PreparedStyle(data, root);
                    if (MaskMode == "@clump") match = style.GetValueOrDefault("clump_id", "").AsString() == clump;
                    else
                    {
                        match = style.GetValueOrDefault("guide", "").AsString() == selected_guide;
                        if (!match && style.TryGetValue("guide_weights", out var raw) && raw.VariantType == Variant.Type.Dictionary)
                        {
                            using var weights = raw.AsGodotDictionary();
                            match = weights.ContainsKey(selected_guide);
                        }
                    }
                }
                if (match) ids.Add(root["id"].AsInt64());
            }
        }
        else
            foreach (var region in data.regions)
                if (region.GetValueOrDefault("id", "").AsString() == MaskMode)
                {
                    foreach (int id in region.GetValueOrDefault("roots", Array.Empty<int>()).AsInt32Array()) ids.Add(id);
                    break;
                }
        _maskData = data;
        _maskStroke = stroke_id;
        _builtMode = MaskMode;
        return _maskRoots = ids;
    }
}
