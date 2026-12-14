using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

internal static class ModelRetopologyFit
{
    internal const string Enabled = "retopology_live_fit";
    internal const string Reference = "retopology_reference";
    internal const string Distance = "retopology_fit_distance";
    internal const string Offset = "retopology_fit_offset";
    internal const string Strength = "retopology_fit_strength";
    internal const string Direction = "retopology_fit_direction";
    internal const string Angle = "retopology_fit_angle";

    private static Settings Parameters(Resource component) => component.Get("parameters").AsGodotDictionary();
    internal static bool Active(Resource component)
    {
        using var settings = Parameters(component);
        return settings.GetValueOrDefault(Enabled, false).AsBool();
    }

    internal static Resource? FindReference(Resource component, Dictionary<string, Resource> lookup)
    {
        using var settings = Parameters(component);
        string id = settings.GetValueOrDefault(Reference, "").AsString();
        return lookup.TryGetValue(id, out var reference) && reference != component &&
            CanReference(reference, lookup) ? reference : null;
    }

    internal static KiwiModelComponent? NativeReferenceRig(Resource reference, Dictionary<string, Resource> lookup)
    {
        if (reference is not KiwiModelComponent item || item.binding is not { } binding ||
            binding.source_mesh is not ArrayMesh ||
            !lookup.TryGetValue(item.skeleton_id, out var candidate) || candidate == reference ||
            candidate is not KiwiModelComponent rig || !rig.is_skeleton) return null;
        return rig;
    }

    internal static bool CanReference(Resource reference, Dictionary<string, Resource> lookup) =>
        reference.Get("mesh").As<Resource>() != null &&
        (reference.Get("skin_mesh").As<Mesh>() == null && reference.Get("binding").As<Resource>() == null ||
         NativeReferenceRig(reference, lookup) != null);

    // A static imported mesh with authored morphs is rendered from its
    // original ArrayMesh only while that source still matches its topology.
    // Modifier-driven references use the existing evaluated topology path.
    internal static ArrayMesh? UnboundShapeSource(Resource reference)
    {
        if (reference is not KiwiModelComponent { binding: null, skin_mesh: null,
                geometry_source: ArrayMesh source, mesh: { } mesh } item ||
            source.GetBlendShapeCount() == 0 || Active(item)) return null;
        foreach (var modifier in item.modifiers)
            if (modifier.GetValueOrDefault("enabled", true).AsBool()) return null;
        using var signature = new Godot.Collections.Array
        {
            mesh.vertices, mesh.faces, mesh.uv, mesh.materials, mesh.corner_colors
        };
        if (item.geometry_source_hash != GD.Hash(signature)) return null;
        for (int i = 0; i < source.GetBlendShapeCount(); i++)
            if (ModelBlendShapeValues.Read(item, source.GetBlendShapeName(i).ToString()) != 0) return source;
        return null;
    }

