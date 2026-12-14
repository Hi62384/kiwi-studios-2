using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

// Geometry-only CPU skin/morph snapshot. Never change the authored mesh.
internal static class FogDeformedMesh
{
    private sealed record Entry(ulong Source, long Revision, Transform3D[] Binds, float[] Shapes, Mesh Mesh);
    private static readonly Dictionary<ulong, Entry> Cache = new();

    internal static bool TryPrepare(MeshInstance3D instance, KiwiTimelinePhysics? controller, double time,
        Settings? sampled, out Mesh? result, out string error, out Transform3D? sampledRigPose)
    {
        result = instance.Mesh;
        error = "";
        sampledRigPose = null;
        if (result == null) { error = "Missing boundary mesh."; return false; }
        Mesh source = result;
        var skin = instance.Skin;
        int shapeCount = source is ArrayMesh arrayMesh ? arrayMesh.GetBlendShapeCount() : 0;
        if (skin == null && shapeCount == 0) return true;
        if (shapeCount > 128) { error = "Use at most 128 boundary blend shapes."; return false; }
        var weights = new float[shapeCount];
        using var authored = sampled?.GetValueOrDefault("model_shape_weights", new Settings()).AsGodotDictionary();
        using var defaults = instance.GetMeta("_kiwi_scene_shape_defaults", new Settings()).AsGodotDictionary();
        for (int i = 0; i < shapeCount; i++)
        {
            weights[i] = instance.GetBlendShapeValue(i);
            if (sampled != null)
            {
                string name = ((ArrayMesh)source).GetBlendShapeName(i).ToString();
                weights[i] = authored != null ? authored.GetValueOrDefault(name, defaults.GetValueOrDefault(name, 0f)).AsSingle() : 0f;
            }
            if (!float.IsFinite(weights[i])) { error = "Non-finite boundary morph weight."; return false; }
        }
        var binds = Array.Empty<Transform3D>();
        if (skin != null)
        {
            var skeleton = instance.GetNodeOrNull<Skeleton3D>(instance.Skeleton);
            if (skeleton == null || !skeleton.IsInsideTree() || skin.GetBindCount() is < 1 or > 4096)
            { error = "The fog boundary needs a valid skeleton (up to 4096 binds)."; return false; }
            string rigId = "";
            Transform3D rigInverse = Transform3D.Identity;
            if (controller != null)
            {
                for (Node? node = skeleton; node != null; node = node.GetParent())
                    if (node is ActorSkeletonRigRuntime rig && rig.skeleton == skeleton)
                    { rigId = rig.Get("actor").As<ActorData>()?.id ?? ""; break; }
                if (rigId.Length == 0)
                { error = "Simulated mesh boundaries need a timeline-linked skeleton; use collision proxies for standalone imported animation."; return false; }
                var rigPose = controller.animated_world(rigId, time, true);
                if (!RigBindingGeometry.ValidTransform(rigPose))
                { error = "Invalid sampled skeleton transform."; return false; }
                rigInverse = rigPose.AffineInverse();
                if (sampled?.GetValueOrDefault("model_skin_in_rig_space", false).AsBool() == true)
                    sampledRigPose = rigPose;
            }
            binds = new Transform3D[skin.GetBindCount()];
            var bonePoses = new Dictionary<int, Transform3D>();
            for (int i = 0; i < binds.Length; i++)
            {
                int bone = skin.GetBindBone(i);
                if (bone < 0) bone = skeleton.FindBone(skin.GetBindName(i).ToString());
                if (bone < 0 || bone >= skeleton.GetBoneCount())
                { error = "A fog boundary skin bind has no matching bone."; return false; }
                if (!bonePoses.TryGetValue(bone, out var bonePose))
                {
                    bonePose = controller == null ? skeleton.GetBoneGlobalPose(bone) :
                        rigInverse * controller.bone_world(rigId, skeleton.GetBoneName(bone).ToString(), time);
                    bonePoses[bone] = bonePose;
                }
                binds[i] = bonePose * skin.GetBindPose(i);
                if (!binds[i].IsFinite()) { error = "Invalid fog boundary bone transform."; return false; }
            }
        }
        return TryPrepareGeometry(source, instance.GetInstanceId(), weights, binds, out result, out error);
    }

