using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;

public partial class EnvironmentRuntimeOperations
{
    public void poll_scatter(Node3D owner)
    {
        var retired=owner.Get("_retired_scatter").AsGodotArray();for(int index=retired.Count-1;index>=0;index--){var job=retired[index].As<RefCounted>();if(job.Call("complete").AsBool()){job.Call("collect");retired.RemoveAt(index);}}
        var jobs=State(owner,"scatter_jobs");var nodes=State(owner,"nodes");
        bool refreshDependents = false;
        foreach(var id in jobs.Keys.ToArray())
        {
            var entry=jobs[id].AsGodotDictionary();var job=entry["job"].As<RefCounted>();if(!job.Call("complete").AsBool())continue;job.Call("collect");jobs.Remove(id);var node=entry["node"].As<Node3D>();var document=Document(owner);
            if(job.Call("cancelled").AsBool()||!Live(node)||Get(nodes,id).As<Node3D>()!=node||document==null)continue;
            var metadata=Get(document.Get("component_settings").AsGodotDictionary(),id,new Settings()).AsGodotDictionary();var rules=Get(metadata,"scatter").As<Resource>();var terrain=document.Call("terrain",entry["terrain_id"]).As<Resource>();
            if(rules==null||terrain==null||rules.Call("signature").AsInt64()!=entry["rules_key"].AsInt64()||terrain.Call("signature").AsInt64()!=entry["terrain_key"].AsInt64())continue;
            if (!EcologyState(owner, node, rules as KiwiEnvironmentScatter, out long referenceKey, out _) ||
                referenceKey != entry.GetValueOrDefault("ecology_key", 0L).AsInt64() ||
                TerrainSun(document, node, rules as KiwiEnvironmentScatter) != entry.GetValueOrDefault("sun_direction", Vector3.Zero).AsVector3())
            {
                refreshDependents = true;
                continue;
            }
            using var layers = document.Get("component_settings").AsGodotDictionary();
            refreshDependents |= layers.Values.Any(value =>
            {
                using var settings = value.AsGodotDictionary();
                return EcologySources(Get(settings, "scatter").AsGodotObject() as KiwiEnvironmentScatter).Contains(id.AsString());
            });
            var result=job.Get("result").AsGodotDictionary();node.SetMeta("scatter_result",result);node.SetMeta("scatter_result_rules_key",entry["rules_key"]);node.SetMeta("scatter_result_terrain_key",entry["terrain_key"]);State(owner,"signatures")[id]=entry["key"];install_scatter(owner,node,result,rules);RegisterCanopy(owner,node,result,rules);Report(owner,result);long count=0;foreach(var value in nodes.Values)count+=Get(value.As<Node3D>().GetMeta("scatter_result",new Settings()).AsGodotDictionary(),"count",0).AsInt64();owner.Set("instances",count);
        }
        if (refreshDependents) sync(owner);
    }
    private static void Report(Node3D owner,Settings result)
    {string error=Get(result,"error", "").AsString(),warning=Get(result,"warning", "").AsString();if(error.Length>0)Error(owner,error);if(warning.Length>0)Warning(owner,warning);}
    public void scatter(Node3D owner,Resource item,Node3D node,Settings metadata)
    {
        var source=Get(metadata,"scatter").As<Resource>();if(source==null)return;
        using var parameters = item.Get("parameters").AsGodotDictionary();
        string keySuffix = Get(parameters, "world_key", "").AsString();
        bool canopy = parameters.ContainsKey("world_forest") &&
            (keySuffix.EndsWith(":0", StringComparison.Ordinal) || keySuffix.EndsWith(":1", StringComparison.Ordinal));
        node.SetMeta("kiwi_wind_canopy", canopy);
        node.SetMeta("scatter_rules",source);if(node.HasMeta("scatter_stream")){State(owner,"stream_nodes")[node.GetInstanceId()]=node;node.GetMeta("scatter_stream").AsGodotDictionary()["rules"]=source;}node.SetMeta("kiwi_physics_excluded",!source.Get("collisions").AsBool()||!node.Visible);
        var document=Document(owner)!;var terrain=document.Call("terrain",source.Get("terrain_id")).As<Resource>();if(terrain==null){Error(owner,"Scatter layer has no valid terrain.");return;}
        using var assetKeys=new GArray();foreach(var entry in source.Get("palette").AsGodotArray()){var asset=Assets().Call("load_scatter_parts",Get(entry.AsGodotDictionary(),"source", "")).AsGodotDictionary();assetKeys.Add(asset["key"]);string error=asset["error"].AsString();if(error.Length>0)Error(owner,error);}
        if (!EcologyState(owner, node, source as KiwiEnvironmentScatter, out long referenceKey, out var bindings))
        {
            CancelScatterJob(owner, item.Get("id").AsString());
            return;
        }
        var sunDirection = TerrainSun(document, node, source as KiwiEnvironmentScatter);
        long rulesKey=source.Call("signature").AsInt64(),terrainKey=terrain.Call("signature").AsInt64(),key=Hash(new GArray {rulesKey,terrainKey,assetKeys,referenceKey,sunDirection});var result=node.GetMeta("scatter_result",new Settings()).AsGodotDictionary();string id=item.Get("id").AsString();var signatures=State(owner,"signatures");var jobs=State(owner,"scatter_jobs");var retired=owner.Get("_retired_scatter").AsGodotArray();
        if(Get(signatures,id,-1).AsInt64()!=key)
        {
            double candidates=source.Get("use_anchors").AsBool()?source.Get("anchor_points").AsGodotArray().Count:Math.Min(source.Get("budget").AsDouble(),Math.Round(source.Get("region").AsRect2().Area*source.Get("density").AsDouble(),MidpointRounding.AwayFromZero));
            if(source is KiwiEnvironmentScatter authored)
            {
                if(authored.MeshSurface&&ScatterMeshSurface.Valid(authored.mesh_surface_faces))
                    candidates=Math.Min(authored.budget,ScatterMeshSurface.Measure(authored.mesh_surface_faces)*authored.density);
                candidates=Math.Max(candidates,authored.overrides.Count);
            }
            if(owner.Get("progressive").AsBool()&&candidates>1000)
            {
                if(!jobs.TryGetValue(id,out var current)||current.AsGodotDictionary()["key"].AsInt64()!=key)
                {
                    if(jobs.TryGetValue(id,out current)){var old=current.AsGodotDictionary()["job"].As<RefCounted>();old.Call("cancel");retired.Add(old);}
                    var job=new EnvironmentScatterJob();jobs[id]=new Settings {["job"]=job,["node"]=node,["key"]=key,["rules_key"]=rulesKey,["terrain_key"]=terrainKey,["terrain_id"]=source.Get("terrain_id"),["ecology_key"]=referenceKey,["sun_direction"]=sunDirection};job.Start(source,terrain,EcologyPoints(bindings),sunDirection);
                }
            }
            else
            {
                if(jobs.TryGetValue(id,out var current)){var old=current.AsGodotDictionary()["job"].As<RefCounted>();old.Call("cancel");retired.Add(old);jobs.Remove(id);}using var operations = new EnvironmentScatterOperations();using var cancellation = new Settings();result=operations.Generate(source,terrain,cancellation,EcologyPoints(bindings),sunDirection);node.SetMeta("scatter_result",result);node.SetMeta("scatter_result_rules_key",rulesKey);node.SetMeta("scatter_result_terrain_key",terrainKey);signatures[id]=key;install_scatter(owner,node,result,source);
            }
        }
        else if(node.GetMeta("scatter_render_key",-1).AsInt64()!=source.Call("render_signature").AsInt64())install_scatter(owner,node,result,source);
        var collision=node.GetNodeOrNull<MeshInstance3D>("ScatterCollision");if(collision!=null)collision.GetNode<StaticBody3D>("Collision").CollisionLayer=node.Visible?1u:0u;owner.Set("instances",owner.Get("instances").AsInt64()+Get(result,"count",0).AsInt64());Report(owner,result);
        RegisterCanopy(owner, node, result, source);
    }
    private static void RegisterCanopy(Node3D owner, Node3D node, Settings result, Resource source)
    {
        if (owner is KiwiEnvironmentRuntime native && native.document?.climate?.forest_wind_influence > 0 &&
            node.Visible && node.GetMeta("kiwi_wind_canopy", false).AsBool())
            native.TerrainWind.Canopy.Register(node, source.Get("region").AsRect2(), result);
    }

