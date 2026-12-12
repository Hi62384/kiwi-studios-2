using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiEnvironmentRuntime : Node3D
{
    private static readonly EnvironmentRuntimeOperations Operations = new();
    private static readonly EnvironmentCollisionRuntime Collision = new();
    private static readonly EnvironmentWeatherRuntime Weather = new();

    public KiwiEnvironmentDocument? document { get; set; }
    public Settings nodes { get; set; } = new();
    public Settings component_index { get; set; } = new();
    public Settings preview_hidden { get; set; } = new();
    public Settings signatures { get; set; } = new();
    public string[] errors { get; set; } = System.Array.Empty<string>();
    public string[] warnings { get; set; } = System.Array.Empty<string>();
    public int chunks_rebuilt { get; set; } = 0;
    public int instances { get; set; } = 0;
    public StandardMaterial3D default_ground { get; set; } = new() { AlbedoColor = new Color("718365"), Roughness = 1 };
    public bool include_lighting { get; set; } = false;
    public bool include_atmosphere { get; set; } = false;
    public DirectionalLight3D? sun { get; set; }
    public bool progressive { get; set; } = false;
    public bool cave_cutaway { get; set; } = false;
    public long upload_budget_usec { get; set; } = 4000;
    public Settings pending_chunks { get; set; } = new();
    public Settings pending_assets { get; set; } = new();
    public Settings _material_scope { get; set; } = new();
    public Settings _scatter_mesh_scope { get; set; } = new();
    public Settings _asset_lod_scope { get; set; } = new();
    public Camera3D? priority_camera { get; set; }
    public double preview_time { get; set; } = 0.0;
    public bool animate_preview { get; set; } = false;
    public string biome_preview_id { get; set; } = "";
    public string biome_preview_terrain { get; set; } = "";
    public string terrain_debug_id { get; set; } = "";
    public string terrain_debug_mode { get; set; } = "Off";
    public int terrain_preview_quality { get; set; } = 1;
    public Settings scatter_jobs { get; set; } = new();
    public Godot.Collections.Array<RefCounted> _retired_scatter { get; set; } = new();
    public double _stream_time { get; set; } = 0.0;
    public Settings stream_nodes { get; set; } = new();
    public Camera3D? _stream_camera { get; set; }
    public Transform3D _stream_pose { get; set; } = Transform3D.Identity;
    public Transform3D _stream_root { get; set; } = Transform3D.Identity;
    public bool _stream_visible { get; set; } = false;
    public WorldBuildingStream building_stream { get; set; } = new();
    internal readonly System.Collections.Generic.Dictionary<string, EnvironmentWeatherBatch> WeatherBatches = new();
    internal readonly EnvironmentPrecipitationShelters PrecipitationShelters = new();
    internal readonly EnvironmentPrecipitationField PrecipitationField = new();
    internal readonly EnvironmentPrecipitationWind PrecipitationWind = new();
    internal readonly EnvironmentAccumulationHistory AccumulationHistory = new();
    internal EnvironmentRainSplashes? RainSplashes;
    internal EnvironmentRainSplashes? HailImpacts;
    internal EnvironmentWeatherMetrics WeatherMetrics;
    internal DirectionalLight3D? MoonLight;
    internal EnvironmentThunderRuntime? Thunder;
    internal readonly EnvironmentFoliageRuntime Foliage = new();
    internal readonly WorldRoadAssetStream RoadAssets = new();
    internal long EffectiveUploadBudget {get;private set;}=4000;
    // A fixed per-frame budget starves a large stream when software rendering
    // or a complex scene takes hundreds of milliseconds to draw a frame.
    // Preserve the normal 60 Hz budget and explicit tiny/manual budgets; only
    // increase throughput on slow large-world frames, with a hard batch cap.
    private ulong _lastUploadFrameUsec;
    internal static long StreamUploadBudget(long baseline,double frameSeconds,bool large)
    {
        if(!large||baseline<1000||!double.IsFinite(frameSeconds)||frameSeconds<=0)return baseline;
        double ratio=System.Math.Clamp(frameSeconds*120-1,1,48);
        return (long)System.Math.Min(System.Math.Max(baseline,192000L),baseline*ratio);
    }
    internal void BeginUploadFrame(double delta)
    {
        ulong now=Time.GetTicksUsec();
        double frameSeconds=delta;
        // Godot's process delta can be clamped by the physics catch-up limit.
        // Use measured wall time too, but ignore long pauses and manual pumps.
        if(delta>0&&_lastUploadFrameUsec!=0&&now>=_lastUploadFrameUsec)
        {
            double elapsed=(now-_lastUploadFrameUsec)/1000000.0;
            if(elapsed<=2)frameSeconds=System.Math.Max(delta,elapsed);
        }
        _lastUploadFrameUsec=delta>0?now:0;
        EffectiveUploadBudget=StreamUploadBudget(upload_budget_usec,frameSeconds,progressive&&RoadAssets.Count>=256);
    }
    internal readonly System.Collections.Generic.Queue<string> AssetUploadOrder = new();
    internal void RebuildAssetUploadOrder()
    {
        AssetUploadOrder.Clear();
        foreach(var key in pending_assets.Keys)AssetUploadOrder.Enqueue(key.AsString());
    }
    internal string NextAssetUpload()
    {
        while(AssetUploadOrder.TryDequeue(out string? key))if(pending_assets.ContainsKey(key))return key;
        // External test/editor code can replace the pending dictionary directly.
        RebuildAssetUploadOrder();
        return AssetUploadOrder.TryDequeue(out var first)?first:"";
    }
    internal readonly EnvironmentTerrainWind TerrainWind = new();
    internal readonly EnvironmentPrecipitationSurfaces PrecipitationSurfaces = new();
    internal readonly EnvironmentGroundWetness GroundWetness = new();
    internal readonly EnvironmentRainPuddles RainPuddles = new();
    internal readonly EnvironmentWaterWeather WaterWeather = new();
    internal DirectionalLight3D? WeatherFlash;
    internal EnvironmentLightningBolt? WeatherBolt;

    public KiwiEnvironmentRuntime() => building_stream.runtime = this;
    public override void _Ready()
    {
        building_stream.runtime = this;
        AddToGroup("environment_runtimes");
    }

    public bool geometry_ready() => geometry_ready(false);
    public Mesh _scatter_mesh(Mesh source) => _scatter_mesh(source, false);

    public void update_weather_particles(Settings state, Camera3D? camera) => Weather.update(this, state, camera);


    public void configure(KiwiEnvironmentDocument source) => Operations.configure(this, source);

    public override void _Process(double delta) => Operations.process(this, delta);
    public void _process(double delta) => Operations.process(this, delta);

    public string _next_chunk() => Operations.next_chunk(this);

    public void _poll_scatter() => Operations.poll_scatter(this);

    public override void _ExitTree()
    {
        PrecipitationSurfaces.Detach();
        AccumulationHistory.Reset();
        TerrainWind.Clear();
        RainPuddles.Clear();
        WaterWeather.Reset();
        Operations.release(this);
    }

    public void cancel_scatter_generation() => Operations.cancel_scatter_generation(this);

    public void sync() => Operations.sync(this);

    public bool geometry_ready(bool physics_full) => Operations.geometry_ready(this, physics_full);

    public void sync_lighting() => Operations.sync_lighting(this);

    public void _terrain(KiwiModelComponent item, Node3D node, Settings metadata) => Operations.terrain(this, item, node, metadata);

    public void _build_chunk(Resource terrain, Vector2I coordinate, MeshInstance3D chunk, long key) => Collision.build_chunk(this, terrain, coordinate, chunk, key);

    public Material? _biome_overlay(Node3D owner, Resource terrain) => Operations.biome_overlay(this, owner, terrain);

    public void _assign_chunk_materials(MeshInstance3D chunk, Material? material, Material? paint, bool collision) => Collision.assign_chunk_materials(chunk, material, paint, collision);

    public void _asset(KiwiModelComponent item, Node3D node, Settings metadata) => Operations.asset(this, item, node, metadata);

    public static long _native_asset_key(KiwiModelComponent item) => Operations.native_asset_key(item);

    public void _world_render(KiwiModelComponent item, Node3D node) => Operations.world_render(this, item, node);

    public static Mesh _lod_mesh(Mesh source, Settings cache) => Operations.lod_mesh(source, cache);

    public void _sync_asset_collision(Node3D node, bool enabled) => Collision.sync_asset_collision(node, enabled);

    public void _scatter(KiwiModelComponent item, Node3D node, Settings metadata) => Operations.scatter(this, item, node, metadata);

    public void _install_scatter(Node3D node, Settings result, KiwiEnvironmentScatter source) => Operations.install_scatter(this, node, result, source);

    public Mesh _scatter_mesh(Mesh source, bool lod) => Operations.scatter_mesh(this, source, lod);

    public void _scatter_collision(Node3D node, Settings result, KiwiEnvironmentScatter source) => Operations.scatter_collision(this, node, result, source);
}
