using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings=Godot.Collections.Dictionary;

public partial class ModelComponentOperations : RefCounted
{
    private readonly RigBindingWeights _bindings=new();
    private readonly ModelMeshOperations _mesh=new();
    private readonly ModelModifiers _modifiers=new();
    private readonly ModelNaturalRender _natural=new();
    public Resource copy_component(Resource source,bool newIdentity)
    {
        var result=new KiwiModelComponent();
        result.Set("id",newIdentity?Guid.NewGuid().ToString("N"):source.Get("id"));
        foreach(string property in new[]{"title","parent_id","transform","pivot","visible","locked","generator","is_skeleton","is_group","skin","skin_mesh","skeleton_id","geometry_source","geometry_source_hash"}) result.Set(property,source.Get(property));
        var mesh=source.Get("mesh").As<Resource>();result.Set("mesh",mesh==null?default(Variant):Variant.From(_mesh.copy_mesh(mesh)));
        result.Set("parameters",source.Get("parameters").AsGodotDictionary().Duplicate(true));result.Set("modifiers",source.Get("modifiers").AsGodotArray().Duplicate(true));
        result.Set("surface_materials",source.Get("surface_materials").AsGodotArray().Duplicate(false));result.Set("bones",source.Get("bones").AsGodotArray().Duplicate(true));
        var binding=source.Get("binding").As<Resource>();result.Set("binding",binding==null?default(Variant):Variant.From(_bindings.copy_binding(binding)));
        result.Set("structural",source.Get("structural").AsGodotDictionary().Duplicate(true));var growth=source.Get("growth").As<Resource>();result.Set("growth",growth==null?default:growth.Call("copy_data"));return result;
    }
    internal static Material? PreviewMaterial(Material? material,Settings? scope)
    {
        if(material is not ShaderMaterial)return material;
        var assets=GD.Load<CSharpScript>("res://Workspaces/EnvironmentWorkspace/KiwiEnvironmentAssets.cs");
        if(scope!=null)
        {
            ulong identity=material.GetInstanceId();
            if(!scope.TryGetValue(identity,out var scoped)){scoped=assets.Call("timeline_material",material,true);scope[identity]=scoped;}
            return scoped.As<Material>();
        }
        return assets.Call("timeline_material",material,false).As<Material>();
    }

    public ArrayMesh render_mesh(Resource component,Variant materialScope)
        => RenderEvaluated(component, materialScope, _modifiers.evaluate(component));

    internal ArrayMesh RenderInDocument(Resource component, Variant materialScope, Dictionary<string, Resource> lookup)
        => RenderEvaluated(component, materialScope, _modifiers.EvaluateInDocument(component, lookup));

    internal ArrayMesh RenderEvaluated(Resource component, Variant materialScope, Resource evaluated, bool forceTopology = false)
    {
        var authored = component.Get("mesh").As<Resource>();
        var original = component.Get("geometry_source").AsGodotObject() as ArrayMesh;
        bool unchanged = !forceTopology && authored != null && original != null &&
            !component.Get("modifiers").AsGodotArray<Settings>().Any(modifier=>modifier.GetValueOrDefault("enabled",true).AsBool()) &&
            !ModelRetopologyFit.Active(component) && component.Get("geometry_source_hash").AsInt64() ==
            GD.Hash(new Godot.Collections.Array { authored.Get("vertices"), authored.Get("faces"), authored.Get("uv"), authored.Get("materials"), authored.Get("corner_colors") });
        var deformed = !forceTopology && !unchanged && component is KiwiModelComponent model ? ModelBlendShapeDeformation.Evaluate(model) : null;
        var result = unchanged ? (ArrayMesh)original!.Duplicate() : deformed ?? _mesh.render_mesh(evaluated,ModelModifiers.Materials(component, evaluated));
        if (!unchanged && deformed == null && original != null && original.GetBlendShapeCount() > 0)
            result.SetMeta("kiwi_shape_targets_unavailable", true);
        if (unchanged || deformed != null)
        {
            var materials = component.Get("surface_materials").AsGodotArray<Material>();
            int[] slots=result.HasMeta("kiwi_modifier_source_surfaces")
                ?result.GetMeta("kiwi_modifier_source_surfaces").AsInt32Array():Array.Empty<int>();
            for (int surface = 0; surface < result.GetSurfaceCount(); surface++)
            {
                int slot=slots.Length==result.GetSurfaceCount()?slots[surface]:surface;
                if((uint)slot<(uint)materials.Count)result.SurfaceSetMaterial(surface,materials[slot]);
            }
        }
        Settings? scope=materialScope.VariantType==Variant.Type.Dictionary?materialScope.AsGodotDictionary():null;
        for(int surface=0;surface<result.GetSurfaceCount();surface++)
        {
            var material=result.SurfaceGetMaterial(surface);if(material is ShaderMaterial)
                result.SurfaceSetMaterial(surface,PreviewMaterial(material,scope));
        }
        var parameters=component.Get("parameters").AsGodotDictionary();
        if(parameters.ContainsKey("architecture_type"))
        {
            result.SetMeta("kiwi_editable_topology",evaluated);
            if(!parameters.TryGetValue("_architecture_manual",out var manual)||!manual.AsBool()) result.SetMeta("kiwi_compound_points",GD.Load<CSharpScript>("res://Workspaces/EnvironmentWorkspace/architecture/BuildingCollision.cs").Call("parts",evaluated));
        }
        return _natural.prepare(result,component);
    }
}