    // Evaluate the authored native armature and stored shape defaults, without
    // requiring a viewport skeleton or changing either source document.
    internal static KiwiModelMesh? PosedReference(Resource reference, Dictionary<string, Resource> lookup,
        out Transform3D world, out string error)
    {
        world = Transform3D.Identity;
        error = "The live-fit reference has no valid authored shape source or native armature.";
        if (reference is not KiwiModelComponent item) return null;
        var binding = item.binding;
        var rig = NativeReferenceRig(reference, lookup);
        var source = binding == null ? UnboundShapeSource(reference) : binding.source_mesh as ArrayMesh;
        if (source == null || binding != null && rig == null) return null;
        world = ModelDocumentOperations.WorldTransform(lookup, rig ?? reference);
        if (!RigBindingGeometry.ValidTransform(world))
        {
            error = "The live-fit reference transform is invalid."; return null;
        }
        // Check the source budget before expanding native arrays or validating
        // weights. This bounds transient CPU geometry and blend-shape work.
        long vertices = 0, triangles = 0;
        int surfaces = source.GetSurfaceCount();
        if (surfaces is < 1 or > 64 || rig != null && (rig.bones.Count is < 1 or > 1024) || source.GetBlendShapeCount() > 64)
        {
            error = "The posed live-fit reference exceeds the surface, bone or shape budget."; return null;
        }
        for (int s = 0; s < surfaces; s++)
        {
            int count = source.SurfaceGetArrayLen(s), indexCount = source.SurfaceGetArrayIndexLen(s);
            int corners = indexCount > 0 ? indexCount : count;
            if (source.SurfaceGetPrimitiveType(s) != Mesh.PrimitiveType.Triangles ||
                count < 3 || corners < 3 || corners % 3 != 0)
            {
                error = "The posed live-fit reference needs valid triangle surfaces."; return null;
            }
            vertices += count; triangles += corners / 3;
            if (vertices > 50000 || triangles > 25000)
            {
                error = "The posed live-fit reference exceeds the 50,000-vertex or 25,000-face limit."; return null;
            }
        }
        bool rigid = binding != null && binding.rigid_bone_id.Length > 0;
        if (binding != null && rig != null)
        {
            string[] errors = binding.validate(rig);
            if (errors.Length > 0) { error = "Invalid live-fit binding: " + errors[0]; return null; }
            using var bones = rig.Get("bones").AsGodotArray();
            var poses = KiwiRigMath.globals(bones, true);
            foreach (var pose in poses)
                if (!RigBindingGeometry.ValidTransform(pose))
                { error = "The live-fit reference contains an invalid bone pose."; return null; }

            if (rigid)
            {
                int boneIndex = -1;
                for (int i = 0; i < bones.Count; i++)
                    if (bones[i].AsGodotDictionary().GetValueOrDefault("id", "").AsString() == binding.rigid_bone_id)
                    { boneIndex = i; break; }
                if (boneIndex < 0 || !RigBindingGeometry.ValidTransform(binding.attachment_offset))
                { error = "The rigid live-fit attachment is invalid."; return null; }
                // The viewport's rigid mesh is in attachment-local space,
                // unlike a soft binding whose output vertices are in rig space.
                world *= poses[boneIndex] * binding.attachment_offset;
                if (!RigBindingGeometry.ValidTransform(world))
                { error = "The rigid live-fit transform is invalid."; return null; }
            }
        }

        var weights = new float[source.GetBlendShapeCount()];
        for (int i = 0; i < weights.Length; i++)
            weights[i] = (float)ModelBlendShapeValues.Read(reference, source.GetBlendShapeName(i).ToString());
        var points = new List<Vector3>((int)vertices);
        var faces = new List<int[]>((int)triangles);
        var uv = new List<Vector2[]>((int)triangles);
        using var geometry = new RigBindingGeometry();
        for (int s = 0; s < surfaces; s++)
        {
            using var arrays = source.SurfaceGetArrays(s);
            var indices = arrays[(int)Mesh.ArrayType.Index].VariantType == Variant.Type.Nil
                ? Array.Empty<int>() : arrays[(int)Mesh.ArrayType.Index].AsInt32Array();
            var deformed = binding == null || rigid
                ? RigBindingGeometry.BlendPoints(source, s, weights)
                : geometry.deformed_points(binding, rig!, s, null, weights);
            if (deformed.Length != source.SurfaceGetArrayLen(s))
            { error = "Cannot evaluate the posed reference vertices."; return null; }
            foreach (var point in deformed)
                if (!point.IsFinite()) { error = "The posed reference contains nonfinite vertices."; return null; }
            int start = points.Count;
            points.AddRange(deformed);
            int count = indices.Length > 0 ? indices.Length : deformed.Length;
            for (int i = 0; i < count; i += 3)
            {
                int a = indices.Length > 0 ? indices[i] : i;
                int b = indices.Length > 0 ? indices[i+1] : i+1;
                int c = indices.Length > 0 ? indices[i+2] : i+2;
                if ((uint)a >= (uint)deformed.Length || (uint)b >= (uint)deformed.Length ||
                    (uint)c >= (uint)deformed.Length)
                { error = "The posed reference contains invalid triangle indices."; return null; }
                var edgeA = deformed[b] - deformed[a];
                var edgeB = deformed[c] - deformed[a];
                if (a == b || b == c || c == a || edgeA.Cross(edgeB).LengthSquared() == 0) continue;
                faces.Add(new[] { start+a, start+b, start+c });
                uv.Add(new[] { Vector2.Zero, Vector2.Right, Vector2.Down });
            }
        }
        if (faces.Count == 0) { error = "The posed reference has no usable triangles."; return null; }
        var mesh = new KiwiModelMesh { vertices = points.ToArray(), materials = new int[faces.Count] };
        foreach (var face in faces) mesh.faces.Add(face);
        foreach (var corners in uv) mesh.uv.Add(corners);
        error = "";
        return mesh;
    }

