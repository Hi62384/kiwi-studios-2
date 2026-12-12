using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

// Natural materials share ordinary uniform shader variants. Unlike instance
// uniforms this does not consume a fixed GPU instance allocation for every dry
// wall, trim, slab and roof in a city. Only wetted surfaces acquire overrides.
internal sealed class EnvironmentShaderWetness
{
    private readonly record struct Key(ulong Material,Vector3 Response);
    private sealed class Entry
    {
        internal ShaderMaterial Source,Material;
        internal string[] Uniforms=Array.Empty<string>();
        internal int Users;
        internal Entry(ShaderMaterial source,Vector3 response)
        {
            Source=source;
            // Resource.Duplicate enumerates ShaderMaterial's dynamic properties.
            // In Godot 4.6 that populates the ORIGINAL material's previously
            // unset uniform cache, including kiwi_wet_surface. Build the preview
            // explicitly instead: share its shader/textures, preserve rendering
            // settings and metadata, and read only actual parameter values.
            Material=new ShaderMaterial
            {
                Shader=source.Shader,
                ResourceName=source.ResourceName,
                RenderPriority=source.RenderPriority,
                NextPass=source.NextPass
            };
            foreach(StringName name in source.GetMetaList())
            {
                if(name.ToString()=="kiwi_timeline_link")continue;
                using var value=source.GetMeta(name);
                Material.SetMeta(name,value);
            }
            BindShader(response);
        }
        internal void BindShader(Vector3 response)
        {
            var shader=Source.Shader!;
            if(Material.Shader!=shader)Material.Shader=shader;
            Uniforms=shader.GetShaderUniformList().Select(value=>value.AsGodotDictionary()["name"].AsString())
                .Where(name=>name.Length>0&&name!="kiwi_wet_surface").ToArray();
            // Subsequent timeline evaluation drives the active wet material.
            // Seed its clock from the authored render copy at creation/rebind.
            string clock=Source.GetMeta("kiwi_time_uniform","").AsString();
            if(Array.IndexOf(Uniforms,clock)>=0)
            {
                using var time=Source.GetShaderParameter(clock);
                Material.SetShaderParameter(clock,time);
            }
            Material.SetShaderParameter("kiwi_wet_surface",response);
        }
        internal void Sync()
        {
            if(Source.Shader!=Material.Shader)return;
            string clock=Source.GetMeta("kiwi_time_uniform","").AsString();
            foreach(string uniform in Uniforms)
            {
                if(uniform==clock)continue;
                using var value=Source.GetShaderParameter(uniform);
                using var previous=Material.GetShaderParameter(uniform);
                // Godot.Variant is a native storage wrapper, not a semantic
                // equality comparer. Compare actual managed values; packed
                // uniform arrays need content equality rather than identity.
                if(previous.VariantType!=value.VariantType||
                    !System.Collections.StructuralComparisons.StructuralEqualityComparer.Equals(previous.Obj,value.Obj))
                    Material.SetShaderParameter(uniform,value);
            }
        }
    }
    private sealed record Slot(MeshInstance3D Mesh,int Surface,Material? Original,Key Key,Entry Entry);
    private readonly Dictionary<(ulong,int),Slot> _slots=new();
    private readonly Dictionary<Key,Entry> _variants=new();
    private readonly HashSet<(ulong,int)> _active=new();
    private readonly HashSet<Entry> _synced=new();
    internal void Begin(){_active.Clear();_synced.Clear();}
    // A negative surface index denotes GeometryInstance3D.MaterialOverride.
    // This is needed for imported/generated objects with a whole-mesh finish.
    private static Material? Override(MeshInstance3D mesh,int surface)
        =>surface<0?mesh.MaterialOverride:mesh.GetSurfaceOverrideMaterial(surface);
    private static void SetOverride(MeshInstance3D mesh,int surface,Material? material)
    {
        if(surface<0)mesh.MaterialOverride=material;
        else mesh.SetSurfaceOverrideMaterial(surface,material);
    }
    internal void Apply(MeshInstance3D mesh,int surface,Vector3 response)
    {
        var identity=(mesh.GetInstanceId(),surface);
        if(_slots.TryGetValue(identity,out var old))
        {
            if(Override(mesh,surface)==old.Entry.Material&&old.Key.Response==response&&old.Entry.Source.Shader==old.Entry.Material.Shader)
            {
                _active.Add(identity);if(_synced.Add(old.Entry))old.Entry.Sync();return;
            }
            Release(identity,old);
        }
        if((surface<0?mesh.MaterialOverride:mesh.GetActiveMaterial(surface)) is not ShaderMaterial source||source.Shader==null||
           !source.Shader.GetMeta("kiwi_weather_material_uniform",false).AsBool())return;
        var key=new Key(source.GetInstanceId(),response);
        if(!_variants.TryGetValue(key,out var entry))
        {entry=new Entry(source,response);_variants.Add(key,entry);}
        // The material may have been reconfigured while a variant was live.
        // Refresh a shared variant in place so every holder sees the new shader.
        if(entry.Material.Shader!=source.Shader)
        {
            entry.BindShader(response);
            _synced.Remove(entry);
        }
        if(_synced.Add(entry))entry.Sync();
        _slots.Add(identity,new Slot(mesh,surface,Override(mesh,surface),key,entry));
        entry.Users++;SetOverride(mesh,surface,entry.Material);_active.Add(identity);
    }
    private void Release((ulong,int) identity,Slot slot)
    {
        if(GodotObject.IsInstanceValid(slot.Mesh)&&(slot.Surface<0||slot.Surface<(slot.Mesh.Mesh?.GetSurfaceCount()??0))&&
            Override(slot.Mesh,slot.Surface)==slot.Entry.Material)
            SetOverride(slot.Mesh,slot.Surface,slot.Original);
        _slots.Remove(identity);
        slot.Entry.Users--;
        // Delay disposal until Trim: another surface with the same weather may
        // still need this variant in the current traversal.
    }
    internal void Trim()
    {
        foreach(var pair in _slots.Where(pair=>!_active.Contains(pair.Key)).ToArray())Release(pair.Key,pair.Value);
        foreach(var pair in _variants.Where(pair=>pair.Value.Users==0).ToArray())
        {_variants.Remove(pair.Key);_synced.Remove(pair.Value);pair.Value.Material.Dispose();}
    }
    internal void Reset(){Begin();Trim();}
    internal int Variants=>_variants.Count;
}
