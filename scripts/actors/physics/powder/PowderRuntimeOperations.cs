using Godot;
using System;
using System.Collections.Generic;
using GArray=Godot.Collections.Array;
using Settings=Godot.Collections.Dictionary;
public partial class PowderRuntimeOperations:RefCounted
{
    private static Resource? ResourceValue(Variant value)=>value.VariantType==Variant.Type.Object?value.AsGodotObject() as Resource:null;
    private readonly PowderMaterialOperations _material=new();private readonly PowderSourceOperations _source=new();private readonly ActorAnimationOperations _animation=new();private readonly Expression _equal=new();
    public PowderRuntimeOperations(){_equal.Parse("a == b",new[]{"a","b"});}private static Variant Get(Settings values,string key,Variant fallback=default)=>values.TryGetValue(key,out var value)?value:fallback;
    public void ready(Node3D owner){var material=new ShaderMaterial{Shader=GD.Load<Shader>("res://scripts/actors/physics/powder/powder.gdshader")};owner.Set("grain_material",material);add_batch(owner);owner.Set("grains",owner.Get("batches").AsGodotArray()[0]);}
    public void add_batch(Node3D owner){var batches=owner.Get("batches").AsGodotArray();var node=new MultiMeshInstance3D{Name="Grains"+batches.Count};owner.Get("content").As<Node>().AddChild(node);node.TopLevel=true;node.GlobalTransform=Transform3D.Identity;node.Layers=1;if(owner is KiwiPowderRuntime powder)node.Visible=powder.Bulk.GrainsVisible;node.Multimesh=new MultiMesh{TransformFormat=MultiMesh.TransformFormatEnum.Transform3D,UseCustomData=true};node.MaterialOverride=owner.Get("grain_material").As<Material>();batches.Add(node);}
    public void assign_material_override(Node3D owner,Material? material){foreach(var value in owner.Get("batches").AsGodotArray())value.As<MultiMeshInstance3D>().MaterialOverride=material;if(owner is KiwiPowderRuntime powder)powder.Bulk.SetMaterial(material);}
    public void clear_grains(Node3D owner){foreach(var value in owner.Get("batches").AsGodotArray())value.As<MultiMeshInstance3D>().Multimesh.InstanceCount=0;owner.Set("preview_key",-1);if(owner is KiwiPowderRuntime powder){powder.MaximumRadius=0;powder.Bulk.Clear(powder);}}

    internal void UpdateDetail(KiwiPowderRuntime owner, bool appearanceChanged)
    {
        var visual = owner.visual_values;
        int authored = Get(visual, "powder_render_detail", 1).AsInt32();
        bool automatic = authored == 3 && (PowderGrainContactShape.Aspect(visual) > 1 || Get(visual, "powder_grain_shape", 1).AsInt32() != 4);
        if (owner.AutomaticDetail != automatic || owner.IsProcessing() != automatic)
        {
            owner.AutomaticDetail = automatic;
            owner.SetProcess(automatic);
        }
        int detail = automatic ? ProjectedDetail(owner) : Math.Clamp(authored, 0, 2);
        if (!appearanceChanged && owner.CurrentDetail == detail)
            return;
        owner.CurrentDetail = detail;
        using var request = visual.Duplicate();
        request["powder_render_detail"] = detail;
        var next = KiwiPowderGeometry.variants(request);
        if (_equal.Execute(new GArray { owner.geometry, next }).AsBool() && owner.geometry.Count == next.Count)
            return;
        if (owner.geometry.Count != next.Count)
            owner.preview_key = -1;
        owner.geometry = next;
        while (owner.batches.Count < next.Count)
            add_batch(owner);
        for (int index = 0; index < owner.batches.Count; index++)
        {
            var batch = owner.batches[index].Multimesh;
            batch.Mesh = next[index < next.Count ? index : 0];
            if (index >= next.Count)
                batch.InstanceCount = 0;
        }
    }

