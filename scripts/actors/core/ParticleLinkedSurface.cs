using Godot;
using System;
using System.Collections.Generic;

internal sealed class ParticleLinkedSurface
{
    internal const int MaximumTriangles = 30000;
    private const int MaximumMeshes = 64;
    internal sealed record Snapshot(Vector3[] Points, Vector3[] Normals, float[] Fractions, Vector3 Axis,
        float Low, float High, Transform3D Pose, MeshInstance3D[] Meshes, ActorUIVisual? Canvas, int Revision,
        Vector3 BoundsMin, Vector3 BoundsSize, ParticleDissolveField Field);
    private readonly record struct FieldKey(int Mode, uint Seed, float Scale, float Mix, bool Canvas,
        bool Reverse, string MaskPath, int Channel, bool Invert, ulong Stamp);
    private FieldKey? _fieldKey;
    private ParticleDissolveField? _field;
    private int _key, _revision;
    private Snapshot? _cached;
    private ActorRuntime? _actor;
    private readonly Dictionary<Mesh, Action> _subscriptions = new();
    private bool _dirty = true;

    internal void Clear()
    {
        foreach (var (mesh, callback) in _subscriptions)
            if (GodotObject.IsInstanceValid(mesh)) mesh.Changed -= callback;
        _subscriptions.Clear();
        _cached = null; _actor = null; _dirty = true; _field = null; _fieldKey = null;
    }

    internal static Transform3D CanvasPose(Node2D node)
    {
        Transform2D t = node.GlobalTransform;
        return new Transform3D(new Basis(new Vector3(t.X.X, t.X.Y, 0), new Vector3(t.Y.X, t.Y.Y, 0), Vector3.Back),
            new Vector3(t.Origin.X, t.Origin.Y, 0));
    }

    private static void Collect(Node node, List<MeshInstance3D> meshes)
    {
        if (meshes.Count >= MaximumMeshes || node.HasMeta("kiwi_particle_emitter_id") || node.GetMeta("kiwi_physics_excluded", false).AsBool()) return;
        if (node is MeshInstance3D mesh && mesh.Mesh != null && mesh.Visible && (mesh.Layers & 1) != 0) meshes.Add(mesh);
        foreach (Node child in node.GetChildren())
            if (child is not ActorRuntime) Collect(child, meshes);
    }

    private static bool CanRead(Mesh mesh)
    {
        if (mesh is not ArrayMesh array) return true;
        long count = 0;
        for (int surface = 0; surface < array.GetSurfaceCount(); surface++)
        {
            count += Math.Max(array.SurfaceGetArrayLen(surface), array.SurfaceGetArrayIndexLen(surface));
            if (count > MaximumTriangles * 3L) return false;
        }
        return true;
    }

    // Mix relative or normalized shape targets in mesh-local space before
    // skinning, using the same position semantics as Godot's native mixer.
    // Avoid a GPU bake/readback (which would also ignore one deformation).
    private static bool MixShapes(MeshInstance3D instance, ArrayMesh mesh, int surface,
        Vector3[] positions, float[] weights)
    {
        if (weights.Length == 0) return true;
        if ((long)positions.Length * weights.Length > 1_500_000) return false;
        var shapes = mesh.SurfaceGetBlendShapeArrays(surface);
        if (shapes.Count != weights.Length) return false;
        bool normalized = (int)mesh.BlendShapeMode == 0;
        Vector3[]? rest = normalized ? (Vector3[])positions.Clone() : null;
        for (int shape = 0; shape < weights.Length; shape++)
        {
            float weight = weights[shape];
            if (!float.IsFinite(weight)) return false;
            if (Math.Abs(weight) < 1e-8f) continue;
            var arrays = shapes[shape];
            if (arrays.Count != (int)Mesh.ArrayType.Max ||
                arrays[(int)Mesh.ArrayType.Vertex].VariantType != Variant.Type.PackedVector3Array) return false;
            var values = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            if (values.Length != positions.Length) return false;
            for (int n = 0; n < positions.Length; n++)
            {
                Vector3 delta = normalized ? values[n] - rest![n] : values[n];
                positions[n] += delta * weight;
                if (!positions[n].IsFinite()) return false;
            }
        }
        return true;
    }

