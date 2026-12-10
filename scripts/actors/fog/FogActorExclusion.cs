using Godot;
using System;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class FogActorOperations
{
    private static void AddExclusionProperties(Resource definition, ActorPropertyOperations properties)
    {
        void Add(string id, string label, Variant value, Settings options, bool keyframed = false)
        {
            var property = properties.create(id, label, value, keyframed);
            options["group"] = "Exclusion";
            property.Get("options").AsGodotDictionary().Merge(options, true);
            definition.Get("properties").AsGodotArray().Add(property);
        }

        Add("fog_exclusion_actor", "Follow actor", "", new Settings
        {
            ["actor_reference"] = true, ["actor_dimension"] = "3d",
            ["tooltip"] = "Moves and rotates the exclusion with this actor while its clip is active."
        });
        Add("fog_exclusion_bone", "Rig attachment", "", new Settings
        {
            ["tooltip"] = "Use a bone's animated pose as the center of the exclusion."
        });
        Add("fog_exclusion_shape", "Shape", 0, new Settings
        {
            ["choices"] = new GArray { "Box", "Sphere", "Ellipsoid", "Cylinder", "Cone", "Capsule", "Closed mesh", "Scene actor mesh" },
            ["refresh_inspector"] = true, ["tooltip"] = "Scene actor mesh uses the posed closed geometry; size, offset and bone attachment apply to the other shapes only."
        });
        Add("fog_exclusion_size", "Local size", Vector3.One, new Settings { ["min"] = .001 }, true);
        Add("fog_exclusion_offset", "Local offset", Vector3.Zero, new Settings(), true);
        Add("fog_exclusion_softness", "Edge softness", .05, new Settings { ["min"] = .001 }, true);
        Add("fog_exclusion_strength", "Strength", 1.0, new Settings { ["min"] = 0.0, ["max"] = 1.0 }, true);
        Add("fog_exclusion_mesh", "Closed mesh", "", new Settings
        {
            ["file_picker"] = true, ["extensions"] = new GArray { "tres", "res", "mesh" },
            ["native_resource_types"] = new GArray { "Mesh" }, ["file_resource_mode"] = "uneditable",
            ["visible_when"] = new Settings { ["property"] = "fog_exclusion_shape", ["values"] = new GArray { 6 } }
        });
    }

    private void PrepareExclusion(Node runtime, FogVolume fog, ShaderMaterial material, Settings values)
    {
        var native = runtime as BasicActorRuntime;
        string target = Get(values, "fog_exclusion_actor", "").AsString();
        int shape = (int)N(values, "fog_exclusion_shape");
        var bounds = new Aabb(Vector3.Zero, Vector3.One);
        using var closedMesh = target.Length > 0 && shape == 6
            ? _mesh.prepare(Get(values, "fog_exclusion_mesh", "").AsString()) : new Settings();
        var occupancy = Get(closedMesh, "texture").AsGodotObject() as Texture3D;
        if (shape == 6 && occupancy != null) bounds = closedMesh["bounds"].AsAabb();
        if (target.Length > 0 && shape == 6 && occupancy == null)
        {
            fog.SetMeta("fog_boundary_error", Get(closedMesh, "error", "Choose a valid closed mesh."));
            target = "";
        }
        fog.SetMeta("kiwi_exclusion_target", target);
        fog.SetMeta("kiwi_exclusion_scene_mesh", shape == 7);
        fog.SetMeta("kiwi_exclusion_bone", Get(values, "fog_exclusion_bone", "").AsString());
        fog.SetMeta("kiwi_exclusion_offset", V(values, "fog_exclusion_offset", Vector3.Zero));
        material.SetShaderParameter("has_exclusion", false);
        if (native != null) { native.FogExclusion = null; native.FogProjection = null; }
        if (target.Length == 0) return;
        var size = V(values, "fog_exclusion_size", Vector3.One).Abs().Max(Vector3.One * .001f);
        float softness = (float)Math.Max(.001, N(values, "fog_exclusion_softness", .05));
        float strength = (float)Math.Clamp(N(values, "fog_exclusion_strength", 1), 0, 1);
        material.SetShaderParameter("exclusion_shape", shape);
        material.SetShaderParameter("exclusion_size", size);
        material.SetShaderParameter("exclusion_bounds_min", bounds.Position);
        material.SetShaderParameter("exclusion_bounds_size", bounds.Size);
        material.SetShaderParameter("exclusion_mesh", occupancy != null ? Variant.From(occupancy) : default);
        material.SetShaderParameter("exclusion_softness", softness);
        material.SetShaderParameter("exclusion_strength", strength);
        if (native != null)
        {
            using var slices = occupancy != null ? closedMesh["slices"].AsGodotArray() : new GArray();
            var voxels = occupancy != null ? FogExclusionVoxels.Read(occupancy, slices) : null;
            native.FogExclusion = new FogExclusionProfile(shape, size, bounds, softness, strength, occupancy, voxels);
        }
    }

    public static void UpdateExclusion(BasicActorRuntime runtime, ActorRuntime? target)
    {
        runtime.FogProjection = null;
        if (runtime.content is not FogVolume fog || fog.Material is not ShaderMaterial material ||
            !ReferenceEquals(material, fog.GetMeta("kiwi_fog_material", default(Variant)).AsGodotObject())) return;
        bool hasTarget = target != null && target != runtime && target.active && target.supports_remote_transform();
        if (fog.GetMeta("kiwi_exclusion_scene_mesh", false).AsBool())
        {
            material.SetShaderParameter("has_exclusion", false);
            if (!hasTarget) return;
            using var prepared = PrepareActorBoundary(target);
            if (prepared.GetValueOrDefault("error", "").AsString().Length > 0 ||
                prepared.GetValueOrDefault("texture", default).AsGodotObject() is not Texture3D texture)
            {
                fog.SetMeta("fog_boundary_error", prepared.GetValueOrDefault("error", "Invalid exclusion mesh."));
                return;
            }
            var unit = prepared["world_to_unit"].AsTransform3D();
            if (!UsableBoundaryTransform(unit)) return;
            var dimensions = unit.AffineInverse().Basis.Scale.Abs();
            var map = new Transform3D(Basis.FromScale(dimensions), Vector3.Zero) * unit;
            if (!UsableBoundaryTransform(map)) return;
            using var slices = prepared["slices"].AsGodotArray();
            var bounds = new Aabb(Vector3.Zero, dimensions);
            float softness = material.GetShaderParameter("exclusion_softness").AsSingle();
            float strength = material.GetShaderParameter("exclusion_strength").AsSingle();
            var profile = new FogExclusionProfile(6, Vector3.One, bounds, softness, strength, texture, FogExclusionVoxels.Read(texture, slices));
            material.SetShaderParameter("exclusion_shape", 6);
            material.SetShaderParameter("exclusion_size", Vector3.One);
            material.SetShaderParameter("exclusion_bounds_min", Vector3.Zero);
            material.SetShaderParameter("exclusion_bounds_size", dimensions);
            material.SetShaderParameter("exclusion_mesh", texture);
            material.SetShaderParameter("exclusion_to_local", map);
            runtime.FogProjection = new FogExclusionProjection(profile, map);
            material.SetShaderParameter("has_exclusion", true);
            return;
        }
        if (hasTarget)
        {
            var pose = target!.remote_transform();
            string bone = fog.GetMeta("kiwi_exclusion_bone", "").AsString();
            if (bone.Length > 0 && target is ActorSkeletonRigRuntime rig)
            {
                var skeleton = rig.skeleton;
                int index = GodotObject.IsInstanceValid(skeleton) ? skeleton!.FindBone(bone) : -1;
                if (index < 0)
                {
                    material.SetShaderParameter("has_exclusion", false);
                    return;
                }
                pose = skeleton!.GlobalTransform * skeleton.GetBoneGlobalPose(index);
            }
            pose.Origin += pose.Basis * fog.GetMeta("kiwi_exclusion_offset", Vector3.Zero).AsVector3();
            // A determinant is proportional to the cube of scale. Compare
            // against the basis dimensions so small, valid targets are not
            // mistaken for a singular transform.
            var basis = pose.Basis;
            double scale = (double)basis.X.Length() * basis.Y.Length() * basis.Z.Length();
            double determinant = basis.Determinant();
            hasTarget = pose.IsFinite() && double.IsFinite(scale) && double.IsFinite(determinant) &&
                scale > 0 && Math.Abs(determinant) > scale * 1e-7;
            if (hasTarget)
            {
                var inverse = pose.AffineInverse();
                hasTarget = inverse.IsFinite();
                if (hasTarget)
                {
                    material.SetShaderParameter("exclusion_to_local", inverse);
                    if (runtime.FogExclusion is { } profile) runtime.FogProjection = new FogExclusionProjection(profile, inverse);
                }
            }
        }
        material.SetShaderParameter("has_exclusion", hasTarget);
    }
}
