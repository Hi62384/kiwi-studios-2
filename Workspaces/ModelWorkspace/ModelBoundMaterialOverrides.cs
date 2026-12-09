using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

// Keep edits to component materials visible on cached skin meshes without
// changing a mesh shared by another instance or rebuilding skin weights.
internal static class ModelBoundMaterialOverrides
{
    internal static string ModelCacheKey(Variant source,string componentId,Variant fallback)
    {
        static string Identity(Variant value)
        {
            if(value.VariantType!=Variant.Type.Object)return value.ToString();
            var instance=value.AsGodotObject();
            return GodotObject.IsInstanceValid(instance)?"embedded:"+instance!.GetInstanceId():"";
        }
        // Scene undo can replace the embedded fallback while leaving the file
        // path and component ID unchanged. Include its identity so the
        // instance is rebuilt instead of retaining stale component data.
        return Identity(source)+":"+componentId+":"+Identity(fallback);
    }

    internal static void RefreshBoundChildren(Node content,Resource item)
    {
        var binding=item.Get("binding").As<Resource>();
        var skin=item.Get("skin_mesh").As<Mesh>();
        if(binding==null&&skin==null)return;
        var materials=item.Get("surface_materials").AsGodotArray<Material>();
        foreach(var child in content.GetChildren())
        {
            if(child is not MeshInstance3D visual||visual.Mesh==null)continue;
            var source=binding?.Get("source_mesh").As<Mesh>()??skin??visual.Mesh;
            Apply(visual,source,true,materials,static material=>material,item);
        }
    }

    internal static void Apply(MeshInstance3D visual,Mesh? source,bool bound,
        Godot.Collections.Array<Material> materials,Func<Material?,Material?> previewMaterial,Resource? component=null)
    {
        if(visual.Mesh==null)return;
        int count=visual.Mesh.GetSurfaceCount();
        int[] slots=source!=null&&source.HasMeta("kiwi_modifier_source_surfaces")&&
            source.GetMeta("kiwi_modifier_source_surfaces").VariantType==Variant.Type.PackedInt32Array
            ?source.GetMeta("kiwi_modifier_source_surfaces").AsInt32Array():Array.Empty<int>();
        bool unresolvedNative=false;
        if(slots.Length!=count&&bound&&component is KiwiModelComponent {geometry_source:null,mesh:{ } native} model&&
           source is ArrayMesh original&&original.GetBlendShapeCount()==0&&
           !model.modifiers.Any(modifier=>modifier.GetValueOrDefault("enabled",true).AsBool()))
        {
            // Older native bindings did not record logical surface slots.
            // Recover them only when the original source exactly matches the
            // native render, and cache the result on this visual rather than
            // modifying a mesh that might be shared by other components.
            using var topologyKey=new Godot.Collections.Array {native.materials,native.faces};
            string key=$"{original.GetInstanceId()}:{native.GetInstanceId()}:{GD.Hash(topologyKey)}";
            if(!visual.HasMeta("_kiwi_recovered_slots_key")||visual.GetMeta("_kiwi_recovered_slots_key").AsString()!=key)
            {
                using var baseline=native.render_mesh(model.surface_materials);
                int[] recovered=Array.Empty<int>();
                if(RigBindingImport.MatchingShapeSources(original,baseline)&&ModelImportedMaterialRemap.StampNativeMaterialSlots(native,baseline))
                    recovered=baseline.GetMeta("kiwi_modifier_source_surfaces").AsInt32Array();
                visual.SetMeta("_kiwi_recovered_slots_key",key);visual.SetMeta("_kiwi_recovered_slots",recovered);
            }
            slots=visual.GetMeta("_kiwi_recovered_slots").AsInt32Array();
            unresolvedNative=slots.Length!=count;
        }
        for(int surface=0;surface<count;surface++)
        {
            int slot=slots.Length==count?slots[surface]:surface;
            Material? material=bound&&!unresolvedNative&&(uint)slot<(uint)materials.Count?materials[slot]:null;
            material=previewMaterial(material);
            if(visual.GetSurfaceOverrideMaterial(surface)!=material)
                visual.SetSurfaceOverrideMaterial(surface,material);
        }
    }
}
