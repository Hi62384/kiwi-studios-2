using Godot;
using System;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;
public partial class FogActorOperations
{
    private void ApplyCustomInputs(FogVolume fog, ShaderMaterial material, Settings values, bool global, int shape)
    {
        if (material.Shader is not { } shader) return;
        using var explicitValues = resolve(Get(values, "material"))?.Get("values").AsGodotDictionary();
        using var authored = explicitValues?.GetValueOrDefault("uniforms", new Settings()).AsGodotDictionary();
        using var uniforms = shader.GetShaderUniformList();
        var bindings = new Dictionary<string, Variant.Type>(StringComparer.Ordinal);
        foreach (var raw in uniforms)
        {
            using var uniform = raw.AsGodotDictionary();
            string name = Get(uniform, "name", "").AsString();
            if (name.StartsWith("kiwi_fog_", StringComparison.Ordinal) && authored?.ContainsKey(new StringName(name)) != true)
                bindings[name] = (Variant.Type)Get(uniform, "type", 0).AsInt32();
        }

        bool Accepts(string name, Variant.Type type) => bindings.TryGetValue(name, out var actual) && actual == type;
        bool Automatic(string name) => authored?.ContainsKey(new StringName(name)) != true;
        void Set(string name, Variant value)
        {
            if (Accepts(name, value.VariantType) && Automatic(name)) material.SetShaderParameter(name, value);
        }
        bool CanBindVolume(string name) => Accepts(name, Variant.Type.Object) &&
            System.Text.RegularExpressions.Regex.IsMatch(shader.Code, $@"\buniform\s+sampler3D\s+{name}\b");

        var pose = fog.GlobalTransform;
        bool hasUnitVolume = !global && ValidFogTransform(pose);
        var toUnit = hasUnitVolume
            ? new Transform3D(Basis.FromScale(Vector3.One / fog.Size), Vector3.One * .5f) * pose.AffineInverse()
            : Transform3D.Identity;
        const string transformUniform = "kiwi_fog_world_to_unit";
        if (Accepts(transformUniform, Variant.Type.Projection)) Set(transformUniform, new Projection(toUnit));
        else Set(transformUniform, toUnit);
        Set("kiwi_fog_size", fog.Size);
        Set("kiwi_fog_shape", shape);
        Set("kiwi_fog_global", global);
        Set("kiwi_fog_base_density", Math.Max(0, N(values, "density", 1)));
        Set("kiwi_fog_edge_fade", Math.Max(0, N(values, "edge_fade", .1)));
        const string albedoUniform = "kiwi_fog_albedo";
        const string emissionUniform = "kiwi_fog_emission";
        const string emissionEnergyUniform = "kiwi_fog_emission_energy";
        if (bindings.ContainsKey(albedoUniform) || bindings.ContainsKey(emissionUniform) ||
            bindings.ContainsKey(emissionEnergyUniform))
        {
            using var appearance = resolve(Get(values, "appearance"))?.Get("values").AsGodotDictionary();
            var albedo = appearance?.GetValueOrDefault("color", Get(values, "albedo", Colors.White)).AsColor()
                ?? Get(values, "albedo", Colors.White).AsColor();
            var emission = appearance?.GetValueOrDefault("emission", Get(values, "emission", Colors.Black)).AsColor()
                ?? Get(values, "emission", Colors.Black).AsColor();
            SetColor(albedoUniform, albedo);
            SetColor(emissionUniform, emission);
            Set(emissionEnergyUniform, appearance?.GetValueOrDefault("emission_energy", Get(values, "emission_energy", 1.0)).AsDouble()
                ?? N(values, "emission_energy", 1));
        }

        void SetColor(string name, Color color)
        {
            if (Accepts(name, Variant.Type.Color)) Set(name, color);
            else if (Accepts(name, Variant.Type.Vector3))
            {
                var linear = color.SrgbToLinear();
                Set(name, new Vector3(linear.R, linear.G, linear.B));
            }
        }

        Texture3D? field = null, boundary = null;
        bool bindField = CanBindVolume("kiwi_fog_field");
        bool bindBoundary = CanBindVolume("kiwi_fog_boundary");
        bool bindBoundaryTransform = Accepts("kiwi_fog_boundary_world_to_unit", Variant.Type.Projection) ||
            Accepts("kiwi_fog_boundary_world_to_unit", Variant.Type.Transform3D);
        var source = resolve(Get(values, "field"));
        if (bindField && hasUnitVolume && source != null)
        {
            using var settings = source.Get("values").AsGodotDictionary();
            int mode = (int)N(settings, "mode");
            if (Get(settings, "enabled", true).AsBool() && !Get(settings, "world_space", false).AsBool() &&
                !(mode == 8 && (int)N(settings, "cloud_type") is 4 or 5))
                field = _field.texture(settings, true);
        }
        string boundaryActor = shape == 7 ? Get(values, "boundary_actor", "").AsString() : "";
        fog.SetMeta("kiwi_boundary_actor", boundaryActor);
        bool actorBoundary = boundaryActor.Length > 0;
        if (bindBoundary && hasUnitVolume && shape == 7 && !actorBoundary)
        {
            using var prepared = _mesh.prepare(Get(values, "boundary_mesh", "").AsString());
            if (Get(prepared, "texture").VariantType == Variant.Type.Object)
                boundary = Get(prepared, "texture").AsGodotObject() as Texture3D;
            fog.SetMeta("fog_boundary_error", Get(prepared, "error", ""));
        }
        if (bindField && Automatic("kiwi_fog_field")) material.SetShaderParameter("kiwi_fog_field", field == null ? default : Variant.From(field));
        if (bindBoundary && Automatic("kiwi_fog_boundary")) material.SetShaderParameter("kiwi_fog_boundary", boundary == null ? default : Variant.From(boundary));
        Set("kiwi_fog_has_field", field != null);
        Set("kiwi_fog_has_boundary", !actorBoundary && boundary != null);
        if (bindBoundaryTransform) Set("kiwi_fog_boundary_world_to_unit", Transform3D.Identity);
        if (!actorBoundary && fog.HasMeta("kiwi_actor_boundary_slices")) fog.RemoveMeta("kiwi_actor_boundary_slices");

        string status = "The custom shader controls shading. Built-in appearance layers and procedural motion are bypassed.";
        if (source != null) status += field != null ? " The local density field is available to the shader." :
            " The authored density field is bypassed. Field input requires a local volume and a kiwi_fog_field sampler3D.";
        if (shape == 7 && actorBoundary && (!bindBoundary || !Accepts("kiwi_fog_has_boundary", Variant.Type.Bool) || !bindBoundaryTransform))
            status += " Scene mesh boundaries require kiwi_fog_boundary (sampler3D), kiwi_fog_has_boundary (bool), and kiwi_fog_boundary_world_to_unit (mat4) uniforms.";
        else if (shape == 7 && !actorBoundary && boundary == null && !bindBoundary)
            status += " Closed mesh clipping requires a kiwi_fog_boundary sampler3D.";
        fog.SetMeta("fog_custom_status", status);
    }