    public void install_scatter(Node3D owner,Node3D node,Settings result,Resource source)
    {
        if (owner is KiwiEnvironmentRuntime native) native.Foliage.Invalidate();
        foreach(var child in node.GetChildren())child.Free();node.SetMeta("scatter_render_key",source.Call("render_signature"));if(node.HasMeta("scatter_stream"))node.RemoveMeta("scatter_stream");State(owner,"stream_nodes").Remove(node.GetInstanceId());double clusterSize=source.Get("render_cluster_size").AsDouble(),distance=source.Get("render_distance").AsDouble();
        if(source.Get("stream_instances").AsBool()&&clusterSize>0&&distance>0){_instances.Install(owner,node,result,source,this);if(source.Get("collisions").AsBool())scatter_collision(owner,node,result,source);return;}
        foreach(var entry in Get(result,"batches",new Settings()).AsGodotDictionary())
        {
            int index=entry.Key.AsInt32();var asset=Assets().Call("load_scatter_parts",Get(source.Get("palette").AsGodotArray()[index].AsGodotDictionary(),"source", "")).AsGodotDictionary();string error=asset["error"].AsString();if(error.Length>0){Error(owner,error);continue;}
            using var sourcePoses=entry.Value.AsGodotArray();
            var clusters=ScatterRenderCells.Group(result,index,sourcePoses,clusterSize);
            foreach(var partEntry in asset["parts"].AsGodotArray())
            {
                var part=partEntry.AsGodotDictionary();
                foreach(var cluster in clusters)
                {
                    var cell=cluster.Key;var poses=cluster.Value;var batch=new MultiMeshInstance3D();var rendered=scatter_mesh(owner,part["mesh"].As<Mesh>(),source.Get("lod_enabled").AsBool());using var mesh=new MultiMesh {TransformFormat=MultiMesh.TransformFormatEnum.Transform3D,UseCustomData=rendered.GetMeta(ScatterFoliageClimate.CustomTag,false).AsBool(),Mesh=rendered,InstanceCount=poses.Count};var center=ScatterRenderCells.Center(cell,clusterSize);
                    var identities=new string[poses.Count];
                    for(int i=0;i<poses.Count;i++){var pose=poses[i].Pose*part["transform"].AsTransform3D();pose.Origin-=center;mesh.SetInstanceTransform(i,pose);if(mesh.UseCustomData)mesh.SetInstanceCustomData(i,new Color(0,0,0,0));identities[i]=poses[i].Id;}
                    batch.SetMeta("kiwi_scatter_ids",identities);batch.Position=center;batch.Multimesh=mesh;batch.LodBias=source.Get("lod_bias").AsSingle();batch.VisibilityRangeEnd=(float)distance;batch.VisibilityRangeEndMargin=(float)(distance*.15);batch.VisibilityRangeFadeMode=distance>0?GeometryInstance3D.VisibilityRangeFadeModeEnum.Self:GeometryInstance3D.VisibilityRangeFadeModeEnum.Disabled;node.AddChild(batch);
                }
            }
        }
        if(source.Get("collisions").AsBool())scatter_collision(owner,node,result,source);_natural.time(node,owner.Get("preview_time").AsDouble(),new Settings());
    }
    public void scatter_collision(Node3D owner,Node3D node,Settings result,Resource source)
    {
        const int maximum=600000;var faces=new List<Vector3>();bool exhausted=false;
        foreach(var entry in Get(result,"batches",new Settings()).AsGodotDictionary())
        {
            int index=entry.Key.AsInt32();var asset=Assets().Call("load_scatter_parts",Get(source.Get("palette").AsGodotArray()[index].AsGodotDictionary(),"source", "")).AsGodotDictionary();
            foreach(var value in asset["parts"].AsGodotArray())
            {
                var part=value.AsGodotDictionary();var mesh=part["mesh"].As<Mesh>();var triangles=mesh.HasMeta("kiwi_collision_faces")?mesh.GetMeta("kiwi_collision_faces").AsVector3Array():mesh.GetFaces();
                foreach(var pose in entry.Value.AsGodotArray()){if(faces.Count+triangles.Length>maximum){exhausted=true;break;}var transform=pose.AsTransform3D()*part["transform"].AsTransform3D();foreach(var point in triangles)faces.Add(transform*point);}if(exhausted)break;
            }
            if(exhausted)break;
        }
        if(exhausted)Error(owner,"Scatter collision limit reached. Reduce the collision-enabled layer's budget or use a simpler source mesh.");if(faces.Count==0)return;
        using var arrays=new GArray();arrays.Resize((int)Mesh.ArrayType.Max);arrays[(int)Mesh.ArrayType.Vertex]=faces.ToArray();using var captured=new ArrayMesh();captured.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays);var proxy=new MeshInstance3D {Name="ScatterCollision",Mesh=captured,Visible=false};node.AddChild(proxy);var body=new StaticBody3D {Name="Collision"};proxy.AddChild(body);using var shape=new ConcavePolygonShape3D();shape.SetFaces(faces.ToArray());body.AddChild(new CollisionShape3D {Shape=shape});
    }
}
