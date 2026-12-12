using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;

public partial class EnvironmentActorOperations : RefCounted
{
    private readonly EnvironmentRuntimeOperations _runtime=new();
    private readonly EnvironmentDocumentOperations _documents=new();
    private readonly ModelDocumentOperations _models=new();
    private readonly ModuleLinkOperations _links=new();
    private readonly EnvironmentBuildingStreamOperations _buildings=new();
    private static Variant Get(Settings values,Variant key,Variant fallback=default)=>values.TryGetValue(key,out var value)?value:fallback;
    internal static Settings ClimateOverrides(Settings values) => new()
    {
        ["climate_time"] = Get(values, "climate_time", -1.0),
        ["climate_weather"] = Get(values, "climate_weather", 0),
        ["climate_season"] = Get(values, "climate_season", 0),
        ["climate_date"] = Get(values, "climate_date", 0.0),
        ["climate_season_phase"] = Get(values,"climate_season_phase",-1.0),
        ["climate_intensity"] = Get(values, "climate_intensity", -1.0),
        ["climate_clouds"] = Get(values, "climate_clouds", -1.0),
        ["climate_temperature_offset"] = Get(values, "climate_temperature_offset", 0.0),
        ["climate_wind_add"] = Get(values, "climate_wind_add", Vector3.Zero),
        ["climate_wind_direction"] = Get(values,"climate_wind_direction",Vector3.Zero),
        ["climate_wind_speed"] = Get(values, "climate_wind_speed", -1.0),
        ["climate_gust"] = Get(values, "climate_gust", -1.0),
        ["climate_humidity"] = Get(values, "climate_humidity", -1.0),
        ["climate_haze"] = Get(values, "climate_haze", 0.0),
        ["climate_fog"] = Get(values,"climate_fog",-1.0),
        ["climate_sun_energy"] = Get(values, "climate_sun_energy", 1.0),
        ["climate_sun_tint"] = Get(values, "climate_sun_tint", Colors.White),
        ["climate_moon_energy"] = Get(values, "climate_moon_energy", 1.0)
    };
    private static Node3D? Content(Node3D owner)=>owner.Get("content").As<Node3D>();
    private static Resource? Document(Node3D owner)=>owner.Get("source_document").As<Resource>();
    private static GArray Jobs(Node3D owner)=>owner.Get("_source_jobs").AsGodotArray();
    private static CSharpScript Assets()=>GD.Load<CSharpScript>("res://Workspaces/EnvironmentWorkspace/KiwiEnvironmentAssets.cs");
    public void attach_world(Node3D owner)=>EnvironmentWorldOverride.Attach(owner);
    public void ready(Node3D owner)
    {
        var content=new KiwiEnvironmentRuntime();owner.Set("content",content);owner.AddChild(content);owner.AddToGroup("environment_asset_actors");owner.AddToGroup("actor_shader_runtimes");EnvironmentWorldOverride.Attach(owner);var actor=owner.Get("actor").As<Resource>();if(actor!=null){var path=actor.Call("get_value",new StringName("environment_path"), "");if(path.VariantType==Variant.Type.String)load_source(owner,path.AsString());}
    }
    public bool physics_geometry_ready(Node3D owner,bool needPhysics)=>Content(owner)!=null&&Jobs(owner).Count==0&&_runtime.geometry_ready(Content(owner)!,needPhysics);
    public string physics_geometry_error(Node3D owner)
    {string error=owner.Get("error").AsString();if(error.Length>0)return error;var content=Content(owner);return content!=null?_buildings.failure(content.Get("building_stream").As<RefCounted>()):"Environment runtime is unavailable.";}
    public Resource? environment_for_physics(Node3D owner)=>Jobs(owner).Count==0&&owner.Get("error").AsString().Length==0?Document(owner):null;
    public Settings environment_at(Node3D owner,Vector3 worldPosition,double time,Settings overrides)
    {
        var climate = Document(owner)?.Get("climate").As<Resource>();
        if (climate == null) return new Settings();
        var content = Content(owner);
        var position = content != null ? content.GlobalTransform.AffineInverse() * worldPosition : worldPosition;
        using var authored = overrides.Count == 0 ? owner.Get("climate_overrides").AsGodotDictionary() : null;
        var state = climate.Call("evaluate", position, time, double.NaN, authored ?? overrides).AsGodotDictionary();
        if (content is KiwiEnvironmentRuntime runtime && state.TryGetValue("wind_velocity", out var velocity))
            state["wind_velocity"] = runtime.TerrainWind.Sample(runtime, worldPosition, velocity.AsVector3());
        return state;
    }
    public void process(Node3D owner)
    {
        if (owner is EnvironmentActorRuntime { SourceLoadAttempted: true } runtime &&
            FailedSourceChanged(runtime, runtime.source_path))
        {
            load_source(owner, runtime.source_path);
            return;
        }
        using var jobs = Jobs(owner);
        if (jobs.Count == 0) return;
        using var entry = jobs[0].AsGodotDictionary();
        var job = Get(entry, "job").As<EnvironmentGenerationJob>();
        if (job == null || !job.complete()) return;
        job.collect();
        jobs.RemoveAt(0);
        using var completed = job;
        if (job.cancelled() || job.error.Length > 0)
        {
            jobs.Clear();
            owner.Set("error", job.cancelled() ? "Environment preparation canceled." : job.error);
            return;
        }

        var document = Document(owner)!;
        string id = entry["id"].AsString();
        using var settings = document.Get("component_settings").AsGodotDictionary();
        using var terrainSettings = settings[id].AsGodotDictionary();
        terrainSettings["terrain"] = job.terrain != null ? Variant.From(job.terrain) : default;
        _models.component(document, id)!.Set("mesh", job.mesh != null ? Variant.From(job.mesh) : default);
        if (jobs.Count > 0) StartTerrainPreparation(owner, jobs);
        else
        {
            owner.Set("error", "");
            configure_source(owner);
        }
    }
    public void cancel_source_jobs(Node3D owner)
    {
        using var jobs = Jobs(owner);
        if (jobs.Count == 0) return;
        using var entry = jobs[0].AsGodotDictionary();
        using var job = Get(entry, "job").As<EnvironmentGenerationJob>();
        job?.cancel();
        job?.collect();
        jobs.Clear();
    }
    public void evaluate_transform(Node3D owner,Settings values)
    {owner.Position=Get(values,new StringName("position"),Vector3.Zero).AsVector3();owner.RotationDegrees=Get(values,new StringName("rotation"),Vector3.Zero).AsVector3();owner.Scale=Get(values,new StringName("scale"),Vector3.One).AsVector3();}
    public void set_active(Node3D owner,bool active){owner.Set("active",active);if(Content(owner) is Node3D content)content.Visible=active;}
    public Settings water_at(Node3D owner,Vector3 point)
    {
        if(!owner.Get("active").AsBool()||Document(owner)==null)return new Settings();
        var result=_documents.water_at(Document(owner)!,point,owner.GlobalTransform);
        if(result.Count>0 && Document(owner)?.Get("climate").As<Resource>() is EnvironmentClimate {water_follows_weather:true} climate)
        {
            using var overrides=new Settings();
            using var state=environment_at(owner,point,owner.Get("shader_time").AsDouble(),overrides);
            result["ice_fraction"]=EnvironmentWaterWeather.Ice(climate,state["temperature"].AsDouble());
        }
        return result;
    }
    public void apply_remote_transform(Node3D owner,Transform3D source,bool move,bool rotate,bool resize)
    {var next=owner.GlobalTransform;if(move)next.Origin=source.Origin;var orientation=rotate?source.Basis.Orthonormalized():next.Basis.Orthonormalized();next.Basis=orientation*Basis.FromScale(resize?source.Basis.Scale:next.Basis.Scale);owner.GlobalTransform=next;}
    public void evaluate(Node3D owner,Settings values)
    {
        owner.Set("climate_overrides", ClimateOverrides(values));
        var content = Content(owner)!;
        bool lighting = Get(values, new StringName("include_lighting"), true).AsBool();
        bool atmosphere = Get(values, new StringName("include_atmosphere"), false).AsBool();
        bool changed = content.Get("include_lighting").AsBool() != lighting || content.Get("include_atmosphere").AsBool() != atmosphere;
        content.Set("include_lighting", lighting);
        content.Set("include_atmosphere", atmosphere);
        var value = Get(values, new StringName("environment_path"));
        string path = value.VariantType == Variant.Type.String ? value.AsString() : "";
        bool reload = path != owner.Get("source_path").AsString();
        if (owner is EnvironmentActorRuntime runtime)
        {
            reload = reload || !runtime.SourceLoadAttempted ||
                runtime.PromotionSignature != EnvironmentSceneScatter.Signature(runtime.actor) ||
                FailedSourceChanged(runtime, path);
        }
        else reload |= Document(owner) == null;
        if (reload) load_source(owner, path);
        else if (changed) _runtime.sync_lighting(content);
        content.Visible = owner.Get("active").AsBool();
    }
}