    private static int ProjectedDetail(KiwiPowderRuntime owner)
    {
        Viewport viewport = owner.GetViewport();
        if (viewport.GetMeta("kiwi_scene_frame_capture", false).AsBool())
            return 2;
        Camera3D? camera = viewport.GetCamera3D();
        if (camera == null || owner.MaximumRadius <= 0)
            return 1;

        Vector3 forward = -camera.GlobalBasis.Z.Normalized();
        Vector3 center = owner.GrainBounds.GetCenter();
        float depth = Math.Max(camera.Near, (center - camera.GlobalPosition).Dot(forward) - owner.GrainBounds.Size.Length() * .5f);
        Vector3 world = camera.GlobalPosition + forward * depth;
        float pixels = camera.UnprojectPosition(world).DistanceTo(
            camera.UnprojectPosition(world + camera.GlobalBasis.X.Normalized() * owner.MaximumRadius));
        // Hysteresis keeps the geometry stable while the camera hovers near a threshold.
        if (pixels > (owner.CurrentDetail == 2 ? 7 : 9))
            return 2;
        return pixels > (owner.CurrentDetail >= 1 ? 2 : 3) ? 1 : 0;
    }
    public void evaluate(Node3D owner,double time,Settings values)
    {
        var visual=_material.appearance(values);owner.Set("visual_values",visual);if(owner is KiwiPowderRuntime powder)UpdateDetail(powder,true);long appearanceKey=(long)GD.Hash(visual);var material=owner.Get("grain_material").As<ShaderMaterial>();if(owner.Get("_appearance_key").AsInt64()!=appearanceKey){owner.Set("_appearance_key",appearanceKey);string[][] pairs={new[]{"base_color","powder_color"},new[]{"secondary_color","powder_secondary"},new[]{"variation","powder_color_variation"},new[]{"roughness","powder_roughness"},new[]{"roughness_variation","powder_roughness_variation"},new[]{"metallic","powder_metallic"},new[]{"specular","powder_specular"},new[]{"opacity","powder_opacity"},new[]{"airborne_opacity","powder_airborne_opacity"},new[]{"texture_scale","powder_texture_scale"},new[]{"texture_offset","powder_texture_offset"},new[]{"texture_blend","powder_texture_blend"},new[]{"texture_tint","powder_texture_tint"},new[]{"detail_intensity","powder_detail_intensity"},new[]{"normal_strength","powder_normal_strength"}};foreach(var pair in pairs)if(visual.TryGetValue(pair[1],out var value))material.SetShaderParameter(pair[0],value);material.SetShaderParameter("texture_rotation",Mathf.DegToRad(Get(visual,"powder_texture_rotation",0).AsDouble()));material.SetShaderParameter("flat_shading",Get(visual,"powder_style",0).AsInt32()==1);}foreach(var pair in new[]{new[]{"powder_texture","albedo_map","has_albedo"},new[]{"powder_normal","normal_map","has_normal"},new[]{"powder_roughness_texture","roughness_map","has_roughness"}}){var texture=owner.Call("_texture_for_value",Get(visual,pair[0])).As<Texture2D>();material.SetShaderParameter(pair[1],texture==null?default(Variant):Variant.From(texture));material.SetShaderParameter(pair[2],texture!=null);}string warning="";var reference=ResourceValue(Get(visual,"powder_surface_material"));var data=ActorDataOperations.ScriptIs(reference,"res://scripts/actors/core/actor_object_reference.gd")?_animation.resolve_reference(reference!):null;if(data!=null){if(data.Get("type_id").AsString()=="shader_material"){var source=Get(data.Get("values").AsGodotDictionary(),"shader_path","");Shader? shader=source.VariantType==Variant.Type.Object?source.AsGodotObject() as Shader:source.VariantType==Variant.Type.String&&ResourceLoader.Exists(source.AsString())?ResourceLoader.Load(source.AsString()) as Shader:null;if(shader==null||shader.GetMode()!=Shader.Mode.Spatial)warning="Powder needs a spatial shader. Showing its built-in grain material instead.";}if(warning.Length==0)owner.Call("_apply_material_reference",reference!,default(Variant),false);}owner.Set("material_warning",warning);if(data==null||warning.Length>0)assign_material_override(owner,material);owner.Call("set_timeline_time",time);if(!Get(values,"powder_enabled",true).AsBool()||!Get(Get(values,"physics",new Settings()).AsGodotDictionary(),"enabled",true).AsBool())clear_grains(owner);
    }
    public void show_state(KiwiPowderRuntime owner, Settings state)
    {
        if (owner.geometry.Count == 0 && owner.actor is { } actor) owner.evaluate(0, actor.values);
        int variants = owner.geometry.Count;
        if (variants == 0) return;
        var points = state["points"].AsVector3Array();
        var radii = state["powder_radii"].AsFloat32Array();
        if (points.Length != radii.Length)
        {
            owner.clear_grains();
            return;
        }

        var ids = Get(state, "powder_ids", Array.Empty<int>()).AsInt32Array();
        var visual = owner.visual_values;
        long seed = Get(visual, "powder_visual_seed", 17).AsInt64();
        float aspect = PowderGrainContactShape.Aspect(visual);
        double rotation = aspect > 1 ? 0 : Get(visual, "powder_rotation_variation", 1).AsDouble();
        var appearance = (seed, rotation, variants, aspect);
        if (owner.AppearanceIdentity != appearance || owner.GrainAppearances.Count > 131072)
        {
            owner.GrainAppearances.Clear();
            owner.AppearanceIdentity = appearance;
            owner.preview_key = -1;
        }
        var spin = Get(state, PowderAngularMotion.Orientations, Array.Empty<Vector4>()).AsVector4Array();
        var phase = Get(state, "powder_phase", Array.Empty<byte>()).AsByteArray();
        using var frame = new GArray { points, radii, ids, spin, phase };
        long key = (long)GD.Hash(frame);
        owner.Bulk.Update(owner, points, radii, visual, key, phase);
        if (owner.preview_key == key) return;
        owner.preview_key = key;
        owner.preview_updates++;

        var bounds = points.Length > 0 ? new Aabb(points[0], Vector3.Zero) : new Aabb();
        float maximum = 0;
        Span<int> counts = stackalloc int[variants];
        counts.Clear();
        for (int i = 0; i < points.Length; i++)
        {
            int id = ids.Length == points.Length ? ids[i] : i;
            if (!owner.GrainAppearances.TryGetValue(id, out var look))
            {
                using var rng = _source.rng_for(seed, id);
                int variant = rng.RandiRange(0, variants - 1);
                var basis = Basis.FromEuler(new Vector3(rng.Randf(), rng.Randf(), rng.Randf()) * (float)(Math.Tau * rotation));
                look = new KiwiPowderRuntime.GrainAppearance(variant, basis, new Vector4(rng.Randf(), rng.Randf(), rng.Randf(), 1));
                owner.GrainAppearances[id] = look;
            }
            counts[look.Variant]++;
            bounds = bounds.Expand(points[i]);
            maximum = Math.Max(maximum, radii[i] * Math.Max(1.8f, aspect));
        }
        owner.GrainBounds = bounds;
        owner.MaximumRadius = maximum / 1.8f;
        var buffers = new float[variants][];
        for (int variant = 0; variant < variants; variant++)
            buffers[variant] = counts[variant] == 0 ? Array.Empty<float>() : new float[counts[variant] * 16];
        Span<int> cursors = stackalloc int[variants];
        cursors.Clear();
        bool rotated = spin.Length == points.Length;
        for (int i = 0; i < points.Length; i++)
        {
            var look = owner.GrainAppearances[ids.Length == points.Length ? ids[i] : i];
            var basis = rotated ? new Basis(PowderAngularMotion.Orientation(spin[i])) * look.RestBasis : look.RestBasis;
            basis = basis.Scaled(Vector3.One * radii[i]);
            var point = points[i];
            int variant = look.Variant;
            var buffer = buffers[variant];
            int slot = cursors[variant]++ * 16;
            buffer[slot] = basis.X.X; buffer[slot + 1] = basis.Y.X; buffer[slot + 2] = basis.Z.X; buffer[slot + 3] = point.X;
            buffer[slot + 4] = basis.X.Y; buffer[slot + 5] = basis.Y.Y; buffer[slot + 6] = basis.Z.Y; buffer[slot + 7] = point.Y;
            buffer[slot + 8] = basis.X.Z; buffer[slot + 9] = basis.Y.Z; buffer[slot + 10] = basis.Z.Z; buffer[slot + 11] = point.Z;
            for (int component = 0; component < 4; component++) buffer[slot + 12 + component] = look.Custom[component];
            if (i < phase.Length && phase[i] == 2) buffer[slot + 15] = .5f;
        }
        for (int variant = 0; variant < variants; variant++)
        {
            var batch = owner.batches[variant].Multimesh;
            if (batch.InstanceCount != counts[variant]) batch.InstanceCount = counts[variant];
            if (counts[variant] == 0) continue;
            batch.Buffer = buffers[variant];
            batch.CustomAabb = bounds.Grow(maximum);
        }
    }
    public int instance_count(Node3D owner){int count=0;foreach(var value in owner.Get("batches").AsGodotArray())count+=value.As<MultiMeshInstance3D>().Multimesh.InstanceCount;return count;}
}
