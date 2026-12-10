using Godot;
using System;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;
public partial class FogMotionRenderOperations:RefCounted
{
    internal const string PreviewUnavailable = "Volumetric fog preview requires Forward+. Fog motion still simulates and can be baked.";
    private Shader BuiltIn=>GD.Load<Shader>("res://scripts/actors/fog/fog_surface.gdshader");
    private static FogVolume? Content(Node runtime){var value=runtime.Get("content");return value.VariantType==Variant.Type.Object?value.AsGodotObject() as FogVolume:null;}
    public void procedural(Node runtime,Settings values,double time)
    {
        var fog=Content(runtime);if(fog?.Material is not ShaderMaterial material||material.Shader!=BuiltIn)return;int mode=values.GetValueOrDefault("fog_motion_mode",0).AsInt32();bool enabled=mode is 1 or 3;material.SetShaderParameter("procedural_motion",enabled);if(!enabled)return;
        var wind=values.GetValueOrDefault("fog_wind",Vector3.Zero).AsVector3()*(float)values.GetValueOrDefault("fog_wind_influence",1.0).AsDouble();
        double frequency=values.GetValueOrDefault("fog_gust_frequency",1.0).AsDouble(), gust=values.GetValueOrDefault("fog_gust_strength",0.0).AsDouble();
        var basis=fog.GlobalBasis; double scale=(double)basis.X.Length()*basis.Y.Length()*basis.Z.Length();
        if(!double.IsFinite(time)||!double.IsFinite(frequency)||!double.IsFinite(gust)||!wind.IsFinite()||
            !fog.Size.IsFinite()||!double.IsFinite(scale)||scale<=0||!double.IsFinite(basis.Determinant())||Math.Abs(basis.Determinant())<=scale*1e-7)
        { material.SetShaderParameter("procedural_motion",false); return; }
        // Integrate the sinusoidal gust in either frequency direction. The
        // half-angle form avoids cancellation for small frequency * time.
        double phase=time*frequency;
        double elapsed=frequency!=0 ? time+gust*2*Math.Pow(Math.Sin(phase*.5),2)/frequency : time;
        var dimensions=fog.Size.Max(Vector3.One*.001f);var local=basis.Inverse()*wind*(float)elapsed;
        var rotation=values.GetValueOrDefault("fog_procedural_rotation",Vector3.Zero).AsVector3()*(float)(time*Math.PI/180);
        double seed=values.GetValueOrDefault("fog_seed",1).AsDouble()*1.732;
        double motionPhase=time*values.GetValueOrDefault("fog_turbulence_frequency",1.0).AsDouble()+seed;
        if(!local.IsFinite()||!rotation.IsFinite()||!double.IsFinite(seed)||!double.IsFinite(motionPhase))
        { material.SetShaderParameter("procedural_motion",false); return; }
        material.SetShaderParameter("motion_unit_offset",local/dimensions);material.SetShaderParameter("motion_world_offset",wind*(float)elapsed);material.SetShaderParameter("motion_rotation",Basis.FromEuler(rotation));material.SetShaderParameter("motion_turbulence",values.GetValueOrDefault("fog_turbulence",0.0));material.SetShaderParameter("motion_scale",values.GetValueOrDefault("fog_turbulence_scale",1.0));material.SetShaderParameter("motion_phase",motionPhase);material.SetShaderParameter("motion_seed",seed);
    }
    public void clear(Node? runtime)
    {
        if(runtime==null||Content(runtime) is not FogVolume fog)return;if(fog.Material is ShaderMaterial material){material.SetShaderParameter(material.Shader==BuiltIn?"has_simulation":"kiwi_simulation_enabled",false);if(material.Shader==BuiltIn){material.SetShaderParameter("has_thermal_simulation",false);material.SetShaderParameter("simulation_heat",default(Variant));}}foreach(string key in new[]{"kiwi_fog_simulation_texture","kiwi_fog_simulation_key","kiwi_fog_solid_key","kiwi_fog_shadow_grid","kiwi_fog_heat_texture","kiwi_fog_heat_key"})if(fog.HasMeta(key))fog.RemoveMeta(key);
    }
    public Settings apply(Node runtime,Settings state,Settings values)
    {
        var result=new Settings{["upload_ms"]=0.0,["error"]=""};if(Content(runtime) is not FogVolume fog)return result;
        if(!state.ContainsKey("fog_density")){clear(runtime);result["error"]="Fog simulation density is unavailable.";return result;}
        if (!FogEnvironmentCoordinator.SupportsRendering)
        {
            result["error"] = PreviewUnavailable;
            clear(runtime);
            return result;
        }
        if(fog.Material is not ShaderMaterial material){clear(runtime);result["error"]="Assign a built-in appearance or a fog shader with the kiwi_density sampler interface.";return result;}if(material.Shader==null){clear(runtime);result["error"]="The assigned fog material has no shader.";return result;}bool builtIn=material.Shader==BuiltIn,compatible=false;if(!builtIn){foreach(var value in material.Shader.GetShaderUniformList()){var uniform=value.AsGodotDictionary();if(uniform.GetValueOrDefault("name","").AsString()=="kiwi_density")compatible=true;}if(!compatible){clear(runtime);result["error"]="Simulation is calculated, but this custom fog shader does not sample kiwi_density.";return result;}}
        int n=state["fog_n"].AsInt32();var density=state["fog_density"].AsFloat32Array();
        var pose=state["fog_pose"].AsTransform3D();var dimensions=state["fog_size"].AsVector3();
        double basisScale=(double)pose.Basis.X.Length()*pose.Basis.Y.Length()*pose.Basis.Z.Length();
        double determinant=pose.Basis.Determinant();
        if(n is < 1 or > 32 || density.Length != n*n*n || !pose.IsFinite() ||
            !dimensions.IsFinite() || dimensions.X<=0 || dimensions.Y<=0 || dimensions.Z<=0 ||
            !double.IsFinite(basisScale) || basisScale<=0 || !double.IsFinite(determinant) ||
            Math.Abs(determinant)<=basisScale*1e-7 || !pose.AffineInverse().IsFinite())
        {
            result["error"]="Fog simulation has invalid grid data or domain transform.";
            clear(runtime);
            return result;
        }
        for(int i=0;i<density.Length;i++) if(!float.IsFinite(density[i]) || density[i]<0) density[i]=0;
        var solid = state.GetValueOrDefault("fog_solid", Array.Empty<byte>()).AsByteArray();
        if (solid.Length != density.Length)
        {
            clear(runtime); result["error"] = "Fog simulation occupancy does not match the grid."; return result;
        }
        long maskKey = GD.Hash(solid);
        long key=GD.Hash(new Godot.Collections.Array{n,density});var texture=fog.HasMeta("kiwi_fog_simulation_texture")?fog.GetMeta("kiwi_fog_simulation_texture").As<ImageTexture3D>():null;
        bool rebuild = texture == null || !GodotObject.IsInstanceValid(texture) || texture.GetWidth() != n ||
            texture.GetHeight() != n || texture.GetDepth() != n || texture.GetFormat() != Image.Format.Rgf;
        if (rebuild || fog.GetMeta("kiwi_fog_simulation_key", -1L).AsInt64() != key ||
            fog.GetMeta("kiwi_fog_solid_key", -1L).AsInt64() != maskKey)
        {
            ulong started = Time.GetTicksUsec();
            // R = concentration, G = free space. One texture, no additional
            // sampler, and a bounded 256 KiB at the maximum 32-cubed grid.
            var slices = new Godot.Collections.Array<Image>();
            var valuesRG = new float[n * n * 2];
            for (int z = 0; z < n; z++)
            {
                for (int i = 0; i < n * n; i++)
                {
                    int cell = z * n * n + i;
                    valuesRG[i * 2] = density[cell];
                    valuesRG[i * 2 + 1] = solid[cell] == 0 ? 1 : 0;
                }
                var bytes = new byte[valuesRG.Length * sizeof(float)];
                Buffer.BlockCopy(valuesRG, 0, bytes, 0, bytes.Length);
                slices.Add(Image.CreateFromData(n, n, false, Image.Format.Rgf, bytes));
            }
            if (rebuild)
            {
                texture = new ImageTexture3D();
                if (texture.Create(Image.Format.Rgf, n, n, n, false, slices) != Error.Ok)
                { clear(runtime); result["error"] = "Fog simulation texture creation failed."; return result; }
                fog.SetMeta("kiwi_fog_simulation_texture", texture);
            }
            else texture!.Update(slices);
            fog.SetMeta("kiwi_fog_simulation_key", key);
            fog.SetMeta("kiwi_fog_solid_key", maskKey);
            result["upload_ms"] = (Time.GetTicksUsec() - started) / 1000.0;
        }
        if (builtIn)
        {
            var heat = state.GetValueOrDefault("fog_heat", Array.Empty<float>()).AsFloat32Array();
            bool active = heat.Length == density.Length;
            if (active)
            {
                bool nonzero = false;
                for (int i = 0; i < heat.Length; i++)
                {
                    heat[i] = float.IsFinite(heat[i]) ? Math.Clamp(heat[i], 0, density[i]) : 0;
                    nonzero |= heat[i] > 1e-7f;
                }
                active = nonzero;
            }
            material.SetShaderParameter("has_thermal_simulation", active);
            if (active)
            {
                ulong started = Time.GetTicksUsec();
                long heatKey = GD.Hash(new Godot.Collections.Array { n, heat });
                var heatTexture = fog.HasMeta("kiwi_fog_heat_texture") ? fog.GetMeta("kiwi_fog_heat_texture").As<ImageTexture3D>() : null;
                if (heatTexture == null || !GodotObject.IsInstanceValid(heatTexture) || heatTexture.GetWidth() != n ||
                    !fog.HasMeta("kiwi_fog_heat_key") || fog.GetMeta("kiwi_fog_heat_key").AsInt64() != heatKey)
                {
                    var bytes = new byte[heat.Length * 4];
                    Buffer.BlockCopy(heat, 0, bytes, 0, bytes.Length);
                    var slices = new Godot.Collections.Array<Image>();
                    for (int z = 0; z < n; z++)
                    {
                        var slice = new byte[n * n * 4];
                        Buffer.BlockCopy(bytes, z * slice.Length, slice, 0, slice.Length);
                        slices.Add(Image.CreateFromData(n, n, false, Image.Format.Rf, slice));
                    }
                    if (heatTexture == null || !GodotObject.IsInstanceValid(heatTexture) || heatTexture.GetWidth() != n)
                    {
                        heatTexture = new ImageTexture3D();
                        if (heatTexture.Create(Image.Format.Rf, n, n, n, false, slices) != Error.Ok)
                        { clear(runtime); result["error"] = "Fog thermal texture creation failed."; return result; }
                        fog.SetMeta("kiwi_fog_heat_texture", heatTexture);
                    }
                    else heatTexture.Update(slices);
                    fog.SetMeta("kiwi_fog_heat_key", heatKey);
                }
                material.SetShaderParameter("simulation_heat", heatTexture!);
                double intensity = values.GetValueOrDefault("fog_thermal_emission", 4.0).AsDouble();
                material.SetShaderParameter("thermal_emission", double.IsFinite(intensity) ? Math.Clamp(intensity, 0, 16) : 0);
                result["upload_ms"] = result["upload_ms"].AsDouble() + (Time.GetTicksUsec() - started) / 1000.0;
            }
            else
            {
                material.SetShaderParameter("simulation_heat", default(Variant));
                if (fog.HasMeta("kiwi_fog_heat_texture")) fog.RemoveMeta("kiwi_fog_heat_texture");
                if (fog.HasMeta("kiwi_fog_heat_key")) fog.RemoveMeta("kiwi_fog_heat_key");
            }
        }
        fog.GlobalTransform=pose;fog.Size=dimensions;fog.Shape=RenderingServer.FogVolumeShape.Box;fog.SetMeta("kiwi_fog_shadow_grid",new Settings{["n"]=n,["density"]=density,["solid"]=solid,["key"]=key,["solid_key"]=maskKey,["time"]=state["fog_time"]});var toUnit=new Transform3D(Basis.FromScale(Vector3.One/dimensions),Vector3.One*.5f)*pose.AffineInverse();material.SetShaderParameter(builtIn?"simulation_density":"kiwi_density",texture!);material.SetShaderParameter(builtIn?"simulation_to_unit":"kiwi_density_world_to_unit",toUnit);material.SetShaderParameter(builtIn?"has_simulation":"kiwi_simulation_enabled",true);if(builtIn){material.SetShaderParameter("world_to_local",pose.AffineInverse());material.SetShaderParameter("volume_dimensions",dimensions);material.SetShaderParameter("has_simulation_mask",true);material.SetShaderParameter("global_volume",false);procedural(runtime,values,state["fog_time"].AsDouble());}return result;
    }
}
