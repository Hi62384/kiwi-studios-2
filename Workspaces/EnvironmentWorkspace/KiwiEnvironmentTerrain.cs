using Godot;
using System;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiEnvironmentTerrain : Resource
{
    private static readonly TerrainDataOperations Operations = new();
    internal const long BaseCacheBytes = 64 * 1024 * 1024;
    public static long base_cache_size() => Operations.cache_bytes();
    public static long base_cache_limit() => BaseCacheBytes;

    [Export] public Vector2 dimensions { get; set; } = new Vector2(32,32);
    [Export] public int resolution { get; set; } = 65;
    [Export] public long seed { get; set; } = 1;
    [Export(PropertyHint.Enum, "Mixed,Granite,Limestone,Sandstone,Basalt,Volcanic")] public int geology { get; set; } = 0;
    [Export] public double base_height { get; set; } = 0.0;
    [Export] public double amplitude { get; set; } = 0.0;
    [Export] public double frequency { get; set; } = .05;
    [Export] public float[] edits { get; set; } = Array.Empty<float>();
    [Export] public float[] material_mask { get; set; } = Array.Empty<float>();
    [Export] public GArray paint_layers { get; set; } = new();
    [Export(PropertyHint.Enum, "Off,Erosion,Deposition,Water accumulation")] public int erosion_paint_field { get; set; }
    [Export] public Vector2 erosion_paint_range { get; set; } = new Vector2(0,1);
    [Export(PropertyHint.Range, "0,1,0.01")] public float erosion_paint_strength { get; set; } = 1;
    [Export(PropertyHint.Enum, "Maximum,Add,Subtract,Multiply,Replace")] public int erosion_paint_blend { get; set; }
    [Export] public bool erosion_paint_invert { get; set; }
    [Export] public string puddle_mask_path { get; set; } = "";
    [Export] public float puddle_mask_threshold { get; set; } = .5f;
    [Export(PropertyHint.Enum, "Any surface,Base material,Painted material")] public int puddle_surface { get; set; }
    [Export] public float puddle_shore_distance { get; set; }
    [Export] public long revision { get; set; } = 0;
    [Export] public Resource? generation { get; set; }
    [Export] public GArray erosion { get; set; } = new();
    [Export] public Resource? hydrology { get; set; }
    [Export] public float[] water_delta { get; set; } = Array.Empty<float>();
    [Export] public Settings water_data { get; set; } = new();
    [Export] public long water_key { get; set; } = 0;
    [Export] public Resource? biomes { get; set; }
    [Export] public Settings biome_data { get; set; } = new();
    [Export] public long biome_key { get; set; } = 0;
    [Export] public Settings cave_biome_data { get; set; } = new();
    [Export] public long cave_biome_key { get; set; } = 0;
    [Export] public Settings chunk_keys { get; set; } = new();
    [Export] public long chunk_keys_stamp { get; set; } = 0;
    public bool _tracked_key_edits { get; set; } = false;
    public string water_status { get; set; } = "";
    [Export] public GArray caves { get; set; } = new();
    [Export] public double voxel_height { get; set; } = .5;
    [Export] public int voxel_cell_budget { get; set; } = 500000;
    [Export] public bool lod_enabled { get; set; } = true;
    [Export] public double lod_bias { get; set; } = 1.0;
    [Export] public double render_distance { get; set; } = 0.0;
    [Export] public Settings volume_chunks { get; set; } = new();
    public string volume_status { get; set; } = "";
    public int volume_chunks_rebuilt { get; set; } = 0;
    public long _volume_validity_key { get; set; } = 0;
    public bool _volume_validity { get; set; } = false;
    public Settings derived_fields { get; set; } = new();
    public float[] _base { get; set; } = Array.Empty<float>();
    public long _base_key { get; set; } = 0;
    public Settings dirty_chunks { get; set; } = new();
    public Settings _chunk_cache { get; set; } = new();

    private static Settings Callback(Variant callback) => new()
    {
        ["enabled"] = callback.VariantType == Variant.Type.Callable,
        ["callback"] = callback,
    };

    public bool water_valid()
    {
        prepare();
        return hydrology == null || (water_key == hydrology_key() && water_delta.Length == resolution * resolution);
    }

    // Native workers consume managed copies directly. The compatibility
    // dictionary API remains available to serialized/script callers.
    internal (int Resolution, float[] Base, float[] Edits, float[] Water) CaptureNativeHeights()
    {
        prepare();
        return (resolution, (float[])_base.Clone(), (float[])edits.Clone(),
            HasWater ? (float[])water_delta.Clone() : Array.Empty<float>());
    }

    public Settings height_snapshot()
    {
        var snapshot = CaptureNativeHeights();
        return new Settings
        {
            ["resolution"] = snapshot.Resolution,
            ["base"] = snapshot.Base,
            ["edits"] = snapshot.Edits,
            ["water"] = snapshot.Water,
        };
    }

    public void prepare() => prepare(default);
    public void prepare(Variant cancel)
    {
        long key = Operations.base_signature(this);
        int samples = resolution * resolution;
        if (_base_key == key && _base.Length == samples && edits.Length == samples && material_mask.Length == samples) return;
        Operations.prepare_data(this, key, Callback(cancel));
    }

    private bool HasWater => hydrology != null && hydrology.Get("enabled").AsBool() && water_delta.Length == resolution * resolution;
    public double _water_offset(int index) => HasWater ? water_delta[index] : 0;

    public double height(int x, int z)
    {
        int samples = resolution * resolution;
        if (_base.Length != samples || edits.Length != samples) prepare();
        int index = Math.Clamp(x, 0, resolution - 1) + Math.Clamp(z, 0, resolution - 1) * resolution;
        return (double)_base[index] + edits[index] + _water_offset(index);
    }

    public Vector3 position(int x, int z) =>
        new((x / (float)(resolution - 1) - .5f) * dimensions.X, (float)height(x, z), (z / (float)(resolution - 1) - .5f) * dimensions.Y);

    public Vector3 normal(int x, int z)
    {
        return TerrainSurfaceSampling.Normal(height(x-1,z),height(x+1,z),height(x,z-1),height(x,z+1),x,z,resolution,dimensions);
    }

    public Settings sample(Vector2 point)
    {
        prepare();
        if(!TerrainSurfaceSampling.Cell(point,dimensions,resolution,out var cell,out var fraction))return new Settings();
        int x=cell.X,z=cell.Y;
        return new Settings {["height"]=TerrainSurfaceSampling.Height(height(x,z),height(x+1,z),height(x,z+1),height(x+1,z+1),fraction),
            ["normal"]=TerrainSurfaceSampling.BlendNormal(normal(x,z),normal(x+1,z),normal(x,z+1),normal(x+1,z+1),fraction)};
    }

    internal static void ReportProgress(Settings state, double value)
    {
        if (state.TryGetValue("callback", out var callback) && callback.VariantType == Variant.Type.Callable)
            EngineVariantDispatch.InvokeCallable(callback, new GArray { value });
    }

    public string[] validate() => Operations.validate(this);

    public long erosion_signature() => Operations.erosion_signature(this);

    public long cave_signature() => Operations.cave_signature(this);

    public long signature() => Operations.signature(this);

    public long climate_key() => Operations.climate_key(this);

    public long cave_climate_key() => Operations.cave_climate_key(this);

    public bool cave_biomes_valid() => Operations.cave_biomes_valid(this);

    public bool prepare_cave_biomes(Variant cancel) => Operations.prepare_cave_biomes(this, Callback(cancel));
    public bool prepare_cave_biomes() => prepare_cave_biomes(default);

    public Settings cave_biome_at(Vector3 point) => Operations.cave_biome_at(this, point);

    public bool biomes_valid() => Operations.biomes_valid(this);

    public bool prepare_biomes(Variant cancel) => Operations.prepare_biomes(this, Callback(cancel));
    public bool prepare_biomes() => prepare_biomes(default);

    public Settings biome_at(Vector2 point) => Operations.biome_at(this, point);

    public long hydrology_key() => Operations.hydrology_key(this);

    public bool prepare_water(Variant cancel) => Operations.prepare_water(this, Callback(cancel));
    public bool prepare_water() => prepare_water(default);

    public Settings _water_cave_ground(float[] ground, Variant cancel) => Operations.water_cave_ground(this, ground, Callback(cancel));

    public static double _water_void_distance(Vector3 point, GArray sources) => Operations.water_void_distance(point, sources);

    public Settings water_at(Vector3 point) => Operations.water_at(this, point);

    public Aabb chunk_bounds(Vector2I coordinate) => Operations.chunk_bounds(this, coordinate);

    public bool needs_volume(Vector2I coordinate) => Operations.needs_volume(this, coordinate);

    public long _local_samples_key(Vector2I coordinate, bool materials) => Operations.local_samples_key(this, coordinate, materials);

    public long volume_key(Vector2I coordinate) => Operations.volume_key(this, coordinate);

    public long volume_signature() => Operations.volume_signature(this);

    public bool volumes_valid() => Operations.volumes_valid(this);

    public bool prepare_volumes(Variant cancel, Variant progress) => Operations.prepare_volumes(this, Callback(cancel), Callback(progress));
    public bool prepare_volumes() => prepare_volumes(default, default);
    public bool prepare_volumes(Variant cancel) => prepare_volumes(cancel, default);

    public long chunk_geometry_key(Vector2I coordinate, bool include_paint) => Operations.chunk_geometry_key(this, coordinate, include_paint);
    public long chunk_geometry_key(Vector2I coordinate) => chunk_geometry_key(coordinate, true);

    public long _geometry_stamp() => Operations.geometry_stamp(this);

    public bool prepare_geometry_keys(Variant cancel) => Operations.prepare_geometry_keys(this, Callback(cancel));
    public bool prepare_geometry_keys() => prepare_geometry_keys(default);

    public static long _data_bytes(Variant data) => Operations.data_bytes(data);

    public void mark_all_dirty() => Operations.mark_all_dirty(this);

    public Settings sculpt(Vector2 center, double radius, double strength, double falloff, int mode, double flatten_height, Settings options) => Operations.sculpt(this, center, radius, strength, falloff, mode, flatten_height, options);
    public Settings sculpt(Vector2 center, double radius, double strength, double falloff, int mode) => sculpt(center, radius, strength, falloff, mode, 0.0, new Settings());
    public Settings sculpt(Vector2 center, double radius, double strength, double falloff, int mode, double flatten_height) => sculpt(center, radius, strength, falloff, mode, flatten_height, new Settings());

    public void apply_samples(Settings samples) => Operations.apply_samples(this, samples);

    public void mark_samples_dirty(Settings samples) => Operations.mark_samples_dirty(this, samples);

    public void apply_material_samples(Settings samples) => Operations.apply_material_samples(this, samples);

    public Settings paint_material(Vector2 center, double radius, double strength, double falloff, bool erase) => Operations.paint_material(this, center, radius, strength, falloff, erase);

    public Settings paint_material_mode(Vector2 center,double radius,double strength,double falloff,int mode,double target,bool square)
        =>Operations.paint_material_mode(this,center,radius,strength,falloff,mode,target,square);

    public ArrayMesh chunk_mesh(Vector2I chunk, bool cutaway, bool smooth_paint) => Operations.chunk_mesh(this, chunk, cutaway, smooth_paint);
    public ArrayMesh chunk_mesh(Vector2I chunk) => chunk_mesh(chunk, false, false);
    public ArrayMesh chunk_mesh(Vector2I chunk, bool cutaway) => chunk_mesh(chunk, cutaway, false);

    public ArrayMesh _volume_native_mesh(Settings data, bool cutaway, bool smooth_paint) => Operations.volume_native_mesh(this, data, cutaway, smooth_paint);
    public ArrayMesh _volume_native_mesh(Settings data) => _volume_native_mesh(data, false, false);
    public ArrayMesh _volume_native_mesh(Settings data, bool cutaway) => _volume_native_mesh(data, cutaway, false);

    public KiwiModelMesh? editable_mesh(Variant cancel) => Operations.editable_mesh(this, Callback(cancel)) as KiwiModelMesh;
    public KiwiModelMesh? editable_mesh() => editable_mesh(default);
}
