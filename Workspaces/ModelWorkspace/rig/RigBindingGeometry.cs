using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using GArray = Godot.Collections.Array;

public partial class RigBindingGeometry : RefCounted
{
    private readonly RigMath _math = new();
    internal static Mesh.PrimitiveType SurfacePrimitive(Mesh mesh,int surface)
    {
        if(mesh is ArrayMesh array)return array.SurfaceGetPrimitiveType(surface);
        if(mesh is PointMesh)return Mesh.PrimitiveType.Points;
        return mesh is PrimitiveMesh?Mesh.PrimitiveType.Triangles:Mesh.PrimitiveType.Points;
    }
    internal static bool PreservesRelativeDirections(Mesh source, Transform3D meshToRig)
    {
        if (source is not ArrayMesh array || !ModelBlendShapeDeformation.HasRelativeDirections(array)) return true;
        Basis basis = meshToRig.Basis;
        float determinant = basis.Determinant();
        if (!basis.IsFinite() || !float.IsFinite(determinant) || determinant == 0) return false;
        double x = basis.X.LengthSquared(), y = basis.Y.LengthSquared(), z = basis.Z.LengthSquared();
        double largest = Math.Max(x, Math.Max(y, z)), smallest = Math.Min(x, Math.Min(y, z));
        if (!double.IsFinite(largest) || smallest <= 0 || largest - smallest > largest * .00001) return false;
        return Math.Abs(basis.X.Dot(basis.Y)) <= Math.Sqrt(x * y) * .00001 &&
            Math.Abs(basis.X.Dot(basis.Z)) <= Math.Sqrt(x * z) * .00001 &&
            Math.Abs(basis.Y.Dot(basis.Z)) <= Math.Sqrt(y * z) * .00001;
    }
    internal static Godot.Collections.Dictionary SurfaceLods(Mesh source,Godot.Collections.Array? surfaces,int surface,int vertexCount)
    {
        // Native ArrayMesh stores LOD index buffers in its serialized surface
        // data. The managed virtual callback returns null for native meshes.
        var result=new Godot.Collections.Dictionary();
        if(source is not ArrayMesh)return source._SurfaceGetLods(surface)?.Duplicate(true)??result;
        if(surfaces==null)return result;
        if((uint)surface>=(uint)surfaces.Count||surfaces[surface].VariantType!=Variant.Type.Dictionary)return result;
        var data=surfaces[surface].AsGodotDictionary();
        if(!data.TryGetValue("lods",out var value)||value.VariantType!=Variant.Type.Array)return result;
        var entries=value.AsGodotArray();int width=vertexCount<=65536?2:4;
        for(int i=0;i+1<entries.Count;i+=2)
        {
            if(entries[i].VariantType is not (Variant.Type.Int or Variant.Type.Float)||entries[i+1].VariantType!=Variant.Type.PackedByteArray)continue;
            double distance=entries[i].AsDouble();byte[] bytes=entries[i+1].AsByteArray();
            if(!double.IsFinite(distance)||distance<=0||bytes.Length%width!=0)continue;
            var indices=new int[bytes.Length/width];bool valid=indices.Length>0&&indices.Length%3==0;
            for(int index=0;index<indices.Length;index++)
            {
                int offset=index*width;
                uint decoded=width==2?System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset,2)):System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset,4));
                if(decoded>=(uint)vertexCount){valid=false;break;}indices[index]=(int)decoded;
            }
            if(valid)result[distance]=indices;
        }
        return result;
    }
    internal static bool ValidTransform(Transform3D transform)
    {
        double determinant=transform.Basis.Determinant();
        double volume=(double)transform.Basis.X.Length()*transform.Basis.Y.Length()*transform.Basis.Z.Length();
        return transform.IsFinite()&&double.IsFinite(determinant)&&double.IsFinite(volume)&&volume>0&&
            System.Math.Abs(determinant)>volume*1e-7;
    }
    internal static string? ArmatureError(Godot.Collections.Array bones)
    {
        var state=new byte[bones.Count];
        for(int i=0;i<bones.Count;i++)
        {
            if(bones[i].VariantType!=Variant.Type.Dictionary)return $"Bone {i} has invalid data.";
            var bone=bones[i].AsGodotDictionary();
            var parentValue=bone.GetValueOrDefault("parent",-1);
            var restValue=bone.GetValueOrDefault("rest",Transform3D.Identity);
            if(parentValue.VariantType!=Variant.Type.Int||restValue.VariantType!=Variant.Type.Transform3D)
                return $"Bone {i} has an invalid parent or rest transform.";
            int parent=parentValue.AsInt32();var rest=restValue.AsTransform3D();
            if(parent < -1 || parent >= bones.Count || parent == i)return $"Bone {i} has an invalid parent.";
            if(!ValidTransform(rest))return $"Bone {i} has an invalid rest transform.";
        }
        for(int i=0;i<bones.Count;i++)
        {
            int current=i;
            while(current>=0&&state[current]==0){state[current]=1;current=bones[current].AsGodotDictionary().GetValueOrDefault("parent",-1).AsInt32();}
            if(current>=0&&state[current]==1)return "The armature contains a parent cycle.";
            current=i;
            while(current>=0&&state[current]==1){state[current]=2;current=bones[current].AsGodotDictionary().GetValueOrDefault("parent",-1).AsInt32();}
        }
        var world=new Transform3D[bones.Count];var ready=new bool[bones.Count];var chain=new List<int>();
        for(int i=0;i<bones.Count;i++)
        {
            chain.Clear();int current=i;
            while(current>=0&&!ready[current]){chain.Add(current);current=bones[current].AsGodotDictionary().GetValueOrDefault("parent",-1).AsInt32();}
            for(int j=chain.Count-1;j>=0;j--)
            {
                int index=chain[j];var bone=bones[index].AsGodotDictionary();int parent=bone.GetValueOrDefault("parent",-1).AsInt32();
                var local=bone.GetValueOrDefault("rest",Transform3D.Identity).AsTransform3D();world[index]=parent<0?local:world[parent]*local;
                if(!ValidTransform(world[index]))
                    return $"Bone {index} has an invalid global rest transform.";
                ready[index]=true;
            }
        }
        return null;
    }
    public ArrayMesh render_mesh(Resource binding, int heatBone)
    {
        var source = binding.Get("source_mesh").As<Mesh>(); var result = new ArrayMesh(); var originalMesh = source as ArrayMesh;
        int count = binding.Get("influence_count").AsInt32(); var indexSurfaces = binding.Get("indices").AsGodotArray(); var weightSurfaces = binding.Get("weights").AsGodotArray();
        if(source==null||!GodotObject.IsInstanceValid(source)||count is not (4 or 8)||
            indexSurfaces.Count!=source.GetSurfaceCount()||weightSurfaces.Count!=indexSurfaces.Count)
        {GD.PushWarning("Cannot rebuild rigged mesh: source geometry or weight surfaces are invalid.");return result;}
        for(int surface=0;surface<source.GetSurfaceCount();surface++)
        {
            if(SurfacePrimitive(source,surface)!=Mesh.PrimitiveType.Triangles)
            {GD.PushWarning($"Cannot rebuild rigged mesh: surface {surface} is not triangular.");return result;}
            var data=source.SurfaceGetArrays(surface);
            if(data.Count!=(int)Mesh.ArrayType.Max||data[(int)Mesh.ArrayType.Vertex].VariantType!=Variant.Type.PackedVector3Array||
                indexSurfaces[surface].VariantType!=Variant.Type.PackedInt32Array||weightSurfaces[surface].VariantType!=Variant.Type.PackedFloat32Array)
            {GD.PushWarning($"Cannot rebuild rigged mesh: surface {surface} has invalid geometry or weights.");return result;}
            long expected=(long)data[(int)Mesh.ArrayType.Vertex].AsVector3Array().Length*count;
            if(indexSurfaces[surface].AsInt32Array().LongLength!=expected||weightSurfaces[surface].AsFloat32Array().LongLength!=expected)
            {GD.PushWarning($"Cannot rebuild rigged mesh: surface {surface} has inconsistent weight counts.");return result;}
        }
        if (originalMesh != null)
        { result.BlendShapeMode = originalMesh.BlendShapeMode; for (int i = 0; i < originalMesh.GetBlendShapeCount(); i++) result.AddBlendShape(originalMesh.GetBlendShapeName(i)); }
        var serialized=originalMesh!=null?originalMesh.Get("_surfaces"):default;
        var serializedSurfaces=serialized.VariantType==Variant.Type.Array?serialized.AsGodotArray():null;
        for (int surface = 0; surface < source.GetSurfaceCount(); surface++)
        {
            var arrays = source.SurfaceGetArrays(surface).Duplicate(true); transform_arrays(binding, arrays, false);
            int[] ids = indexSurfaces[surface].AsInt32Array(); float[] weights = weightSurfaces[surface].AsFloat32Array();
            arrays[(int)Mesh.ArrayType.Bones] = ids; arrays[(int)Mesh.ArrayType.Weights] = weights;
            if (heatBone >= 0)
            {
                int vertexCount = weights.Length / count;
                bool hasSourceColors = arrays[(int)Mesh.ArrayType.Color].VariantType != Variant.Type.Nil;
                var colors = !hasSourceColors
                    ? new Color[vertexCount]
                    : arrays[(int)Mesh.ArrayType.Color].AsColorArray();
                if (colors.Length != vertexCount) System.Array.Resize(ref colors, vertexCount);
                for (int vertex = 0; vertex < colors.Length; vertex++)
                {
                    double amount = 0;
                    for (int k = 0; k < count; k++)
                        if (ids[vertex * count + k] == heatBone) amount += weights[vertex * count + k];
                    // Overlay the diagnostic on top of authored vertex colors
                    // instead of replacing that channel. Zero influence reads
                    // blue; full influence reads red, with a visible tint at
                    // every intermediate value.
                    Color baseColor = hasSourceColors ? colors[vertex] : Colors.White;
                    Color heat = Color.FromHsv((float)((1 - System.Math.Clamp(amount, 0, 1)) * .66), .9f, 1);
                    colors[vertex] = baseColor.Lerp(heat, .68f);
                }
                arrays[(int)Mesh.ArrayType.Color] = colors;
            }
            var shapes = new Godot.Collections.Array<GArray>(); Mesh.ArrayFormat flags = count == 8 ? Mesh.ArrayFormat.FlagUse8BoneWeights : 0;
            if (originalMesh != null)
            {
                foreach (var original in originalMesh.SurfaceGetBlendShapeArrays(surface))
                { var shape = original.Duplicate(true); transform_arrays(binding, shape, originalMesh.BlendShapeMode == Mesh.BlendShapeMode.Relative); shapes.Add(shape); }
                flags |= originalMesh.SurfaceGetFormat(surface) & ~(Mesh.ArrayFormat.FlagUse8BoneWeights | Mesh.ArrayFormat.FormatBones | Mesh.ArrayFormat.FormatWeights);
            }
            bool reflected = binding.Get("mesh_to_rig").AsTransform3D().Basis.Determinant() < 0;
            var lods = SurfaceLods(source,serializedSurfaces,surface,arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array().Length);
            // A reflected mesh-to-rig transform reverses triangle winding. Keep
            // the transformed normals and face orientation in agreement. This
            // also handles originally non-indexed triangle surfaces by
            // materializing their sequential indices only for the reflected
            // case.
            if (reflected)
            {
                int vertexCount = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array().Length;
                int[] triangleIndices = arrays[(int)Mesh.ArrayType.Index].VariantType == Variant.Type.Nil
                    ? System.Linq.Enumerable.Range(0, vertexCount).ToArray()
                    : arrays[(int)Mesh.ArrayType.Index].AsInt32Array();
                if (triangleIndices.Length % 3 == 0)
                {
                    for (int index = 0; index < triangleIndices.Length; index += 3)
                        (triangleIndices[index + 1], triangleIndices[index + 2]) = (triangleIndices[index + 2], triangleIndices[index + 1]);
                    arrays[(int)Mesh.ArrayType.Index] = triangleIndices;
                    flags |= Mesh.ArrayFormat.FormatIndex;
                }
                // LOD index buffers have the same vertex domain and must follow
                // the base surface's reflected winding or distant silhouettes
                // can disappear/cull from the wrong side.
                foreach (Variant lodDistance in lods.Keys)
                {
                    int[] lodIndices = lods[lodDistance].AsInt32Array();
                    if (lodIndices.Length % 3 != 0) continue;
                    for (int index = 0; index < lodIndices.Length; index += 3)
                        (lodIndices[index + 1], lodIndices[index + 2]) = (lodIndices[index + 2], lodIndices[index + 1]);
                    lods[lodDistance] = lodIndices;
                }
            }
            result.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays, shapes, lods, flags);
            result.SurfaceSetMaterial(surface, source.SurfaceGetMaterial(surface)); if (originalMesh != null) result.SurfaceSetName(surface, originalMesh.SurfaceGetName(surface));
        }
        return result;
    }
    public string[] validate(Resource binding, Resource rig)
    {
        var errors = new List<string>(); var source = binding.Get("source_mesh").As<Mesh>();
        if (source == null) return new[] { "Missing binding source mesh" };
        var rigBones=rig.Get("bones").AsGodotArray();
        if (ArmatureError(rigBones) is { } rigError) return new[] { rigError };
        var transform = binding.Get("mesh_to_rig").AsTransform3D();
        if (!ValidTransform(transform)) errors.Add("Invalid binding transform");
        int count = binding.Get("influence_count").AsInt32();
        if (count is not (4 or 8)) { errors.Add("Unsupported influence count"); return errors.ToArray(); }
        var available = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (Variant value in rigBones)
        {
            string id = value.AsGodotDictionary().GetValueOrDefault("id", "").AsString();
            if (id.Length == 0) errors.Add("Armature contains a bone without an identity");
            else if (!available.Add(id)) errors.Add("Armature contains duplicate bone identities");
        }
        string[] boneIds = binding.Get("bone_ids").AsStringArray(); string rigid = binding.Get("rigid_bone_id").AsString();
        var usedBones = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (string id in boneIds)
        {
            if (id.Length == 0 || !available.Contains(id)) errors.Add("Stale bone influence identity");
            else if (!usedBones.Add(id)) errors.Add("Binding contains duplicate bone influence identities");
        }
        if (rigid.Length > 0)
        { if (System.Array.IndexOf(boneIds, rigid) < 0 || !available.Contains(rigid)) errors.Add("Missing rigid attachment bone"); return errors.ToArray(); }
        var indices = binding.Get("indices").AsGodotArray(); var weights = binding.Get("weights").AsGodotArray();
        if (indices.Count != source.GetSurfaceCount() || weights.Count != indices.Count) { errors.Add("Missing weight surfaces"); return errors.ToArray(); }
        for (int surface = 0; surface < indices.Count; surface++)
        {
            if(SurfacePrimitive(source,surface)!=Mesh.PrimitiveType.Triangles){errors.Add($"Surface {surface}: smooth bindings require triangle geometry.");continue;}
            var arrays=source.SurfaceGetArrays(surface);
            if(arrays.Count!=(int)Mesh.ArrayType.Max||arrays[(int)Mesh.ArrayType.Vertex].VariantType!=Variant.Type.PackedVector3Array)
            {errors.Add($"Surface {surface}: missing or invalid vertex data.");continue;}
            var points=arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();int[] ids = indices[surface].AsInt32Array(); float[] amounts = weights[surface].AsFloat32Array();
            if(points.Any(point=>!point.IsFinite())){errors.Add($"Surface {surface}: contains non-finite vertex positions.");continue;}
            long expected = (long)points.Length * count;
            if (expected > int.MaxValue || ids.LongLength != expected || amounts.LongLength != ids.LongLength)
            { errors.Add($"Surface {surface}: invalid weight array size (expected {expected} entries)."); continue; }
            for (int vertex = 0; vertex < points.Length; vertex++)
            {
                if (VertexWeightError(ids, amounts, count, boneIds.Length, vertex) is not { } error) continue;
                errors.Add($"Surface {surface}, vertex {vertex}: {error}");
                break;
            }
        }
        return errors.ToArray();
    }

    internal static string? VertexWeightError(int[] ids, float[] weights, int count, int bones, int vertex)
    {
        long start = (long)vertex * count;
        if (count is not (4 or 8) || vertex < 0 || start < 0 || start + count > ids.Length || ids.Length != weights.Length)
            return "Invalid influence array size";
        double sum = 0;
        Span<int> activeBones = stackalloc int[8];
        int activeCount = 0;
        for (int offset = (int)start, end = (int)start + count; offset < end; offset++)
        {
            if ((uint)ids[offset] >= (uint)bones) return "Invalid bone index";
            if (weights[offset] < 0 || !float.IsFinite(weights[offset])) return "Invalid influence weight";
            if (weights[offset] > 0)
            {
                // Bindings use fixed-width 4/8 influence slots, but only
                // positive-weight slots are real influences. Duplicate active
                // bone entries make the data ambiguous and can hide a broken
                // serializer or skin import even when the weights sum to one.
                for (int active = 0; active < activeCount; active++)
                    if (activeBones[active] == ids[offset]) return "Duplicate active bone influence";
                activeBones[activeCount++] = ids[offset];
            }
            sum += weights[offset];
        }
        if (sum <= .000001) return "Unweighted vertex";
        return System.Math.Abs(sum - 1) > .001 ? "Non-normalized vertex weights" : null;
    }
    public Skin make_skin(Resource binding, Resource rig)
    {
        var bones = rig.Get("bones").AsGodotArray();
        if(ArmatureError(bones) is { } error)throw new System.InvalidOperationException("Cannot create skin: "+error);
        var rest = _math.globals(bones, false); var lookup = new Dictionary<string, int>();
        for (int i = 0; i < bones.Count; i++)
        {
            string id=bones[i].AsGodotDictionary()["id"].AsString();
            if (id.Length==0 || !lookup.TryAdd(id,i))
                throw new System.InvalidOperationException("Cannot create skin: the armature has an empty or duplicate bone identity.");
        }
        var result = new Skin(); foreach (string id in binding.Get("bone_ids").AsStringArray())
        {
            if (!lookup.TryGetValue(id, out int index))
            { result.Dispose(); throw new System.InvalidOperationException($"Cannot create skin: bone identity '{id}' is missing from the armature."); }
            if(!ValidTransform(rest[index]))
            { result.Dispose(); throw new System.InvalidOperationException($"Cannot create skin: bone '{id}' has an invalid global rest transform."); }
            result.AddBind(index, rest[index].AffineInverse());
        }
        return result;
    }
    public void transform_arrays(Resource binding, GArray arrays, bool relative)
    {
        if (arrays.Count != (int)Mesh.ArrayType.Max) return;
        Transform3D transform = binding.Get("mesh_to_rig").AsTransform3D();
        if (!ValidTransform(transform)) return;
        var normalBasis = transform.Basis.Inverse().Transposed();
        if (arrays[(int)Mesh.ArrayType.Vertex].VariantType != Variant.Type.Nil)
        {
            var points = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            for (int i = 0; i < points.Length; i++) points[i] = relative ? transform.Basis * points[i] : transform * points[i];
            arrays[(int)Mesh.ArrayType.Vertex] = points;
        }
        if (arrays[(int)Mesh.ArrayType.Normal].VariantType != Variant.Type.Nil)
        {
            var normals = arrays[(int)Mesh.ArrayType.Normal].AsVector3Array();
            for (int i = 0; i < normals.Length; i++) normals[i] = relative ? normalBasis * normals[i] : (normalBasis * normals[i]).Normalized();
            arrays[(int)Mesh.ArrayType.Normal] = normals;
        }
        if (arrays[(int)Mesh.ArrayType.Tangent].VariantType != Variant.Type.Nil)
        {
            var tangents = arrays[(int)Mesh.ArrayType.Tangent].AsFloat32Array();
            bool reflected = transform.Basis.Determinant() < 0;
            Vector3[] normals = arrays[(int)Mesh.ArrayType.Normal].VariantType == Variant.Type.Nil
                ? System.Array.Empty<Vector3>()
                : arrays[(int)Mesh.ArrayType.Normal].AsVector3Array();
            for (int i = 0; i < tangents.Length / 4; i++)
            {
                Vector3 next = transform.Basis * new Vector3(tangents[i * 4], tangents[i * 4 + 1], tangents[i * 4 + 2]);
                if (!relative && i < normals.Length) next -= normals[i] * next.Dot(normals[i]);
                if (!relative && next.IsFinite() && next.LengthSquared() > 0) next = next.Normalized();
                tangents[i * 4] = next.X; tangents[i * 4 + 1] = next.Y; tangents[i * 4 + 2] = next.Z;
                // The fourth tangent component records bitangent handedness.
                // A mirror transform flips it along with triangle winding.
                if (reflected) tangents[i * 4 + 3] = -tangents[i * 4 + 3];
            }
            arrays[(int)Mesh.ArrayType.Tangent] = tangents;
        }
    }

    internal static Vector3[] BlendPoints(Mesh source, int surface, float[]? blendWeights)
    {
        if (surface < 0 || surface >= source.GetSurfaceCount()) return Array.Empty<Vector3>();
        using var arrays = source.SurfaceGetArrays(surface);
        if (arrays.Count <= (int)Mesh.ArrayType.Vertex || arrays[(int)Mesh.ArrayType.Vertex].VariantType != Variant.Type.PackedVector3Array)
            return Array.Empty<Vector3>();
        var points = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
        if (blendWeights is not { Length: > 0 }) return points;
        if (source is not ArrayMesh shaped || blendWeights.Length != shaped.GetBlendShapeCount()) return Array.Empty<Vector3>();
        var shapes = shaped.SurfaceGetBlendShapeArrays(surface);
        if (shapes.Count != blendWeights.Length) return Array.Empty<Vector3>();
        var original = (Vector3[])points.Clone();
        for (int shape = 0; shape < blendWeights.Length; shape++)
        {
            float weight = blendWeights[shape];
            if (!float.IsFinite(weight)) return Array.Empty<Vector3>();
            if (weight == 0) continue;
            var shapeArrays = shapes[shape];
            if (shapeArrays.Count <= (int)Mesh.ArrayType.Vertex) return Array.Empty<Vector3>();
            var values = shapeArrays[(int)Mesh.ArrayType.Vertex];
            if (values.VariantType == Variant.Type.Nil) continue;
            if (values.VariantType != Variant.Type.PackedVector3Array) return Array.Empty<Vector3>();
            var vertices = values.AsVector3Array();
            if (vertices.Length != points.Length) return Array.Empty<Vector3>();
            for (int vertex = 0; vertex < points.Length; vertex++)
            {
                points[vertex] += (shaped.BlendShapeMode == Mesh.BlendShapeMode.Relative ? vertices[vertex] : vertices[vertex] - original[vertex]) * weight;
                if (!points[vertex].IsFinite()) return Array.Empty<Vector3>();
            }
        }
        return points;
    }

    public Vector3[] deformed_points(Resource binding, Resource rig, int surface, Skeleton3D? displayedSkeleton=null, float[]? blendWeights=null)
    {
        var source = binding.Get("source_mesh").As<Mesh>();
        if (source == null || surface < 0 || surface >= source.GetSurfaceCount()) return System.Array.Empty<Vector3>();
        // Godot does not reliably refresh global bone poses for a skeleton
        // outside the scene tree; returning an empty result avoids using a
        // stale pose for viewport picking or projection.
        if(displayedSkeleton!=null&&(!GodotObject.IsInstanceValid(displayedSkeleton)||!displayedSkeleton.IsInsideTree()))
            return System.Array.Empty<Vector3>();
        var points = BlendPoints(source, surface, blendWeights);
        if (points.Length == 0) return points;
        var meshToRig = binding.Get("mesh_to_rig").AsTransform3D();
        var result = new Vector3[points.Length];
        if (!meshToRig.IsFinite()) return points;
        for (int vertex = 0; vertex < points.Length; vertex++) result[vertex] = meshToRig * points[vertex];

        var bones = rig.Get("bones").AsGodotArray();
        if (ArmatureError(bones) is not null) return result;
        int count = binding.Get("influence_count").AsInt32();
        var indexSurfaces = binding.Get("indices").AsGodotArray();
        var weightSurfaces = binding.Get("weights").AsGodotArray();
        if (count is not (4 or 8) || surface >= indexSurfaces.Count || surface >= weightSurfaces.Count) return result;
        int[] ids = indexSurfaces[surface].AsInt32Array();
        float[] weights = weightSurfaces[surface].AsFloat32Array();
        long expected = (long)points.Length * count;
        if (expected > int.MaxValue || ids.LongLength != expected || weights.LongLength != expected) return result;

        var rest = _math.globals(bones, false); var pose = displayedSkeleton==null?_math.globals(bones, true):new Godot.Collections.Array<Transform3D>();
        if(displayedSkeleton!=null)
        {
            if(displayedSkeleton.GetBoneCount()!=bones.Count)return result;
            for(int index=0;index<bones.Count;index++)pose.Add(displayedSkeleton.GetBoneGlobalPose(index));
        }
        var lookup = new Dictionary<string, int>(System.StringComparer.Ordinal);
        for (int i = 0; i < bones.Count; i++) lookup[bones[i].AsGodotDictionary().GetValueOrDefault("id", "").AsString()] = i;
        string[] boneIds = binding.Get("bone_ids").AsStringArray(); var transforms = new Transform3D[boneIds.Length]; var validBones = new bool[boneIds.Length];
        for (int index = 0; index < boneIds.Length; index++)
        {
            if (!lookup.TryGetValue(boneIds[index], out int bone)) continue;
            transforms[index] = pose[bone] * rest[bone].AffineInverse();
            validBones[index] = transforms[index].IsFinite();
        }
        for (int vertex = 0; vertex < points.Length; vertex++)
        {
            Vector3 point = result[vertex], value = Vector3.Zero; double total = 0; int offset = vertex * count;
            for (int k = 0; k < count; k++)
            {
                int slot = offset + k, bone = ids[slot]; float weight = weights[slot];
                if ((uint)bone >= (uint)transforms.Length || !validBones[bone] || !float.IsFinite(weight) || weight <= 0) continue;
                value += transforms[bone] * point * weight;
                total += weight;
            }
            if (total > 1e-8 && double.IsFinite(total)) result[vertex] = value / (float)total;
        }
        return result;
    }
}