    // Current evaluated skin pose, not a bind-pose mesh. Work is bounded before
    // reading expanded triangle arrays; unsupported malformed skin data fails closed.
    internal static Vector3[] Faces(MeshInstance3D instance)
    {
        if (instance.Mesh is not { } mesh || !CanRead(mesh)) return Array.Empty<Vector3>();
        int blendCount = instance.GetBlendShapeCount();
        if (blendCount > 64 || blendCount > 0 && mesh is not ArrayMesh) return Array.Empty<Vector3>();
        var blends = new float[blendCount];
        for (int index = 0; index < blendCount; index++) blends[index] = instance.GetBlendShapeValue(index);
        var skin = instance.Skin;
        if (skin == null && blendCount == 0) return mesh.GetFaces();
        Transform3D[] matrices = Array.Empty<Transform3D>();
        if (skin != null)
        {
            var skeleton = instance.GetNodeOrNull<Skeleton3D>(instance.Skeleton);
            if (skeleton == null || skin.GetBindCount() > 512 || skin.GetBindCount() <= 0) return Array.Empty<Vector3>();
            matrices = new Transform3D[skin.GetBindCount()];
            for (int bind = 0; bind < matrices.Length; bind++)
            {
                string name = skin.GetBindName(bind).ToString();
                int bone = name.Length > 0 ? skeleton.FindBone(name) : skin.GetBindBone(bind);
                if (bone < 0 || bone >= skeleton.GetBoneCount()) return Array.Empty<Vector3>();
                matrices[bind] = skeleton.GetBoneGlobalPose(bone) * skin.GetBindPose(bind);
            }
        }
        var faces = new List<Vector3>();
        for (int surface = 0; surface < mesh.GetSurfaceCount(); surface++)
        {
            if (mesh is ArrayMesh array && array.SurfaceGetPrimitiveType(surface) != Mesh.PrimitiveType.Triangles) continue;
            using var data = mesh.SurfaceGetArrays(surface);
            if (data.Count != (int)Mesh.ArrayType.Max) continue;
            var points = data[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            if (points.Length == 0) continue;
            if (blendCount > 0 && !MixShapes(instance, (ArrayMesh)mesh, surface, points, blends))
                return Array.Empty<Vector3>();
            if (skin != null && data[(int)Mesh.ArrayType.Bones].VariantType != Variant.Type.Nil &&
                data[(int)Mesh.ArrayType.Weights].VariantType != Variant.Type.Nil)
            {
                var bones = data[(int)Mesh.ArrayType.Bones].AsInt32Array();
                var weights = data[(int)Mesh.ArrayType.Weights].AsFloat32Array();
                int stride = bones.Length / points.Length;
                if (stride is not (4 or 8) || bones.Length != stride * points.Length || weights.Length != bones.Length)
                    return Array.Empty<Vector3>();
                for (int vertex = 0; vertex < points.Length; vertex++)
                {
                    Vector3 p = Vector3.Zero;
                    float total = 0;
                    for (int k = 0; k < stride; k++)
                    {
                        int slot = vertex * stride + k, bone = bones[slot];
                        float weight = weights[slot];
                        if (bone < 0 || bone >= matrices.Length || !float.IsFinite(weight) || weight <= 0) continue;
                        p += matrices[bone] * points[vertex] * weight;
                        total += weight;
                    }
                    if (total > 1e-6f) points[vertex] = p / total;
                }
            }
            var indices = data[(int)Mesh.ArrayType.Index].VariantType == Variant.Type.Nil ? Array.Empty<int>() :
                data[(int)Mesh.ArrayType.Index].AsInt32Array();
            int count = indices.Length == 0 ? points.Length : indices.Length;
            if (count % 3 != 0 || faces.Count + count > MaximumTriangles * 3) return Array.Empty<Vector3>();
            for (int i = 0; i < count; i++)
            {
                int index = indices.Length == 0 ? i : indices[i];
                if (index < 0 || index >= points.Length) return Array.Empty<Vector3>();
                faces.Add(points[index]);
            }
        }
        return faces.ToArray();
    }

    internal Snapshot? Read(ActorRuntime? actor, bool canvas, uint seed, int count, int axisIndex, bool reverse, double time, long modelRevision,
        int mode = 0, float noiseScale = 8, float noiseMix = .45f, string maskPath = "", int maskChannel = 0, bool maskInvert = false)
    {
        if (actor == null || !GodotObject.IsInstanceValid(actor) || !actor.active || !actor.IsInsideTree())
        { Clear(); return null; }
        if (_actor != actor) { Clear(); _actor = actor; }
        if (canvas != (actor is ActorUIRuntime)) return null;
        Vector3 axis = axisIndex == 0 ? Vector3.Right : axisIndex == 2 && !canvas ? Vector3.Back : Vector3.Up;
        if (reverse) axis = -axis;
        Transform3D pose = canvas ? CanvasPose(((ActorUIRuntime)actor).visual) : actor.GlobalTransform;
        if (!pose.IsFinite() || Math.Abs(pose.Basis.Determinant()) < 1e-8f) return null;
        var inverse = pose.AffineInverse();
        var meshes = new List<MeshInstance3D>();
        var hash = new HashCode();
        hash.Add(seed); hash.Add(count); hash.Add(axis); hash.Add(modelRevision);
        var fieldKey = new FieldKey(mode, seed, noiseScale, noiseMix, canvas, reverse, maskPath, maskChannel, maskInvert,
            mode is 3 or 4 ? ParticleDissolveField.MaskStamp(maskPath) : 0);
        if (_field == null || _fieldKey != fieldKey)
        {
            _field = ParticleDissolveField.Create(mode, seed, noiseScale, noiseMix, canvas, reverse, maskPath, maskChannel, maskInvert);
            _fieldKey = fieldKey;
            _dirty = true;
        }
        hash.Add(fieldKey);
        Vector2[] polygon = Array.Empty<Vector2>();
        ActorUIVisual? visual = null;
        if (actor is ActorUIRuntime ui)
        {
            visual = ui.visual;
            var size = visual.dimensions.Abs();
            if (!size.IsFinite() || size.X <= 0 || size.Y <= 0) return null;
            if (visual.texture is { } texture)
            {
                float fit = Math.Min(size.X / Math.Max(1, texture.GetWidth()), size.Y / Math.Max(1, texture.GetHeight()));
                Vector2 dimensions = texture.GetSize() * fit;
                Vector2 min = -dimensions * visual.TexturePivot;
                polygon = new[] { min, min + new Vector2(dimensions.X, 0), min + dimensions, min + new Vector2(0, dimensions.Y) };
            }
            else if (visual.shape is >= 0 and <= 4) polygon = UiActorOperations.ShapePolygon((int)visual.shape, size);
            else return null;
            foreach (var point in polygon) hash.Add(point);
        }
        else
        {
            Collect(actor is BasicActorRuntime { content: Node content } ? content : actor, meshes);
            var live = new HashSet<Mesh>();
            foreach (var instance in meshes)
            {
                Mesh resource = instance.Mesh!;
                live.Add(resource);
                if (!_subscriptions.ContainsKey(resource))
                {
                    Action changed = () => _dirty = true;
                    _subscriptions.Add(resource, changed); resource.Changed += changed;
                }
                hash.Add(instance.GetInstanceId()); hash.Add(resource.GetInstanceId());
                hash.Add(inverse * instance.GlobalTransform);
                if (instance.Skin != null || instance.GetBlendShapeCount() > 0)
                {
                    hash.Add(double.IsFinite(time) ? time : 0);
                    int blends = Math.Min(64, instance.GetBlendShapeCount());
                    for (int n = 0; n < blends; n++) hash.Add(instance.GetBlendShapeValue(n));
                    if (instance.Skin != null && instance.GetNodeOrNull<Skeleton3D>(instance.Skeleton) is { } skeleton)
                        for (int n = 0; n < Math.Min(512, skeleton.GetBoneCount()); n++) hash.Add(skeleton.GetBoneGlobalPose(n));
                }
            }
            foreach (var resource in new List<Mesh>(_subscriptions.Keys))
            {
                if (live.Contains(resource)) continue;
                if (GodotObject.IsInstanceValid(resource)) resource.Changed -= _subscriptions[resource];
                _subscriptions.Remove(resource);
            }
        }
        int key = hash.ToHashCode();
        if (!_dirty && _cached != null && key == _key) return _cached with { Pose = pose };
        _dirty = false; _key = key;
        var faces = new List<Vector3>();
        if (canvas)
        {
            int[] triangles = Geometry2D.TriangulatePolygon(polygon);
            foreach (int index in triangles) faces.Add(new Vector3(polygon[index].X, polygon[index].Y, 0));
        }
        else
        {
            foreach (var instance in meshes)
            {
                var data = Faces(instance);
                if (data.Length < 3) continue;
                if (data.Length > MaximumTriangles * 3 - faces.Count) { _cached = null; return null; }
                var transform = inverse * instance.GlobalTransform;
                foreach (var point in data) faces.Add(transform * point);
            }
        }
        if (faces.Count < 3) { _cached = null; return null; }
        float low = float.PositiveInfinity, high = float.NegativeInfinity;
        Vector3 minimum = Vector3.One * float.PositiveInfinity, maximum = Vector3.One * float.NegativeInfinity;
        foreach (var point in faces)
        {
            if (!point.IsFinite()) continue;
            float projection = point.Dot(axis);
            low = Math.Min(low, projection); high = Math.Max(high, projection);
            minimum = minimum.Min(point); maximum = maximum.Max(point);
        }
        if (!float.IsFinite(low) || !float.IsFinite(high)) { _cached = null; return null; }
        if (high - low < .0001f) { low -= .00005f; high += .00005f; }
        var sampled = ParticleMeshEmission.SurfaceSamples(faces.ToArray(), seed, sampleCount: count);
        if (sampled.Points.Length == 0) { _cached = null; return null; }
        var fractions = new float[sampled.Points.Length];
        Vector3 boundsSize = (maximum - minimum).Max(Vector3.One * .00001f);
        if (!minimum.IsFinite() || !boundsSize.IsFinite()) { _cached = null; return null; }
        var field = _field!;
        for (int i = 0; i < fractions.Length; i++)
            fractions[i] = field.Threshold(sampled.Points[i], axis, low, high, minimum, boundsSize);
        _cached = new Snapshot(sampled.Points, sampled.Normals, fractions, axis, low, high, pose, meshes.ToArray(), visual, ++_revision,
            minimum, boundsSize, field);
        return _cached;
    }
}
