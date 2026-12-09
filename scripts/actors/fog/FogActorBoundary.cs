using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

public partial class FogActorOperations
{
    internal static Settings PrepareActorBoundary(ActorRuntime? target, Transform3D? actorPose = null)
    {
        Settings Error(string message) => new() { ["error"] = message };
        if (target == null || !GodotObject.IsInstanceValid(target)) return Error("The boundary mesh actor is missing.");
        Node root = target is BasicActorRuntime basic && basic.content != null ? basic.content : target;
        var meshes = new List<MeshInstance3D>();
        void Collect(Node node)
        {
            if (node is MeshInstance3D instance && instance.Mesh != null) meshes.Add(instance);
            foreach (var child in node.GetChildren()) if (child is not ActorRuntime) Collect(child);
        }
        Collect(root);
        if (meshes.Count == 0) return Error("Select an actor containing closed meshes for the fog boundary.");
        if (meshes.Count > 1)
        {
            var current = target.supports_remote_transform() ? target.remote_transform() : target.GlobalTransform;
            if (!UsableBoundaryTransform(current)) return Error("The boundary mesh actor has an invalid transform.");
            var parts = new List<(Mesh Mesh, Transform3D Local)>();
            foreach (var item in meshes)
            {
                // When the content root is the actor transform, local node
                // transforms remain stable while the actor moves in the scene.
                var local = Transform3D.Identity;
                Node? node = item;
                while (node != null && node != root)
                {
                    if (node is Node3D spatial) local = spatial.Transform * local;
                    node = node.GetParent();
                }
                if (node == null || root is not Node3D ||
                    !(target is BasicActorRuntime basicRoot && basicRoot.content == root))
                    local = current.AffineInverse() * item.GlobalTransform;
                parts.Add((item.Mesh!, local));
            }
            using var combined = FogCompositeBoundary.Prepare(parts);
            string combinedError = combined.GetValueOrDefault("error", "").AsString();
            if (combinedError.Length > 0) return Error(combinedError);
            var combinedBounds = combined["bounds"].AsAabb();
            var combinedPose = actorPose ?? current;
            if (!UsableBoundaryTransform(combinedPose)) return Error("The boundary mesh actor has an invalid transform.");
            var combinedToUnit = new Transform3D(Basis.FromScale(Vector3.One / combinedBounds.Size), -combinedBounds.Position / combinedBounds.Size) * combinedPose.AffineInverse();
            return new Settings { ["error"] = "", ["texture"] = combined["texture"], ["world_to_unit"] = combinedToUnit, ["slices"] = combined["slices"] };
        }
        var mesh = meshes[0];
        var pose = mesh.GlobalTransform;
        if (actorPose.HasValue)
        {
            var current = target.supports_remote_transform() ? target.remote_transform() : target.GlobalTransform;
            if (!UsableBoundaryTransform(current)) return Error("The boundary mesh actor has an invalid transform.");
            pose = actorPose.Value * current.AffineInverse() * pose;
        }
        if (!UsableBoundaryTransform(pose)) return Error("The boundary mesh actor has an invalid transform.");
        using var prepared = FogMesh.prepare_mesh(mesh.Mesh!);
        string error = prepared.GetValueOrDefault("error", "").AsString();
        var texture = prepared.GetValueOrDefault("texture", default).AsGodotObject() as Texture3D;
        if (error.Length > 0 || texture == null)
            return Error(error.Length > 0 ? error : "The selected boundary mesh could not be prepared.");
        var bounds = prepared["bounds"].AsAabb();
        if (!bounds.Position.IsFinite() || !bounds.Size.IsFinite() || bounds.Size.X <= 0 || bounds.Size.Y <= 0 || bounds.Size.Z <= 0)
            return Error("The selected boundary mesh has invalid bounds.");
        var toUnit = new Transform3D(Basis.FromScale(Vector3.One / bounds.Size), -bounds.Position / bounds.Size) * pose.AffineInverse();
        if (!toUnit.IsFinite()) return Error("The boundary mesh actor has an invalid transform.");
        return new Settings { ["error"] = "", ["texture"] = texture, ["world_to_unit"] = toUnit, ["slices"] = prepared["slices"] };
    }

