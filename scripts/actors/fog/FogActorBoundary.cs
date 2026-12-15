using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

public partial class FogActorOperations
{
    internal static Settings PrepareActorBoundary(ActorRuntime? target, Transform3D? actorPose = null, KiwiTimelinePhysics? controller = null, double time = 0, bool motionOnly = false)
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
        if (meshes.Count > 16) return Error("Fog boundaries support at most 16 mesh components.");
        if (motionOnly && meshes.Count != 1) return Error("Surface correspondence requires one deforming mesh.");
        using var sampled = controller != null && target.Get("actor").As<ActorData>() is ActorData data
            ? ActorAnimation.sampled_values(data, controller._local(data, time)) : null;
        var snapshots = new Dictionary<MeshInstance3D, (Mesh Mesh, Transform3D? RigPose)>();
        foreach (var item in meshes)
        {
            if (!FogDeformedMesh.TryPrepare(item, controller, time, sampled, out var snapshot, out string snapshotError, out var rigPose) || snapshot == null)
                return Error(snapshotError);
            snapshots[item] = (snapshot, rigPose);
        }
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
                if (actorPose.HasValue && snapshots[item].RigPose is Transform3D sampledRig)
                    local = actorPose.Value.AffineInverse() * sampledRig;
                parts.Add((snapshots[item].Mesh, local));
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
        if (actorPose.HasValue && snapshots[mesh].RigPose is Transform3D sampledRigPose) pose = sampledRigPose;
        var posedMesh = snapshots[mesh].Mesh;
        return PrepareSingleBoundary(posedMesh, pose, posedMesh != mesh.Mesh ? mesh.Mesh : null, motionOnly);
    }

    internal static Settings PrepareHistoricalActorBoundary(KiwiTimelinePhysics controller, string actorId, double time)
    {
        if (controller._model is not ActorTimeline model || model.actor_for_id(actorId) is not ActorData actor)
            return new Settings { ["error"] = "The boundary mesh actor is missing." };
        return PrepareHistoricalActorBoundary(actor, controller._runtime(actorId),
            controller.animated_world(actorId, time, true), controller, time);
    }

    internal static Settings PrepareHistoricalActorBoundary(ActorData actor, ActorRuntime? runtime,
        Transform3D pose, KiwiTimelinePhysics controller, double time, bool motionOnly = false)
    {
        // For a native mesh asset, use the authored source and the exact
        // clip-local animation sample, not the mesh of the display runtime.
        // Rigged/model-document and imported scene actors still use their
        // component hierarchy and historical bone transforms below.
        if (actor.type_id.ToString() == "basic_mesh")
        {
            using var sampled = ActorAnimation.sampled_values(actor, controller._local(actor, time));
            string Reference(string key)
            {
                var value = sampled.GetValueOrDefault(key, default(Variant));
                return value.VariantType is Variant.Type.String or Variant.Type.StringName ? value.AsString() : "";
            }
            if (Reference("model_component_id").Length == 0 && Reference("model_skeleton_actor").Length == 0)
            {
                // Do not filter ResourceLoader.Exists by "Mesh": native files
                // are often declared as ArrayMesh/PrimitiveMesh, or identified
                // by the custom resource loader. Share the model source cache
                // so edited files invalidate the historical pose as well.
                var raw = sampled.GetValueOrDefault("mesh_path", default(Variant));
                Mesh? source = raw.VariantType == Variant.Type.Object ? raw.AsGodotObject() as Mesh : null;
                string path = raw.VariantType is Variant.Type.String or Variant.Type.StringName ? raw.AsString() : "";
                if (source == null && path.Length > 0)
                    source = KiwiModelSourceLink.load_resource(path) as Mesh;
                if (source != null)
                {
                    if (!FogDeformedMesh.TryPrepareStandalone(source, sampled, out var snapshot, out string error) ||
                        snapshot == null) return new Settings { ["error"] = error };
                    return PrepareSingleBoundary(snapshot, pose, snapshot != source ? source : null, motionOnly);
                }
                using var fallback = PrepareActorBoundary(runtime, pose, controller, time, motionOnly);
                string fallbackError = fallback.GetValueOrDefault("error", "").AsString();
                if (fallbackError.Length == 0) return fallback.Duplicate();
                return new Settings { ["error"] = $"Cannot resolve standalone mesh source ({raw.VariantType}, '{path}', exists={path.Length > 0 && ResourceLoader.Exists(path)}): {fallbackError}" };
            }
        }
        return PrepareActorBoundary(runtime, pose, controller, time, motionOnly);
    }

    private static Settings PrepareSingleBoundary(Mesh mesh, Transform3D pose, Mesh? motionSource = null,
        bool motionOnly = false)
    {
        Settings Error(string message) => new() { ["error"] = message };
        if (!UsableBoundaryTransform(pose)) return Error("The boundary mesh actor has an invalid transform.");
        bool deforming = motionSource != null && mesh is ArrayMesh;
        Settings Motion(Settings result)
        {
            if (deforming)
            {
                result["motion_mesh"] = mesh;
                result["motion_pose"] = pose;
                result["motion_source"] = unchecked((long)motionSource!.GetInstanceId());
            }
            return result;
        }
        // Previous fixed-step geometry is reconstructed without revoxelizing
        // it or retaining vertex buffers in serialized simulation history.
        if (motionOnly)
            return deforming ? Motion(new Settings { ["error"] = "" }) :
                Error("No deforming mesh correspondence is available.");
        using var prepared = FogMesh.prepare_mesh(mesh);
        string error = prepared.GetValueOrDefault("error", "").AsString();
        var texture = prepared.GetValueOrDefault("texture", default).AsGodotObject() as Texture3D;
        if (error.Length > 0 || texture == null)
            return Error(error.Length > 0 ? error : "The selected boundary mesh could not be prepared.");
        var bounds = prepared["bounds"].AsAabb();
        if (!bounds.Position.IsFinite() || !bounds.Size.IsFinite() || bounds.Size.X <= 0 || bounds.Size.Y <= 0 || bounds.Size.Z <= 0)
            return Error("The selected boundary mesh has invalid bounds.");
        var toUnit = new Transform3D(Basis.FromScale(Vector3.One / bounds.Size), -bounds.Position / bounds.Size) * pose.AffineInverse();
        if (!toUnit.IsFinite()) return Error("The boundary mesh actor has an invalid transform.");
        return Motion(new Settings { ["error"] = "", ["texture"] = texture, ["world_to_unit"] = toUnit, ["slices"] = prepared["slices"] });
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
