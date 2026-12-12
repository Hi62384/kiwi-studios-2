using Godot;
using System;
using System.Globalization;
using System.Linq;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;

public partial class EnvironmentRuntimeOperations
{
    // Reuse the native rendering helpers rather than allocate a new RefCounted
    // operation graph for each of thousands of streamed road parts.
    private readonly ModelComponentOperations _roadComponentRender=new();
    public long native_asset_key(Resource item)
    {var mesh=item.Get("mesh").As<Resource>();return Hash(new GArray {mesh.Get("vertices"),mesh.Get("faces"),mesh.Get("uv"),mesh.Get("materials"),mesh.Get("smooth"),item.Get("modifiers"),item.Get("surface_materials")});}
    public void asset(Node3D owner,Resource item,Node3D node,Settings metadata)
    {
        string path=Get(metadata,"source", "").AsString(),id=item.Get("id").AsString();var loaded=new Settings {["parts"]=new GArray(),["error"]="",["key"]=0};var signatures=State(owner,"signatures");bool collision=Get(metadata,"collision",false).AsBool();
        if(path.Length>0)loaded=Assets().Call("load_parts",path).AsGodotDictionary();
        else if(item.Get("mesh").As<Resource>()!=null)
        {
            loaded["key"]=native_asset_key(item);if(Get(signatures,id,-1).AsInt64()==loaded["key"].AsInt64()){_collision.sync_asset_collision(node,collision);return;}
            Mesh? rendered=null;
            if(owner is KiwiEnvironmentRuntime streamed&&item is KiwiModelComponent native&&streamed.RoadAssets.Contains(native.id)&&
                native.mesh!=null&&native.modifiers.Count==0&&native.binding==null&&native.growth==null&&native.geometry_source==null&&
                !ModelRetopologyFit.Active(native)&&!native.parameters.ContainsKey("architecture_type"))
            {
                // Generated road parts have no evaluated modifier stack. Rendering
                // the immutable native topology directly avoids a second complete
                // mesh copy per streamed road; the editable mesh is never mutated.
                rendered=_roadComponentRender.RenderEvaluated(native,State(owner,"_material_scope"),native.mesh);
            }
            rendered??=item.Call("render_mesh",State(owner,"_material_scope")).As<Mesh>();
            loaded["parts"]=new GArray {new Settings {["mesh"]=rendered,["transform"]=Transform3D.Identity,["name"]=item.Get("title")}};
        }
        string error=loaded["error"].AsString();if(error.Length>0)Error(owner,error);if(Get(signatures,id,-1).AsInt64()==loaded["key"].AsInt64()){_collision.sync_asset_collision(node,collision);return;}signatures[id]=loaded["key"];foreach(var child in node.GetChildren())child.Free();
        foreach(var entry in loaded["parts"].AsGodotArray())
        {
            var part=entry.AsGodotDictionary();var visual=new MeshInstance3D {Name=part["name"].AsString().ValidateNodeName(),Mesh=part["mesh"].As<Mesh>(),Transform=part["transform"].AsTransform3D()};node.AddChild(visual);
            if(item.Get("parameters").AsGodotDictionary().ContainsKey("world_owner"))
                visual.Mesh=lod_mesh(visual.Mesh,State(owner,"_asset_lod_scope"));
            if(path.Length>0)
            {
                var scope=State(owner,"_material_scope");for(int surface=0;surface<visual.Mesh.GetSurfaceCount();surface++)
                {
                    if(visual.Mesh.SurfaceGetMaterial(surface) is not ShaderMaterial authored)continue;ulong identity=authored.GetInstanceId();if(!scope.TryGetValue(identity,out var material)){material=Assets().Call("timeline_material",authored,true);scope[identity]=material;}visual.SetSurfaceOverrideMaterial(surface,material.As<Material>());
                }
            }
        }
        _collision.sync_asset_collision(node,collision);
        // Road surfaces are usually static. Skip recursive timeline traversal
        // when all their resolved materials are standard materials.
        if(owner is not KiwiEnvironmentRuntime roads||!roads.RoadAssets.Contains(id)||
            node.GetChildren().OfType<MeshInstance3D>().Any(visual=>visual.Mesh!=null&&
                Enumerable.Range(0,visual.Mesh.GetSurfaceCount()).Any(surface=>visual.GetActiveMaterial(surface) is ShaderMaterial)))
            _natural.time(node,owner.Get("preview_time").AsDouble(),new Settings());
    }
    public void world_render(Node3D runtime,Resource item,Node3D node)
    {
        var parameters=item.Get("parameters").AsGodotDictionary();
        node.SetMeta(EnvironmentRoofSnow.RoofTag, Get(parameters, "architecture_type", "").AsString() == "roof");
        string roadDetail = Get(parameters, "road_detail", "").AsString();
        node.SetMeta("kiwi_road_drainage_detail", roadDetail);
        node.SetMeta("kiwi_road_drainage_parent", roadDetail is "shoulders" or "curbs" ? item.Get("parent_id").AsString() : "");
        node.SetMeta("kiwi_road_wetness",parameters.ContainsKey("world_road"));string id=Get(parameters,"world_owner", "").AsString();var owner=Get(State(runtime,"component_index"),id).As<Resource>();if(owner==null)return;var source=Get(owner.Get("parameters").AsGodotDictionary(),"world_source");if(source.VariantType!=Variant.Type.Object||source.AsGodotObject() is not Resource settings)return;
        foreach(var child in node.GetChildren())if(child is GeometryInstance3D geometry&&child is not MultiMeshInstance3D){geometry.VisibilityRangeEnd=(float)Math.Max(0,settings.Get("render_distance").AsDouble());geometry.VisibilityRangeEndMargin=geometry.VisibilityRangeEnd*.1f;geometry.VisibilityRangeFadeMode=geometry.VisibilityRangeEnd>0?GeometryInstance3D.VisibilityRangeFadeModeEnum.Self:GeometryInstance3D.VisibilityRangeFadeModeEnum.Disabled;}
    }
    public Mesh lod_mesh(Mesh source,Settings cache)
    {
        if(source is not ArrayMesh mesh||mesh.GetSurfaceCount()==0||mesh.HasMeta("environment_lods")||source.GetMeta("kiwi_natural_lods",false).AsBool())return source;ulong key=source.GetInstanceId();if(cache.TryGetValue(key,out var cached))return cached.As<Mesh>();int indices=0;
        for(int surface=0;surface<source.GetSurfaceCount();surface++){if(mesh.SurfaceGetPrimitiveType(surface)!=Mesh.PrimitiveType.Triangles)return source;int length=mesh.SurfaceGetArrayIndexLen(surface);indices+=length>0?length:mesh.SurfaceGetArrayLen(surface);}if(indices<768)return source;
        var result=_lod.prepare(mesh)??mesh;if(cache.Count>=256)cache.Clear();cache[key]=result;return result;
    }
    private static Mesh FullScatterMesh(Mesh source)
    {
        if(source is not ArrayMesh mesh||!source.GetMeta("kiwi_natural_lods",false).AsBool())
            return (Mesh)source.Duplicate(false);
        using var levels=source.GetMeta("environment_lods",new GArray()).AsGodotArray();
        bool any=false;
        foreach(var value in levels){using var level=value.AsGodotDictionary();if(level.Count>0){any=true;break;}}
        if(!any)return (Mesh)source.Duplicate(false);
        var result=new ArrayMesh();var emptyLevels=new GArray();
        for(int i=0;i<mesh.GetSurfaceCount();i++)
        {
            using var arrays=mesh.SurfaceGetArrays(i);
            result.AddSurfaceFromArrays(mesh.SurfaceGetPrimitiveType(i),arrays);
            result.SurfaceSetMaterial(i,mesh.SurfaceGetMaterial(i));emptyLevels.Add(new Settings());
        }
        foreach(StringName name in mesh.GetMetaList())result.SetMeta(name,mesh.GetMeta(name));
        result.SetMeta("environment_lods",emptyLevels);return result;
    }
    public Mesh scatter_mesh(Node3D owner,Mesh source,bool lod)
    {
        string key=unchecked((long)source.GetInstanceId()).ToString(CultureInfo.InvariantCulture)+":"+(lod?"true":"false");var meshes=State(owner,"_scatter_mesh_scope");if(meshes.TryGetValue(key,out var cached))return cached.As<Mesh>();if(meshes.Count>=128)meshes.Clear();
        var result=lod?(Mesh)lod_mesh(source,State(owner,"_asset_lod_scope")).Duplicate(false):FullScatterMesh(source);var scope=State(owner,"_material_scope");for(int surface=0;surface<result.GetSurfaceCount();surface++)
        {
            if(source.SurfaceGetMaterial(surface) is not ShaderMaterial authored)continue;
            bool foliage=authored.GetMeta("kiwi_natural_foliage",false).AsBool();
            Variant identity=foliage?Variant.From("scatter-climate:"+authored.GetInstanceId().ToString(CultureInfo.InvariantCulture)):Variant.From(authored.GetInstanceId());
            if(!scope.TryGetValue(identity,out var material)){material=foliage?Variant.From(KiwiEnvironmentAssets.ScatterTimelineMaterial(authored)):Assets().Call("timeline_material",authored,true);scope[identity]=material;}
            result.SurfaceSetMaterial(surface,material.As<Material>());
            if(material.As<ShaderMaterial>()?.Shader?.GetMeta(ScatterFoliageClimate.CustomTag,false).AsBool()==true)result.SetMeta(ScatterFoliageClimate.CustomTag,true);
        }
        meshes[key]=result;return result;
    }
}
