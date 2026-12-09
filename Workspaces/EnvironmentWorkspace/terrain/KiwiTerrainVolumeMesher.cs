using Godot;
using System;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class KiwiTerrainVolumeMesher : RefCounted
{
    private readonly TerrainVolumeMesher _controller = new();
    private bool _configured;

    public Resource? terrain { get; set; }
    public GArray caves { get; set; } = new();
    public GArray cave_bounds { get; set; } = new();
    public Vector3[] vertices { get; set; } = Array.Empty<Vector3>();
    public Vector3[] normals { get; set; } = Array.Empty<Vector3>();
    public Vector2[] uv { get; set; } = Array.Empty<Vector2>();
    public int[] indices { get; set; } = Array.Empty<int>();
    public byte[] triangle_kind { get; set; } = Array.Empty<byte>();

    public void _configure()
    {
        if (_configured || terrain == null) return;
        terrain.Call("prepare");
        _controller.configure(terrain, caves, cave_bounds);
        _configured = true;
    }

    public Settings build(Resource source, Vector2I coordinate, GArray sources) => build(source, coordinate, sources, 1, 200000);
    public Settings build(Resource source, Vector2I coordinate, GArray sources, double height_step) =>
        build(source, coordinate, sources, height_step, 200000);
    public Settings build(Resource source, Vector2I coordinate, GArray sources, double height_step, int cell_budget) =>
        build(source, coordinate, sources, height_step, cell_budget, default);
    public Settings build(Resource source, Vector2I coordinate, GArray sources, double height_step, int cell_budget, Variant cancel)
    {
        terrain = source;
        if (cancel.VariantType == Variant.Type.Callable) source.Call("prepare", cancel);
        else source.Call("prepare");
        var result = _controller.build(source, coordinate, sources, height_step, cell_budget, WorldGenerationCallbacks.Cancellation(cancel));
        _configured = true;
        if (!result.ContainsKey("vertices")) return result;
        vertices = result["vertices"].AsVector3Array();
        normals = result["normals"].AsVector3Array();
        uv = result["uv"].AsVector2Array();
        indices = result["indices"].AsInt32Array();
        triangle_kind = result["triangle_kind"].AsByteArray();
        caves = result["caves"].AsGodotArray();
        cave_bounds = result["cave_bounds"].AsGodotArray();
        result.Remove("caves");
        result.Remove("cave_bounds");
        return result;
    }

    public double _height(Vector2 point) { _configure(); return _controller.height(point); }
    public double _void_subtracted(Vector3 point, double surface) { _configure(); return _controller.void_subtracted(point, surface); }
    public double density(Vector3 point) { _configure(); return _controller.density(point); }
    public Vector3 _gradient(Vector3 point) => _controller.gradient(point);
    public int _index(Vector3I point) => _controller.index(point);
    public Vector3 _position(int index) => _controller.position(index);
    public int _edge(int a, int b) => _controller.edge(a, b);
    public void _triangle(int a, int b, int c) => _controller.triangle(a, b, c);
}