    // Standalone native meshes do not require a live scene node to evaluate
    // their historical morph pose. In particular, a seek may replay an
    // earlier active obstacle while its visual clip is currently inactive.
    internal static bool TryPrepareStandalone(Mesh source, Settings sampled, out Mesh? result, out string error)
    {
        result = source;
        error = "";
        if (source is not ArrayMesh mesh || mesh.GetBlendShapeCount() == 0) return true;
        int count = mesh.GetBlendShapeCount();
        if (count > 128) { error = "Use at most 128 boundary blend shapes."; return false; }
        using var authored = sampled.GetValueOrDefault("model_shape_weights", new Settings()).AsGodotDictionary();
        var weights = new float[count];
        for (int i = 0; i < count; i++)
        {
            weights[i] = authored.GetValueOrDefault(mesh.GetBlendShapeName(i).ToString(), 0f).AsSingle();
            if (!float.IsFinite(weights[i])) { error = "Non-finite boundary morph weight."; return false; }
        }
        return TryPrepareGeometry(source, source.GetInstanceId(), weights, Array.Empty<Transform3D>(), out result, out error);
    }

    private static bool TryPrepareGeometry(Mesh source, ulong identity, float[] weights, Transform3D[] binds,
        out Mesh? result, out string error)
    {
        result = source;
        error = "";
        int shapeCount = weights.Length;
        ulong sourceId = source.GetInstanceId();
        var revision = FogMesh.revisions.GetValue(source, mesh =>
        {
            var tracker = new FogMesh.MeshRevision();
            mesh.Changed += tracker.Changed;
            return tracker;
        }).Value;
        if (Cache.TryGetValue(identity, out var cached) && cached.Source == sourceId && cached.Revision == revision &&
            cached.Binds.SequenceEqual(binds) && cached.Shapes.SequenceEqual(weights) && GodotObject.IsInstanceValid(cached.Mesh))
        { result = cached.Mesh; return true; }

        var posed = new ArrayMesh();
        int vertices = 0, triangles = 0;
        for (int surface = 0; surface < source.GetSurfaceCount(); surface++)
        {
            using var arrays = source.SurfaceGetArrays(surface);
            if (RigBindingGeometry.SurfacePrimitive(source, surface) != Mesh.PrimitiveType.Triangles ||
                arrays.Count < (int)Mesh.ArrayType.Max)
            { error = "Deforming fog boundaries require triangle surfaces."; posed.Dispose(); return false; }
            var points = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            int[] indices = arrays[(int)Mesh.ArrayType.Index].VariantType == Variant.Type.Nil ?
                Array.Empty<int>() : arrays[(int)Mesh.ArrayType.Index].AsInt32Array();
            int count = indices.Length == 0 ? points.Length : indices.Length;
            vertices += points.Length; triangles += count / 3;
            if (points.Length == 0 || count % 3 != 0 || vertices > 30000 || triangles > 10000 ||
                indices.Any(index => (uint)index >= (uint)points.Length))
            { error = "Use a closed boundary with at most 30,000 vertices and 10,000 triangles."; posed.Dispose(); return false; }
            if (shapeCount > 0)
            {
                points = RigBindingGeometry.BlendPoints(source, surface, weights);
                if (points.Length == 0) { error = "Invalid boundary blend shapes."; posed.Dispose(); return false; }
            }
            if (binds.Length > 0)
            {
                var bones = arrays[(int)Mesh.ArrayType.Bones].AsInt32Array();
                var influences = arrays[(int)Mesh.ArrayType.Weights].AsFloat32Array();
                if (bones.Length != influences.Length || bones.Length % points.Length != 0 ||
                    bones.Length / points.Length is not (4 or 8))
                { error = "Boundary skin must have four or eight weights per vertex."; posed.Dispose(); return false; }
                int stride = bones.Length / points.Length;
                for (int vertex = 0; vertex < points.Length; vertex++)
                {
                    Vector3 p = Vector3.Zero;
                    for (int slot = 0; slot < stride; slot++)
                    {
                        int index = vertex * stride + slot;
                        float w = influences[index];
                        if (w == 0) continue;
                        int b = bones[index];
                        if (!float.IsFinite(w) || w < 0 || (uint)b >= (uint)binds.Length)
                        { error = "Invalid boundary skin weights."; posed.Dispose(); return false; }
                        p += (binds[b] * points[vertex]) * w;
                    }
                    points[vertex] = p;
                }
            }
            if (points.Any(p => !p.IsFinite()))
            { error = "The deformed boundary contains invalid vertices."; posed.Dispose(); return false; }
            using var geometry = new Godot.Collections.Array();
            geometry.Resize((int)Mesh.ArrayType.Max);
            geometry[(int)Mesh.ArrayType.Vertex] = points;
            if (indices.Length > 0) geometry[(int)Mesh.ArrayType.Index] = indices;
            posed.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, geometry);
        }
        if (posed.GetSurfaceCount() == 0) { error = "Empty deforming boundary."; posed.Dispose(); return false; }
        if (!Cache.ContainsKey(identity) && Cache.Count >= 16) Cache.Remove(Cache.Keys.First());
        Cache[identity] = new Entry(sourceId, revision, binds, weights, posed);
        result = posed;
        return true;
    }
}