    internal static string Apply(Resource component, Dictionary<string, Resource> lookup, KiwiModelMesh mesh,
        Resource reference, KiwiModelMesh source, Transform3D? referenceWorld = null)
    {
        if(mesh.vertices.Length is <1 or >4096||mesh.faces.Count>8192)
            return "Live retopology fit requires 1–4,096 vertices and at most 8,192 faces. Simplify the fitted mesh.";
        using var settings = Parameters(component);
        if(source.vertices.Length>50000||source.faces.Count>25000)
            return "The live-fit reference exceeds the 50,000-vertex or 25,000-face limit.";
        float range = settings.GetValueOrDefault(Distance, .25f).AsSingle();
        float offset = settings.GetValueOrDefault(Offset, 0f).AsSingle();
        float strength=settings.GetValueOrDefault(Strength,1f).AsSingle();
        int direction=Mathf.Clamp(settings.GetValueOrDefault(Direction,0).AsInt32(),0,3);
        float maxAngle=settings.GetValueOrDefault(Angle,90f).AsSingle();
        if(!float.IsFinite(range)||range<=0||!float.IsFinite(offset)||!float.IsFinite(strength)||!float.IsFinite(maxAngle))
            return "Live retopology fit has invalid distance, offset, strength or angle settings.";
        strength=Mathf.Clamp(strength,0,1);if(strength<=0)return "";
        maxAngle=Mathf.Clamp(maxAngle,0,90);float minimumAlignment=Mathf.Cos(Mathf.DegToRad(maxAngle));
        var ownerPose = ModelDocumentOperations.WorldTransform(lookup, component);
        var referencePose = referenceWorld ?? ModelDocumentOperations.WorldTransform(lookup, reference);
        static bool Invertible(Basis basis)
        {
            if (!basis.IsFinite()) return false;
            // Judge singularity relative to the size of the axes. A fixed
            // determinant cutoff rejects perfectly valid small-scale meshes.
            double x = basis.X.Length(), y = basis.Y.Length(), z = basis.Z.Length();
            double scale = x * y * z, determinant = basis.Determinant();
            return double.IsFinite(scale) && double.IsFinite(determinant) && scale > 0 &&
                System.Math.Abs(determinant) > scale * 1e-7;
        }
        if (!ownerPose.IsFinite() || !referencePose.IsFinite() ||
            !Invertible(ownerPose.Basis) || !Invertible(referencePose.Basis))return "Live retopology fit requires invertible component and reference transforms.";
        ModelNearestSurface? nearest = null;
        if (direction == 3)
        {
            nearest = ModelNearestSurface.Create(source, referencePose, ownerPose.Origin, out string error);
            if (nearest == null) return error;
        }
        using var render = direction == 3 ? null : source.render_mesh();
        using var tree = render?.GenerateTriangleMesh();
        if(direction != 3 && tree==null)return "The live retopology reference has no usable triangle surface.";
        var ownerInverse = ownerPose.AffineInverse();
        var referenceInverse = referencePose.AffineInverse();
        var normals = new Vector3[mesh.vertices.Length];
        for (int face = 0; face < mesh.faces.Count; face++)
        {
            var corners=mesh.faces[face];
            foreach (var index in corners)
                if((uint)index>=(uint)normals.Length)return "The fitted mesh contains an invalid face index.";
            var normal = mesh.normal(face);
            if(!normal.IsFinite()||normal.IsZeroApprox()||corners.Length<3)continue;
            // Corner-angle weighting prevents a densely triangulated patch from
            // dominating the projection direction of an adjacent larger face.
            for(int corner=0;corner<corners.Length;corner++)
            {
                int vertex=corners[corner];var center=mesh.vertices[vertex];
                var previousEdge=mesh.vertices[corners[(corner+corners.Length-1)%corners.Length]]-center;
                var next=mesh.vertices[corners[(corner+1)%corners.Length]]-center;
                if(!previousEdge.IsFinite()||!next.IsFinite()||previousEdge.IsZeroApprox()||next.IsZeroApprox())continue;
                var cross=previousEdge.Cross(next);
                float angle=Mathf.Atan2(cross.Length(),previousEdge.Dot(next));
                // Mesh normals use the opposite winding to the conventional
                // previous/next cross product; a negative dot marks a reflex corner.
                if(cross.Dot(normal)<0)angle=Mathf.Tau-angle;
                if(float.IsFinite(angle))normals[vertex]+=normal*angle;
            }
        }
        var points = (Vector3[])mesh.vertices.Clone();
        var previousFaceNormals = mesh.corner_normals.Count > 0
            ? ModelCornerNormalDeformation.CaptureFaceNormals(mesh, points) : Array.Empty<Vector3>();
        for (int index = 0; index < points.Length; index++)
        {
            var normal = (ownerInverse.Basis.Transposed() * normals[index]).Normalized();
            if (!points[index].IsFinite()) continue;
            if (nearest != null)
            {
                float alignment = maxAngle >= 89.999f ? 0 : minimumAlignment;
                if (!nearest.Find(ownerPose.Basis * points[index],normal,range,alignment,out var closest)) continue;
                var surface = closest.Normal;
                if (normal.IsFinite() && surface.Dot(normal) < 0) surface = -surface;
                var local = ownerInverse.Basis * (closest.Position + surface * offset);
                if (local.IsFinite()) points[index] = points[index].Lerp(local,strength);
                continue;
            }
            if (!normal.IsFinite() || normal.IsZeroApprox()) continue;
            var world = ownerPose * points[index];
            var center = referenceInverse * world;
            var delta = referenceInverse.Basis * (normal * range);
            if(!center.IsFinite()||!delta.IsFinite())continue;
            bool Accept(Godot.Collections.Dictionary? candidate)
            {
                if(candidate==null||candidate.Count==0)return false;
                if(maxAngle>=89.999f)return true;
                var surface=(referenceInverse.Basis.Transposed()*candidate["normal"].AsVector3()).Normalized();
                return surface.IsFinite()&&!surface.IsZeroApprox()&&Mathf.Abs(surface.Dot(normal))>=minimumAlignment;
            }
            Godot.Collections.Dictionary? FirstAccept(Vector3 end)
            {
                Vector3 segment = end - center;
                float length = segment.Length();
                if (!float.IsFinite(length) || length <= 0) return null;
                Vector3 unit = segment / length;
                float advanced = 0;
                // Skip rejected surfaces instead of allowing a nearby steep
                // face to hide a better-aligned surface behind it.
                for (int attempt = 0; attempt < 8 && advanced < length; attempt++)
                {
                    var candidate = tree!.IntersectSegment(center + unit * advanced, end);
                    if (candidate == null || candidate.Count == 0) { candidate?.Dispose(); return null; }
                    if (Accept(candidate)) return candidate;
                    Vector3 position = candidate.GetValueOrDefault("position", Vector3.Zero).AsVector3();
                    candidate.Dispose();
                    if (!position.IsFinite()) return null;
                    float coordinateScale = Mathf.Max(Mathf.Abs(position.X), Mathf.Max(Mathf.Abs(position.Y), Mathf.Abs(position.Z)));
                    float next = (position - center).Dot(unit) + Mathf.Max(length * .00001f, coordinateScale * 1.2e-7f);
                    if (!float.IsFinite(next) || next <= advanced) return null;
                    advanced = next;
                }
                return null;
            }
            using var forward = direction==2?null:FirstAccept(center + delta);
            using var backward = direction==1?null:FirstAccept(center - delta);
            bool hasForward=Accept(forward),hasBackward=Accept(backward);
            if (!hasForward && !hasBackward) continue;
            var hit = !hasBackward || hasForward &&
                (referencePose * forward!["position"].AsVector3()).DistanceSquaredTo(world) <=
                (referencePose * backward!["position"].AsVector3()).DistanceSquaredTo(world) ? forward! : backward!;
            // Offset from the reference surface itself. The retopology vertex
            // normal can differ substantially on coarse or curved topology,
            // which otherwise pushes fitted vertices sideways on a slope.
            var hitNormal = hit["normal"].AsVector3();
            var surfaceNormal = (referenceInverse.Basis.Transposed() * hitNormal).Normalized();
            if (!surfaceNormal.IsFinite() || surfaceNormal.IsZeroApprox()) surfaceNormal = normal;
            else if (surfaceNormal.Dot(normal) < 0) surfaceNormal = -surfaceNormal;
            var fitted = ownerInverse * (referencePose * hit["position"].AsVector3() + surfaceNormal * offset);
            if (fitted.IsFinite()) points[index] = points[index].Lerp(fitted,strength);
        }
        var previous = mesh.vertices;
        mesh.vertices = points;
        if(mesh.validate().Length>0)
        {
            mesh.vertices=previous;
            return "Live retopology fit would produce invalid topology. Reduce the fit strength or range.";
        }
        if(previousFaceNormals.Length>0)ModelCornerNormalDeformation.FollowFaces(mesh,previousFaceNormals,points,previous);
        return "";
    }
}
