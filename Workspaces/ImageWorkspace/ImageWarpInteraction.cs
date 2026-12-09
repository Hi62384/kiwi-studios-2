using Godot;
using System;
using Settings = Godot.Collections.Dictionary;

[GlobalClass]
public partial class ImageWarpInteraction : RefCounted
{
    [Signal] public delegate void settings_changedEventHandler();

    public Control? canvas { get; set; }
    public string mode { get; set; } = "brush";
    public string brush { get; set; } = "push";
    public double diameter { get; set; } = 180.0;
    public double strength { get; set; } = .5;
    public double hardness { get; set; } = .25;
    public bool pressure_enabled { get; set; } = true;
    public bool show_grid { get; set; } = false;
    public bool show_freeze { get; set; } = true;
    public bool selection_only { get; set; } = false;
    public double pin_radius { get; set; } = .3;
    public int mesh_resolution { get; set; } = 4;
    public double mesh_radius { get; set; } = .5;
    public double mesh_attenuation { get; set; } = 2.0;
    public float[] _mesh_weights { get; set; } = Array.Empty<float>();
    public int[] selected_points { get; set; } = Array.Empty<int>();
    public int selected_pin { get; set; } = -1;
    public bool active { get; set; } = false;
    public string _layer_id { get; set; } = "";
    public Vector2 _last { get; set; } = Vector2.Zero;
    public Vector2 _pointer { get; set; } = Vector2.Zero;
    public Vector2 _start { get; set; } = Vector2.Zero;
    public Vector2[] _original { get; set; } = Array.Empty<Vector2>();
    public bool _pending { get; set; } = false;
    public double _pressure { get; set; } = 1.0;
    public bool _freeze_erase { get; set; } = false;
    public bool _changed { get; set; } = false;

    private readonly ImageWarpInteractionOperations _operations = new();

    public Settings settings() => _operations.settings(this);
    public void restore_settings(Settings values) => _operations.restore_settings(this, values);
    public KiwiImageLayer? layer() => _operations.layer(this) as KiwiImageLayer;
    public Vector2 local_uv(Vector2 document_point, KiwiImageLayer item) => _operations.local_uv(this, document_point, item);
    public Vector2 screen(Vector2 uv, KiwiImageLayer item) => _operations.screen(this, uv, item);
    public KiwiImageWarpData? ensure_data(KiwiImageLayer item) => _operations.ensure_data(this, item) as KiwiImageWarpData;
    public void begin(KiwiImageLayer item, Vector2 uv) => _operations.begin(this, item, uv);
    public bool handle(InputEvent input) => _operations.handle(this, input);
    public void process(double delta) => _operations.process(this, delta);
    public void finish() => _operations.finish(this);
    public void cancel() => _operations.cancel(this);
    public int hit_mesh(KiwiImageLayer item, Vector2 at) => _operations.hit_mesh(this, item, at);
    public int hit_pin(KiwiImageLayer item, Vector2 at) => _operations.hit_pin(this, item, at);
    public void draw() => _operations.draw(this);
    public static float[] mesh_weights(Vector2[] points, int[] selected, Vector2 extent, double radius, double attenuation)
    {
        using var operations = new ImageWarpInteractionOperations();
        return operations.mesh_weights(points, selected, extent, radius, attenuation);
    }
}