    private static bool UsableBoundaryTransform(Transform3D pose)
    {
        var basis = pose.Basis;
        double scale = (double)basis.X.Length() * basis.Y.Length() * basis.Z.Length();
        double determinant = basis.Determinant();
        return pose.IsFinite() && double.IsFinite(scale) && scale > 0 &&
            double.IsFinite(determinant) && Math.Abs(determinant) > scale * 1e-7;
    }

    // Editor and scene playback use the live source transform; simulation can
    // pass the independently evaluated pose at its own fixed-step time.
    public static void UpdateActorBoundary(BasicActorRuntime runtime, ActorRuntime? target)
    {
        if (runtime.content is not FogVolume fog || fog.Material is not ShaderMaterial material) return;
        bool builtIn = ReferenceEquals(material, fog.GetMeta("kiwi_fog_material", default(Variant)).AsGodotObject());
        string actorId = fog.GetMeta("kiwi_boundary_actor", "").AsString();
        if (!builtIn && actorId.Length == 0) return;
        bool customBoundary = !builtIn;
        var uniforms = customBoundary ? material.Shader?.GetShaderUniformList() : null;
        var available = new HashSet<string>(StringComparer.Ordinal);
        if (uniforms != null)
            foreach (var raw in uniforms)
            {
                using var uniform = raw.AsGodotDictionary();
                available.Add(uniform.GetValueOrDefault("name", "").AsString());
            }
        var actor = runtime.Get("actor").As<Resource>();
        using var fogOperations = new FogActorOperations();
        var materialData = customBoundary
            ? fogOperations.resolve(actor.Get("values").AsGodotDictionary().GetValueOrDefault("material", default(Variant)))
            : null;
        using var materialValues = materialData?.Get("values").AsGodotDictionary();
        using var explicitValues = materialValues?.GetValueOrDefault("uniforms", new Settings()).AsGodotDictionary() ?? new Settings();
        bool Automatic(string name) => builtIn || available.Contains(name) && !explicitValues.ContainsKey(new StringName(name));
        void Set(string name, Variant value) { if (Automatic(name)) material.SetShaderParameter(name, value); }
        void HasBoundary(bool value)
        {
            if (builtIn) material.SetShaderParameter("has_boundary", value);
            else Set("kiwi_fog_has_boundary", value);
        }
        if (customBoundary && !available.Contains("kiwi_fog_boundary")) return;
        if (target == null || target == runtime || !target.active)
        {
            HasBoundary(false);
            if (fog.HasMeta("kiwi_actor_boundary_slices")) fog.RemoveMeta("kiwi_actor_boundary_slices");
            fog.SetMeta("fog_boundary_error", "The boundary mesh actor is missing or inactive at this time.");
            return;
        }
        using var prepared = PrepareActorBoundary(target);
        string error = prepared.GetValueOrDefault("error", "").AsString();
        if (error.Length > 0)
        {
            HasBoundary(false);
            if (fog.HasMeta("kiwi_actor_boundary_slices")) fog.RemoveMeta("kiwi_actor_boundary_slices");
            fog.SetMeta("fog_boundary_error", error);
            return;
        }
        fog.SetMeta("kiwi_actor_boundary_slices", prepared["slices"]);
        if (builtIn)
        {
            material.SetShaderParameter("boundary_world_to_unit", prepared["world_to_unit"]);
            material.SetShaderParameter("boundary_map", prepared["texture"]);
        }
        else
        {
            Set("kiwi_fog_boundary_world_to_unit", prepared["world_to_unit"]);
            Set("kiwi_fog_boundary", prepared["texture"]);
        }
        HasBoundary(true);
    }
}