    private void ApplyLayers(FogVolume fog,ShaderMaterial material,List<Resource> layers)
    {
        var modes=new Vector4[5];var parameters=new Vector4[5];var directions=new Vector4[5];var scales=new Vector4[5];var offsets=new Vector4[5];var colors=new Vector4[5];var thresholds=new float[5];var uniformValues=new float[5];var masks=new float[5];var shapes=new Vector4[5];var rotations=new Vector4[5];var edges=new float[5];var ground=new Vector4[5];
        for(int i=0;i<5;i++){var f=i<layers.Count?layers[i].Get("values").AsGodotDictionary():new Settings();bool enabled=i<layers.Count&&Get(f,"enabled",true).AsBool();ground[i]=new Vector4((float)N(f,"cloud_type"),(float)N(f,"cloud_ground_height"),(float)N(f,"cloud_ground_falloff",2),0);modes[i]=new Vector4(enabled?1:0,(float)N(f,"mode"),(float)N(f,"combine",1),(float)N(f,"target"));parameters[i]=new Vector4((float)N(f,"strength",1),(float)N(f,"start"),(float)N(f,"end",1),(float)N(f,"falloff",1));var direction=V(f,"direction",Vector3.Up);directions[i]=new Vector4(direction.X,direction.Y,direction.Z,Get(f,"world_space",false).AsBool()?1:0);var scale=V(f,"scale",Vector3.One);scales[i]=new Vector4(scale.X,scale.Y,scale.Z,Get(f,"invert",false).AsBool()?1:0);var offset=V(f,"offset",Vector3.Zero);offsets[i]=new Vector4(offset.X,offset.Y,offset.Z,(float)Math.Max(.01,N(f,"contrast",1)));var color=Get(f,"color",Colors.White).AsColor();colors[i]=new Vector4(color.R,color.G,color.B,color.A);thresholds[i]=(float)N(f,"threshold");uniformValues[i]=(float)N(f,"value",1);var mask=_field.ResolveMask(f,out bool invalidMask);if(invalidMask){modes[i].X=0;fog.SetMeta("fog_boundary_error","Field mask reference is unavailable.");}masks[i]=mask!=null?1:0;if(mask!=null){var texture=_field.texture(mask.Get("values").AsGodotDictionary(),true);material.SetShaderParameter("mask_"+i,texture!=null?Variant.From(texture):default);if(texture==null){modes[i].X=0;fog.SetMeta("fog_boundary_error","Field mask is unavailable. Choose a readable 3D texture or a valid mask.");}}var dimensions=V(f,"shape_size",Vector3.One);shapes[i]=new Vector4(dimensions.X,dimensions.Y,dimensions.Z,(float)N(f,"shape"));var rotation=Quaternion.FromEuler(V(f,"shape_rotation",Vector3.Zero)*(Mathf.Pi/180));rotations[i]=new Vector4(rotation.X,rotation.Y,rotation.Z,rotation.W);edges[i]=(float)N(f,"shape_edge",.05);if(enabled&&(int)N(f,"mode") is 4 or 5 or 7 or 8){var texture=_field.texture(f,false);material.SetShaderParameter("field_"+i,texture!=null?Variant.From(texture):default);if(texture==null){modes[i].X=0;fog.SetMeta("fog_boundary_error","Field volume is unavailable. Choose a valid 3D texture or a closed Mesh resource.");}}}
        material.SetShaderParameter("field_mode",modes);material.SetShaderParameter("field_params",parameters);material.SetShaderParameter("field_direction",directions);material.SetShaderParameter("field_scale",scales);material.SetShaderParameter("field_offset",offsets);material.SetShaderParameter("field_color",colors);material.SetShaderParameter("field_threshold",thresholds);material.SetShaderParameter("field_value",uniformValues);material.SetShaderParameter("field_has_mask",masks);material.SetShaderParameter("field_shape",shapes);material.SetShaderParameter("field_rotation",rotations);material.SetShaderParameter("field_edge",edges);material.SetShaderParameter("field_cloud_ground",ground);fog.SetMeta("fog_status","Four appearance influences plus a density field. Anisotropy is controlled by World Environment. Custom shaders bypass built-in appearance.");
    }
}
