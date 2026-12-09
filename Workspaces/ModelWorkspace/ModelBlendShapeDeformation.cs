using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

/// <summary>Preserves imported shape targets through supported modeling modifiers.</summary>
internal static class ModelBlendShapeDeformation
{
    private static Vector3 Tangent(float[] values, int index) => new(values[index * 4], values[index * 4 + 1], values[index * 4 + 2]);
    private static void PutTangent(float[] values, int index, Vector3 tangent)
    { values[index * 4] = tangent.X; values[index * 4 + 1] = tangent.Y; values[index * 4 + 2] = tangent.Z; }

    internal static bool HasRelativeDirections(ArrayMesh source)
    {
        if (source.BlendShapeMode != Mesh.BlendShapeMode.Relative) return false;
        for (int surface = 0; surface < source.GetSurfaceCount(); surface++)
            foreach (var shape in source.SurfaceGetBlendShapeArrays(surface))
                if (shape.Count > (int)Mesh.ArrayType.Tangent &&
                    (shape[(int)Mesh.ArrayType.Normal].VariantType != Variant.Type.Nil ||
                     shape[(int)Mesh.ArrayType.Tangent].VariantType != Variant.Type.Nil)) return true;
        return false;
    }

    internal static bool ExceedsArrayBudget(ArrayMesh source, Godot.Collections.Array<Settings> modifiers)
    {
        long vertices = 0;
        for (int surface = 0; surface < source.GetSurfaceCount(); surface++)
            vertices += Math.Max(0, source.SurfaceGetArrayLen(surface));
        long perVertex = source.GetBlendShapeCount() + 1L;
        foreach (var modifier in modifiers)
        {
            if (!modifier.GetValueOrDefault("enabled", true).AsBool()) continue;
            string kind = modifier.GetValueOrDefault("type", "").AsString();
            if (kind is not ("Linear array" or "Radial array" or "Mirror")) continue;
            int copies = kind == "Mirror" ? 2 : Math.Clamp(modifier.GetValueOrDefault("count", 3).AsInt32(), 1, 64);
            if (vertices > 600_000L / copies || vertices > 1_000_000L / perVertex / copies) return true;
            vertices *= copies;
        }
        return false;
    }

    internal static ArrayMesh? Evaluate(KiwiModelComponent component, int count = int.MaxValue)
    {
        if (component.geometry_source is not ArrayMesh source || component.mesh == null ||
            ModelRetopologyFit.Active(component)) return null;
        int hash = GD.Hash(new GArray { component.mesh.vertices, component.mesh.faces, component.mesh.uv,
            component.mesh.materials, component.mesh.corner_colors });
        if (component.geometry_source_hash != hash) return null;
        bool any = false, changesGeometry = false, deformsDirections = false;
        for (int i = 0; i < Math.Min(count, component.modifiers.Count); i++)
        {
            var modifier = component.modifiers[i];
            if (!modifier.GetValueOrDefault("enabled", true).AsBool()) continue;
            string kind = modifier.GetValueOrDefault("type", "").AsString();
            if (kind is not ("Twist" or "Taper" or "Linear array" or "Radial array" or "Smooth" or "Mirror") ||
                !double.IsFinite(modifier.GetValueOrDefault("amount", 1.0).AsDouble())) return null;
            any = true;
            bool changed = kind is "Radial array" or "Smooth" or "Mirror" || (kind == "Linear array" ? Math.Clamp(modifier.GetValueOrDefault("count", 3).AsInt32(), 1, 64) > 1
                : modifier.GetValueOrDefault("amount", 1.0).AsDouble() != 0);
            changesGeometry |= changed;
            deformsDirections |= changed && kind is ("Twist" or "Taper");
        }
        if (!any) return null;
        if (!changesGeometry) return (ArrayMesh)source.Duplicate();
        if (deformsDirections && HasRelativeDirections(source)) return null;
        using var operations = new ModelModifiers();
        using var geometry = new ModelMeshOperations();
        Resource topology = geometry.copy_mesh(component.mesh);
        ArrayMesh current = source;
        try
        {
            for (int i = 0; i < Math.Min(count, component.modifiers.Count); i++)
            {
                var modifier = component.modifiers[i];
                if (!modifier.GetValueOrDefault("enabled", true).AsBool()) continue;
                string kind = modifier["type"].AsString();
                int axis = Math.Clamp(modifier.GetValueOrDefault("axis", 0).AsInt32(), 0, 2);
                float amount = modifier.GetValueOrDefault("amount", 1.0).AsSingle();
                if (!float.IsFinite(amount)) return null;
                // Check the actual topology and its interactive budgets before
                // expanding the imported vertex channels and shape targets.
                // A rejected array should not allocate a large duplicate first.
                var nextTopology = operations.apply(topology, modifier);
                if (nextTopology.HasMeta("boolean_error")) { nextTopology.Dispose(); return null; }
                ArrayMesh? next;
                try
                {
                    next = kind == "Mirror" && topology is KiwiModelMesh mirrorTopology ?
                            MirrorCopies(current, mirrorTopology, modifier) ?? MirrorDisconnected(current, mirrorTopology, modifier)
                                ?? MirrorCut(current, mirrorTopology, modifier)
                        : kind == "Linear array" ? LinearArray(current, modifier, axis, amount)
                        : kind == "Radial array" ? RadialArray(current, modifier, axis, amount)
                        : kind == "Smooth" && topology is KiwiModelMesh before && nextTopology is KiwiModelMesh after
                            ? Smooth(current, before, after, modifier, amount)
                        : amount != 0 ? DeformMesh(current, kind, axis, amount, geometry.bounds(topology)) : null;
                }
                catch { nextTopology.Dispose(); throw; }
                if (next == null && (kind is "Linear array" or "Radial array" or "Smooth" or "Mirror" || amount != 0))
                { nextTopology.Dispose(); return null; }
                if (next != null)
                {
                    int[] previousSurfaces=current.HasMeta("kiwi_modifier_source_surfaces")
                        ?current.GetMeta("kiwi_modifier_source_surfaces").AsInt32Array()
                        :System.Linq.Enumerable.Range(0,current.GetSurfaceCount()).ToArray();
                    int[] localSurfaces=next.HasMeta("kiwi_modifier_local_surfaces")
                        ?next.GetMeta("kiwi_modifier_local_surfaces").AsInt32Array()
                        :System.Linq.Enumerable.Range(0,next.GetSurfaceCount()).ToArray();
                    if(previousSurfaces.Length!=current.GetSurfaceCount()||localSurfaces.Length!=next.GetSurfaceCount()||
                       localSurfaces.Any(index=>index<0||index>=previousSurfaces.Length))
                    { next.Dispose(); nextTopology.Dispose(); return null; }
                    next.SetMeta("kiwi_modifier_source_surfaces",localSurfaces.Select(index=>previousSurfaces[index]).ToArray());
                    bool repartitioned=current.HasMeta("kiwi_material_repartitioned")&&current.GetMeta("kiwi_material_repartitioned").AsBool();
                    if(repartitioned)next.SetMeta("kiwi_material_repartitioned",true);
                    if(next.HasMeta("kiwi_modifier_local_surfaces"))next.RemoveMeta("kiwi_modifier_local_surfaces");
                    if(nextTopology is KiwiModelMesh nextMesh && !localSurfaces.SequenceEqual(Enumerable.Range(0,localSurfaces.Length)))
                    {
                        if(repartitioned)
                        {
                            // Authored faces use logical material slots, not
                            // the potentially repeated source-surface indices.
                            var retainedSlots=localSurfaces.Select(index=>previousSurfaces[index]).ToHashSet();
                            if(nextMesh.materials.Any(material=>!retainedSlots.Contains(material)))
                            {next.Dispose();nextTopology.Dispose();return null;}
                        }
                        else
                        {
                            var remap=localSurfaces.Select((oldIndex,newIndex)=>(oldIndex,newIndex)).ToDictionary(pair=>pair.oldIndex,pair=>pair.newIndex);
                            if(nextMesh.materials.Any(material=>!remap.ContainsKey(material)))
                            {next.Dispose();nextTopology.Dispose();return null;}
                            nextMesh.materials=nextMesh.materials.Select(material=>remap[material]).ToArray();
                        }
                    }
                    if (current != source) current.Dispose();
                    current = next;
                }
                topology.Dispose(); topology = nextTopology;
            }
            var result = current; current = source;
            return result;
        }
        finally { topology.Dispose(); if (current != source) current.Dispose(); }
    }

    // Convert original material slots into the compact surface order before
    // replacing the authored mesh. Validate everything before mutating either
    // resource so a failed apply leaves the model unchanged.
    internal static bool RemapAppliedMaterials(Resource component,Resource topology,ArrayMesh source)
    {
        if(!source.HasMeta("kiwi_modifier_source_surfaces"))return true;
        var raw=source.GetMeta("kiwi_modifier_source_surfaces");
        if(raw.VariantType!=Variant.Type.PackedInt32Array)return false;
        int[] slots=raw.AsInt32Array();
        if(slots.Length!=source.GetSurfaceCount())return false;
        var value=topology.Get("materials");
        if(value.VariantType!=Variant.Type.PackedInt32Array)return false;
        int[] faces=value.AsInt32Array();
        if(source.HasMeta("kiwi_material_repartitioned")&&source.GetMeta("kiwi_material_repartitioned").AsBool())
        {
            int materialCount=component.Get("surface_materials").AsGodotArray<Material>().Count;
            var available=slots.ToHashSet();
            // Retain the logical slot mapping, including repeated slots and
            // the default (-1), rather than compacting it into surface IDs.
            return slots.All(slot=>slot>=-1&&slot<materialCount)&&faces.All(available.Contains);
        }
        if(slots.Any(slot=>slot<0)||slots.Distinct().Count()!=slots.Length)return false;
        var remap=slots.Select((slot,index)=>(slot,index)).ToDictionary(pair=>pair.slot,pair=>pair.index);
        if(faces.Any(slot=>!remap.ContainsKey(slot)))return false;
        var oldMaterials=component.Get("surface_materials").AsGodotArray<Material>();
        var compact=new Godot.Collections.Array<Material>();
        for(int surface=0;surface<slots.Length;surface++)
            compact.Add((uint)slots[surface]<(uint)oldMaterials.Count?oldMaterials[slots[surface]]:source.SurfaceGetMaterial(surface));
        var mapped=faces.Select(slot=>remap[slot]).ToArray();
        topology.Set("materials",mapped);
        component.Set("surface_materials",compact);
        source.RemoveMeta("kiwi_modifier_source_surfaces");
        return true;
    }

    // Laplacian smoothing is linear in vertex positions. Apply its exact
    // neighbor weights to each target's displacement, then reconstruct the
    // imported surface channels on the smoothed base mesh. Coincident render
    // vertices with different target displacements are deliberately rejected:
    // a welded modeling vertex cannot represent both sides of that seam.
    internal static ArrayMesh? Smooth(ArrayMesh source, KiwiModelMesh original, KiwiModelMesh smoothed,
        Settings settings, float strength)
    {
        int vertexCount = original.vertices.Length, shapeCount = source.GetBlendShapeCount();
        if (vertexCount == 0 || (long)vertexCount * Math.Max(1, shapeCount) > 1_000_000) return null;
        var topologyIndices = new Dictionary<Vector3, int>();
        for (int i = 0; i < vertexCount; i++)
            if (!original.vertices[i].IsFinite() || !topologyIndices.TryAdd(original.vertices[i], i)) return null;

        var deltas = new Vector3[shapeCount][];
        var assigned = new bool[shapeCount][];
        for (int shape = 0; shape < shapeCount; shape++) { deltas[shape] = new Vector3[vertexCount]; assigned[shape] = new bool[vertexCount]; }
        var mappings = new int[source.GetSurfaceCount()][];
        var serialized = source.Get("_surfaces");
        var surfaces = serialized.VariantType == Variant.Type.Array ? serialized.AsGodotArray() : null;
        for (int surface = 0; surface < source.GetSurfaceCount(); surface++)
        {
            using var arrays = source.SurfaceGetArrays(surface);
            if (arrays.Count != (int)Mesh.ArrayType.Max || arrays[(int)Mesh.ArrayType.Vertex].VariantType != Variant.Type.PackedVector3Array) return null;
            var positions = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var map = new int[positions.Length]; mappings[surface] = map;
            for (int i = 0; i < positions.Length; i++) if (!topologyIndices.TryGetValue(positions[i], out map[i])) return null;
            var shapes = source.SurfaceGetBlendShapeArrays(surface);
            if (shapes.Count != shapeCount) return null;
            for (int shape = 0; shape < shapeCount; shape++)
            {
                if (shapes[shape].Count != (int)Mesh.ArrayType.Max) return null;
                var value = shapes[shape][(int)Mesh.ArrayType.Vertex];
                if (value.VariantType is not (Variant.Type.Nil or Variant.Type.PackedVector3Array)) return null;
                var points = value.VariantType == Variant.Type.Nil ? Array.Empty<Vector3>() : value.AsVector3Array();
                if (points.Length != 0 && points.Length != positions.Length) return null;
                for (int i = 0; i < positions.Length; i++)
                {
                    Vector3 delta = points.Length == 0 ? Vector3.Zero : source.BlendShapeMode == Mesh.BlendShapeMode.Relative
                        ? points[i] : points[i] - positions[i];
                    int vertex = map[i];
                    if (!delta.IsFinite() || assigned[shape][vertex] && deltas[shape][vertex] != delta) return null;
                    deltas[shape][vertex] = delta; assigned[shape][vertex] = true;
                }
            }
        }

        using var meshOperations = new ModelMeshOperations();
        using var deltaMesh = (KiwiModelMesh)meshOperations.copy_mesh(original);
        int iterations = Math.Clamp(settings.GetValueOrDefault("count", 1).AsInt32(), 1, 8);
        for (int shape = 0; shape < shapeCount; shape++)
        {
            deltaMesh.vertices = deltas[shape];
            deltas[shape] = ModelGeometryOperations.SmoothPositions(new ModelMeshOperations.Snapshot(deltaMesh),
                Math.Clamp(strength, 0, 1), iterations, false);
        }
        using var adjusted = new ArrayMesh { BlendShapeMode = source.BlendShapeMode };
        for (int shape = 0; shape < shapeCount; shape++) adjusted.AddBlendShape(source.GetBlendShapeName(shape));
        for (int surface = 0; surface < source.GetSurfaceCount(); surface++)
        {
            using var arrays = source.SurfaceGetArrays(surface);
            var positions = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var originals = source.SurfaceGetBlendShapeArrays(surface);
            var shapes = new Godot.Collections.Array<GArray>();
            for (int shape = 0; shape < shapeCount; shape++)
            {
                var copy = originals[shape].Duplicate(true);
                var points = new Vector3[positions.Length];
                for (int i = 0; i < points.Length; i++)
                {
                    Vector3 delta = deltas[shape][mappings[surface][i]];
                    points[i] = source.BlendShapeMode == Mesh.BlendShapeMode.Relative ? delta : positions[i] + delta;
                    if (!points[i].IsFinite()) return null;
                }
                copy[(int)Mesh.ArrayType.Vertex] = points; shapes.Add(copy);
            }
            using var lods = RigBindingGeometry.SurfaceLods(source, surfaces, surface, positions.Length);
            adjusted.AddSurfaceFromArrays(source.SurfaceGetPrimitiveType(surface), arrays, shapes, lods, source.SurfaceGetFormat(surface));
            if (adjusted.GetSurfaceCount() != surface + 1) return null;
            adjusted.SurfaceSetMaterial(surface, source.SurfaceGetMaterial(surface));
            adjusted.SurfaceSetName(surface, source.SurfaceGetName(surface));
        }
        using var imported = new ModelImportedShading();
        return imported.rebuild(adjusted, smoothed, true, sourceTopology: original);
    }

    // Repeat every authored vertex channel and indexed LOD, applying each
    // copy's rigid transform to positions and shape targets. Relative shape
    // deltas and direction channels rotate but are never translated.
    // Keeping one output surface per input surface also preserves material
    // slots and makes the result usable as a rig-binding source.
    internal static ArrayMesh? LinearArray(ArrayMesh source, Settings settings, int axis, float amount)
        => ArrayCopies(source, settings, axis, amount, false, null);
    internal static ArrayMesh? RadialArray(ArrayMesh source, Settings settings, int axis, float amount)
        => ArrayCopies(source, settings, axis, amount, true, null);

    // The uncut halves have an exact one-to-one correspondence. Welded seam
    // vertices are supported only when every shape target keeps them fixed on
    // the plane. Intersecting bisects still require generated-corner provenance.
    private static ArrayMesh? MirrorCopies(ArrayMesh source, KiwiModelMesh topology, Settings settings)
    {
        bool bisect=settings.GetValueOrDefault("bisect", true).AsBool();
        int rawAxis=settings.GetValueOrDefault("axis",0).AsInt32();
        Vector3 normal=Vector3.Zero; normal[Math.Clamp(rawAxis,0,2)]=1;
        if(rawAxis==3)
        {
            var custom=settings.GetValueOrDefault("plane_normal",Vector3.Right).AsVector3();
            normal=custom.IsFinite()&&custom.LengthSquared()>1e-8f?custom.Normalized():Vector3.Right;
        }
        float offset=settings.GetValueOrDefault("plane_offset",0.0).AsSingle();
        if(!float.IsFinite(offset))offset=0;
        using var meshOps=new ModelMeshOperations();
        var bounds=meshOps.bounds(topology);
        double extent=Math.Max((double)bounds.Size.X,Math.Max((double)bounds.Size.Y,bounds.Size.Z));
        double weld=extent>0&&double.IsFinite(extent)?Math.Min(.0001,extent*1e-6):.0001;
        if(bisect)
        {
            // If the entire authored mesh is already on the retained side,
            // clipping introduces no intersections. The normal mirror path
            // remains exact and preserves the original shape correspondence.
            double side=normal.Dot(bounds.GetCenter())>=offset?-1:1;
            double epsilon=extent*Math.Sqrt((double)normal.X*normal.X+(double)normal.Y*normal.Y+(double)normal.Z*normal.Z)*1e-7;
            foreach(var point in topology.vertices)
            {
                if(!point.IsFinite())return null;
                double distance=((double)normal.X*point.X+(double)normal.Y*point.Y+(double)normal.Z*point.Z-offset)*side;
                if(!double.IsFinite(distance)||distance>epsilon)return null;
            }
        }
        var reflection=new Basis(Vector3.Right-2*normal.X*normal,Vector3.Up-2*normal.Y*normal,Vector3.Back-2*normal.Z*normal);
        var transform=new Transform3D(reflection,2*offset*normal);
        var seam=new HashSet<Vector3>();
        var cells=new Dictionary<(long,long,long),List<Vector3>>();
        Vector3 origin=topology.vertices.Length>0?topology.vertices[0]:Vector3.Zero;
        foreach(var point in topology.vertices)
        {
            if(!point.IsFinite())return null;
            double distance=Math.Abs((double)normal.X*point.X+(double)normal.Y*point.Y+(double)normal.Z*point.Z-offset);
            if(distance>weld*2)continue;
            // The topology weld retains the first vertex's position. Only
            // retain shape targets when reflecting this vertex leaves it
            // exactly fixed; otherwise the two rendered halves can tear.
            var reflected=transform*point;
            if(!reflected.IsFinite())return null;
            double rx=(double)reflected.X-point.X,ry=(double)reflected.Y-point.Y,rz=(double)reflected.Z-point.Z;
            if(rx*rx+ry*ry+rz*rz>weld*weld)continue;
            double x=Math.Floor(((double)point.X-origin.X)/weld),y=Math.Floor(((double)point.Y-origin.Y)/weld),z=Math.Floor(((double)point.Z-origin.Z)/weld);
            if(Math.Abs(x)>=9e15||Math.Abs(y)>=9e15||Math.Abs(z)>=9e15)return null;
            long cx=(long)x,cy=(long)y,cz=(long)z;
            for(int dz=-1;dz<=1;dz++)for(int dy=-1;dy<=1;dy++)for(int dx=-1;dx<=1;dx++)
                if(cells.TryGetValue((cx+dx,cy+dy,cz+dz),out var nearby))foreach(var other in nearby)
                {
                    double px=(double)point.X-other.X,py=(double)point.Y-other.Y,pz=(double)point.Z-other.Z;
                    if(px*px+py*py+pz*pz<=weld*weld)return null;
                }
            if(!cells.TryGetValue((cx,cy,cz),out var bucket))cells[(cx,cy,cz)]=bucket=new List<Vector3>();
            bucket.Add(point);seam.Add(point);
        }
        if(seam.Count>0)
        {
            // Welding an entirely coplanar face removes its mirrored duplicate;
            // this renderer intentionally retains both copies, so reject that
            // topology rather than displaying an extra surface.
            foreach(var face in topology.faces)
                if(face.Length>=3&&Array.TrueForAll(face,index=>(uint)index<(uint)topology.vertices.Length&&seam.Contains(topology.vertices[index])))return null;
            var matchedSeam=new HashSet<Vector3>();
            for(int surface=0;surface<source.GetSurfaceCount();surface++)
            {
                using var arrays=source.SurfaceGetArrays(surface);
                if(arrays[(int)Mesh.ArrayType.Vertex].VariantType!=Variant.Type.PackedVector3Array)return null;
                var points=arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                foreach(var point in points)if(seam.Contains(point))matchedSeam.Add(point);
                var shapes=source.SurfaceGetBlendShapeArrays(surface);
                if(shapes.Count!=source.GetBlendShapeCount())return null;
                foreach(var shape in shapes)
                {
                    if(shape.Count<=(int)Mesh.ArrayType.Vertex||shape[(int)Mesh.ArrayType.Vertex].VariantType!=Variant.Type.PackedVector3Array)return null;
                    var targets=shape[(int)Mesh.ArrayType.Vertex].AsVector3Array();if(targets.Length!=points.Length)return null;
                    for(int i=0;i<points.Length;i++)if(seam.Contains(points[i]))
                    {
                        if(!targets[i].IsFinite())return null;
                        Vector3 mirrored=source.BlendShapeMode==Mesh.BlendShapeMode.Relative?reflection*targets[i]:transform*targets[i];
                        double dx=(double)mirrored.X-targets[i].X,dy=(double)mirrored.Y-targets[i].Y,dz=(double)mirrored.Z-targets[i].Z;
                        if(dx*dx+dy*dy+dz*dz>weld*weld)return null;
                    }
                }
            }
            if(matchedSeam.Count!=seam.Count)return null;
        }
        return ArrayCopies(source,settings,0,0,false,transform,seam);
    }

    // A bisect can remove complete disconnected pieces without creating any
    // new corners. Rebuild the surviving imported surfaces exactly before
    // reflecting them. Mixed-side faces still need weighted cut provenance.
    private static ArrayMesh? MirrorDisconnected(ArrayMesh source, KiwiModelMesh topology, Settings settings)
    {
        if(!settings.GetValueOrDefault("bisect",true).AsBool() || topology.vertices.Length==0)return null;
        int rawAxis=settings.GetValueOrDefault("axis",0).AsInt32();
        Vector3 normal=Vector3.Zero;normal[Math.Clamp(rawAxis,0,2)]=1;
        if(rawAxis==3)
        {
            var custom=settings.GetValueOrDefault("plane_normal",Vector3.Right).AsVector3();
            normal=custom.IsFinite()&&custom.LengthSquared()>1e-8f?custom.Normalized():Vector3.Right;
        }
        float offset=settings.GetValueOrDefault("plane_offset",0.0).AsSingle();if(!float.IsFinite(offset))offset=0;
        using var meshOps=new ModelMeshOperations();var bounds=meshOps.bounds(topology);
        double extent=Math.Max((double)bounds.Size.X,Math.Max((double)bounds.Size.Y,bounds.Size.Z));
        double normalLength=Math.Sqrt((double)normal.X*normal.X+(double)normal.Y*normal.Y+(double)normal.Z*normal.Z);
        if(!double.IsFinite(extent)||!double.IsFinite(normalLength)||normalLength<=1e-12)return null;
        double epsilon=extent*normalLength*1e-7,side=normal.Dot(bounds.GetCenter())>=offset?-1:1;
        var distances=new double[topology.vertices.Length];bool discarded=false;
        for(int i=0;i<distances.Length;i++)
        {
            var point=topology.vertices[i];if(!point.IsFinite())return null;
            distances[i]=side*((double)normal.X*point.X+(double)normal.Y*point.Y+(double)normal.Z*point.Z-offset);
            if(!double.IsFinite(distances[i]))return null;
            discarded|=distances[i]>epsilon;
        }
        if(!discarded)return null;
        foreach(var face in topology.faces)
        {
            bool inside=false,outside=false;
            foreach(int vertex in face)
            {
                if((uint)vertex>=(uint)distances.Length)return null;
                inside|=distances[vertex]<-epsilon;outside|=distances[vertex]>epsilon;
            }
            if(inside&&outside)return null;
        }
        using var geometry=new ModelGeometryOperations();
        using var clipped=geometry.clip_plane(topology,normal*(float)side,offset*(float)side);
        if(clipped.HasMeta("clip_plane_cap_complete")&&!clipped.GetMeta("clip_plane_cap_complete").AsBool())return null;
        int[] caps=clipped.GetMeta("clip_plane_faces",Array.Empty<int>()).AsInt32Array();
        using var half=geometry.remove_faces(clipped,caps) as KiwiModelMesh;
        if(half==null||half.faces.Count==0)return null;
        // Material slots cannot be renumbered here because the component's
        // per-surface overrides still refer to the original slot numbers.
        int[] materialOrder=half.materials.Distinct().OrderBy(value=>value).ToArray();
        if(materialOrder.Length==0||materialOrder.Any(index=>index<0||index>=source.GetSurfaceCount()))return null;
        using var shading=new ModelImportedShading();
        using var retained=shading.rebuild(source,half,half.smooth,sourceTopology:topology,allowRemovedFaces:true,preserveCornerNormals:true);
        if(retained==null||retained.GetSurfaceCount()!=materialOrder.Length)return null;
        using var noBisect=settings.Duplicate();noBisect["bisect"]=false;
        var result=MirrorCopies(retained,half,noBisect);
        if(result!=null)result.SetMeta("kiwi_modifier_local_surfaces",materialOrder);
        return result;
    }

    // Reconstruct each retained corner from the actual source edge and its
    // interpolation distance. Mapping within the original face preserves UV
    // seams and differently authored shape targets on coincident corners.
    private static ArrayMesh? MirrorCut(ArrayMesh source, KiwiModelMesh topology, Settings settings)
    {
        if(!settings.GetValueOrDefault("bisect",true).AsBool())return null;
        int rawAxis=settings.GetValueOrDefault("axis",0).AsInt32();
        Vector3 normal=Vector3.Zero;normal[Math.Clamp(rawAxis,0,2)]=1;
        if(rawAxis==3)
        {
            var custom=settings.GetValueOrDefault("plane_normal",Vector3.Right).AsVector3();
            normal=custom.IsFinite()&&custom.LengthSquared()>1e-8f?custom.Normalized():Vector3.Right;
        }
        float offset=settings.GetValueOrDefault("plane_offset",0.0).AsSingle();if(!float.IsFinite(offset))offset=0;
        using var meshOps=new ModelMeshOperations();var bounds=meshOps.bounds(topology);
        float side=normal.Dot(bounds.GetCenter())>=offset?-1:1;
        using var geometry=new ModelGeometryOperations();
        using var raw=geometry.ClipPlaneWithOrigins(topology,normal*side,offset*side);
        if(raw is not KiwiModelMesh clipped||!clipped.HasMeta("clip_source_vertices")||
           !clipped.GetMeta("clip_plane_cap_complete",false).AsBool())return null;
        int[] caps=clipped.GetMeta("clip_plane_faces",Array.Empty<int>()).AsInt32Array();
        using var half=geometry.remove_faces(clipped,caps) as KiwiModelMesh;
        if(half==null||half.faces.Count==0)return null;
        var capSet=new HashSet<int>(caps);
        var sourceFaces=clipped.GetMeta("clip_source_faces").AsInt32Array();
        if(sourceFaces.Length!=clipped.faces.Count)return null;
        int[] faceOrigins=Enumerable.Range(0,sourceFaces.Length).Where(index=>!capSet.Contains(index)).Select(index=>sourceFaces[index]).ToArray();
        if(faceOrigins.Length!=half.faces.Count||faceOrigins.Any(index=>index<0))return null;
        var clippedOrigins=clipped.GetMeta("clip_source_vertices").AsGodotArray<int[]>();
        if(clippedOrigins.Count!=clipped.vertices.Length)return null;
        var byPosition=new Dictionary<Vector3,int>();
        for(int index=0;index<clipped.vertices.Length;index++)
            if(!byPosition.TryAdd(clipped.vertices[index],index))return null;
        var vertexOrigins=new Godot.Collections.Array<int[]>();
        foreach(var point in half.vertices)
        {
            if(!byPosition.TryGetValue(point,out int index)||clippedOrigins[index].Length==0)return null;
            vertexOrigins.Add(clippedOrigins[index]);
        }
        int[] materialOrder=half.materials.Distinct().ToArray();
        if(materialOrder.Length==0||materialOrder.Any(index=>index<0||index>=source.GetSurfaceCount()))return null;
        var materials=new Godot.Collections.Array<Material>();
        for(int i=0;i<source.GetSurfaceCount();i++)materials.Add(source.SurfaceGetMaterial(i));
        using var rendered=half.render_mesh(materials);
        var corners=ModelExtrudedShapeOrigins.SubdivisionCorners(topology,half,source,rendered,faceOrigins,
            vertexOrigins,materialOrder,materials,interpolateEdges:true);
        if(corners==null)return null;
        var cutPositions=new HashSet<Vector3>();
        foreach(int index in clipped.GetMeta("clip_plane_vertices",Array.Empty<int>()).AsInt32Array())
        {
            if((uint)index>=(uint)clipped.vertices.Length)return null;
            cutPositions.Add(clipped.vertices[index]);
        }
        using var retained=ModelExtrudedShapeOrigins.RebuildSubdivisionShapes(source,rendered,materialOrder,corners,true,new Plane(normal,offset),cutPositions);
        if(retained==null)return null;
        for(int i=0;i<materialOrder.Length;i++)retained.SurfaceSetMaterial(i,source.SurfaceGetMaterial(materialOrder[i]));
        using var noBisect=settings.Duplicate();noBisect["bisect"]=false;
        var result=MirrorCopies(retained,half,noBisect);
        if(result!=null)result.SetMeta("kiwi_modifier_local_surfaces",materialOrder);
        return result;
    }

    private static ArrayMesh? ArrayCopies(ArrayMesh source, Settings settings, int axis, float amount, bool radial, Transform3D? reflection, HashSet<Vector3>? seam=null)
    {
        bool mirror=reflection.HasValue;
        int copies = mirror ? 2 : Math.Clamp(settings.GetValueOrDefault("count", 3).AsInt32(), 1, 64);
        axis = Math.Clamp(axis, 0, 2);
        Vector3 step = Vector3.Zero;
        step[axis] = amount;
        if (settings.GetValueOrDefault("custom_step_enabled", false).AsBool())
        {
            var custom = settings.GetValueOrDefault("custom_step", step).AsVector3();
            if (custom.IsFinite()) step = custom;
        }
        if (!step.IsFinite()) return null;
        var transforms = new Transform3D[copies];
        double sweep = Math.Clamp(settings.GetValueOrDefault("sweep_degrees", 360.0).AsDouble(), -360, 360);
        double phase = settings.GetValueOrDefault("phase_degrees", 0.0).AsDouble();
        if (!double.IsFinite(sweep)) sweep = 360;
        if (!double.IsFinite(phase)) phase = 0;
        bool includeEnd = settings.GetValueOrDefault("include_end", false).AsBool();
        bool rotateCopies = settings.GetValueOrDefault("rotate_copies", true).AsBool();
        Vector3 center = settings.GetValueOrDefault("center", Vector3.Zero).AsVector3();
        if (!center.IsFinite()) center = Vector3.Zero;
        Vector3 direction = Vector3.Zero; direction[axis] = 1;
        for (int copy = 0; copy < copies; copy++)
        {
            if (mirror) { transforms[copy]=copy==0?Transform3D.Identity:reflection!.Value; continue; }
            if (!radial) { transforms[copy] = new Transform3D(Basis.Identity, step * copy); continue; }
            double divisor = includeEnd && copies > 1 ? copies - 1 : copies;
            float angle = (float)Mathf.DegToRad(phase + sweep * copy / divisor);
            if (!float.IsFinite(angle)) return null;
            var basis = new Basis(direction, angle);
            Vector3 offset = axis != 0 ? Vector3.Right : Vector3.Forward;
            transforms[copy] = new Transform3D(rotateCopies ? basis : Basis.Identity, center + basis * (offset * amount - center));
            if (!transforms[copy].IsFinite()) return null;
        }
        long totalVertices = 0;
        for (int surface = 0; surface < source.GetSurfaceCount(); surface++)
        {
            totalVertices += (long)source.SurfaceGetArrayLen(surface) * copies;
            if (totalVertices > 600_000 || totalVertices * (source.GetBlendShapeCount() + 1L) > 1_000_000) return null;
        }
        static T[] Repeat<T>(T[] values, int copies)
        {
            var result = new T[checked(values.Length * copies)];
            for (int copy = 0; copy < copies; copy++) Array.Copy(values, 0, result, copy * values.Length, values.Length);
            return result;
        }
        static Variant RepeatChannel(Variant value, int vertices, int copies)
        {
            int length = value.VariantType switch
            {
                Variant.Type.PackedByteArray => value.AsByteArray().Length,
                Variant.Type.PackedInt32Array => value.AsInt32Array().Length,
                Variant.Type.PackedInt64Array => value.AsInt64Array().Length,
                Variant.Type.PackedFloat32Array => value.AsFloat32Array().Length,
                Variant.Type.PackedFloat64Array => value.AsFloat64Array().Length,
                Variant.Type.PackedVector2Array => value.AsVector2Array().Length,
                Variant.Type.PackedVector3Array => value.AsVector3Array().Length,
                Variant.Type.PackedVector4Array => value.AsVector4Array().Length,
                Variant.Type.PackedColorArray => value.AsColorArray().Length,
                _ => -1
            };
            if (vertices <= 0 || length <= 0 || length % vertices != 0) throw new ArgumentException("Invalid vertex channel.");
            return value.VariantType switch
            {
                Variant.Type.PackedByteArray => Variant.From(Repeat(value.AsByteArray(), copies)),
                Variant.Type.PackedInt32Array => Variant.From(Repeat(value.AsInt32Array(), copies)),
                Variant.Type.PackedInt64Array => Variant.From(Repeat(value.AsInt64Array(), copies)),
                Variant.Type.PackedFloat32Array => Variant.From(Repeat(value.AsFloat32Array(), copies)),
                Variant.Type.PackedFloat64Array => Variant.From(Repeat(value.AsFloat64Array(), copies)),
                Variant.Type.PackedVector2Array => Variant.From(Repeat(value.AsVector2Array(), copies)),
                Variant.Type.PackedVector3Array => Variant.From(Repeat(value.AsVector3Array(), copies)),
                Variant.Type.PackedVector4Array => Variant.From(Repeat(value.AsVector4Array(), copies)),
                Variant.Type.PackedColorArray => Variant.From(Repeat(value.AsColorArray(), copies)),
                _ => throw new ArgumentException("Unsupported vertex channel.")
            };
        }
        static int[] RepeatIndices(int[] indices, int vertices, int copies)
        {
            var result = new int[checked(indices.Length * copies)];
            for (int copy = 0; copy < copies; copy++)
                for (int i = 0; i < indices.Length; i++)
                {
                    if ((uint)indices[i] >= (uint)vertices) throw new ArgumentException("Invalid surface index.");
                    result[copy * indices.Length + i] = checked(indices[i] + copy * vertices);
                }
            return result;
        }
        var result = new ArrayMesh { BlendShapeMode = source.BlendShapeMode };
        try
        {
            for (int shape = 0; shape < source.GetBlendShapeCount(); shape++) result.AddBlendShape(source.GetBlendShapeName(shape));
            var serialized = source.Get("_surfaces");
            var surfaces = serialized.VariantType == Variant.Type.Array ? serialized.AsGodotArray() : null;
            for (int surface = 0; surface < source.GetSurfaceCount(); surface++)
            {
                using var original = source.SurfaceGetArrays(surface);
                if (mirror && source.SurfaceGetPrimitiveType(surface)!=Mesh.PrimitiveType.Triangles) throw new ArgumentException("Mirror requires triangle surfaces.");
                if (original.Count != (int)Mesh.ArrayType.Max || original[(int)Mesh.ArrayType.Vertex].VariantType != Variant.Type.PackedVector3Array)
                    throw new ArgumentException("Invalid surface arrays.");
                var basePositions=original[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                int vertices = basePositions.Length;
                if (vertices <= 0) throw new ArgumentException("Empty surface.");
                GArray DuplicateArrays(GArray sourceArrays, bool relativeShape, bool isShape)
                {
                    if (sourceArrays.Count != (int)Mesh.ArrayType.Max) throw new ArgumentException("Invalid shape arrays.");
                    var output = sourceArrays.Duplicate();
                    for (int channel = 0; channel < output.Count; channel++)
                    {
                        var value = sourceArrays[channel];
                        if (value.VariantType == Variant.Type.Nil) continue;
                        if (channel == (int)Mesh.ArrayType.Index)
                        {
                            if (value.VariantType != Variant.Type.PackedInt32Array) throw new ArgumentException("Invalid index channel.");
                            var indices=RepeatIndices(value.AsInt32Array(), vertices, copies);
                            if(mirror)
                            {
                                if(indices.Length%6!=0)throw new ArgumentException("Invalid triangle indices.");
                                for(int i=indices.Length/2;i<indices.Length;i+=3)(indices[i+1],indices[i+2])=(indices[i+2],indices[i+1]);
                            }
                            output[channel] = indices;
                        }
                        else if (channel == (int)Mesh.ArrayType.Vertex)
                        {
                            if (value.VariantType != Variant.Type.PackedVector3Array) throw new ArgumentException("Invalid vertex positions.");
                            var positions = value.AsVector3Array();
                            if (positions.Length != vertices) throw new ArgumentException("Mismatched vertex positions.");
                            var expanded = Repeat(positions, copies);
                            for (int copy = 0; copy < copies; copy++)
                                for (int i = 0; i < vertices; i++)
                                {
                                    int at = copy * vertices + i;
                                    expanded[at] = relativeShape ? transforms[copy].Basis * expanded[at] : transforms[copy] * expanded[at];
                                    // The topology weld retains the first side's
                                    // position, so keep its corresponding shape
                                    // value exactly on both render corners too.
                                    if(mirror && copy==1 && seam!=null && seam.Contains(basePositions[i]))
                                        expanded[at]=isShape?positions[i]:basePositions[i];
                                    if (!expanded[at].IsFinite()) throw new ArgumentException("Invalid array position.");
                                }
                            output[channel] = expanded;
                        }
                        else if ((radial || mirror) && channel == (int)Mesh.ArrayType.Normal)
                        {
                            if (value.VariantType != Variant.Type.PackedVector3Array) throw new ArgumentException("Invalid normals.");
                            var normals = value.AsVector3Array();
                            if (normals.Length != vertices) throw new ArgumentException("Mismatched normals.");
                            var expanded = Repeat(normals, copies);
                            for (int copy = 0; copy < copies; copy++) for (int i = 0; i < vertices; i++)
                            {
                                int at = copy * vertices + i; expanded[at] = transforms[copy].Basis * expanded[at];
                                if (!expanded[at].IsFinite()) throw new ArgumentException("Invalid array normal.");
                            }
                            output[channel] = expanded;
                        }
                        else if ((radial || mirror) && channel == (int)Mesh.ArrayType.Tangent)
                        {
                            if (value.VariantType != Variant.Type.PackedFloat32Array) throw new ArgumentException("Invalid tangents.");
                            var tangents = value.AsFloat32Array();
                            if (tangents.Length != vertices * 4) throw new ArgumentException("Mismatched tangents.");
                            var expanded = Repeat(tangents, copies);
                            for (int copy = 0; copy < copies; copy++) for (int i = 0; i < vertices; i++)
                            {
                                int at = copy * vertices + i; var tangent = transforms[copy].Basis * Tangent(expanded, at);
                                if (!tangent.IsFinite()) throw new ArgumentException("Invalid array tangent.");
                                PutTangent(expanded, at, tangent);
                                if(mirror && copy==1)expanded[at*4+3] = -expanded[at*4+3];
                            }
                            output[channel] = expanded;
                        }
                        else output[channel] = RepeatChannel(value, vertices, copies);
                    }
                    return output;
                }
                using var arrays = DuplicateArrays(original, false, false);
                if(mirror && original[(int)Mesh.ArrayType.Index].VariantType==Variant.Type.Nil)
                {
                    if(vertices%3!=0)throw new ArgumentException("Invalid unindexed triangle surface.");
                    var indices=new int[vertices*2];
                    for(int i=0;i<vertices;i++)indices[i]=i;
                    for(int i=0;i<vertices;i+=3){indices[vertices+i]=vertices+i;indices[vertices+i+1]=vertices+i+2;indices[vertices+i+2]=vertices+i+1;}
                    arrays[(int)Mesh.ArrayType.Index]=indices;
                }
                var originals = source.SurfaceGetBlendShapeArrays(surface);
                if (originals.Count != source.GetBlendShapeCount()) throw new ArgumentException("Mismatched shape targets.");
                var shapes = new Godot.Collections.Array<GArray>();
                foreach (var shape in originals) shapes.Add(DuplicateArrays(shape, source.BlendShapeMode == Mesh.BlendShapeMode.Relative, true));
                using var lods = RigBindingGeometry.SurfaceLods(source, surfaces, surface, vertices);
                foreach (Variant distance in lods.Keys)
                {
                    var indices=RepeatIndices(lods[distance].AsInt32Array(), vertices, copies);
                    if(mirror)
                    {
                        if(indices.Length%6!=0)throw new ArgumentException("Invalid LOD triangle indices.");
                        for(int i=indices.Length/2;i<indices.Length;i+=3)(indices[i+1],indices[i+2])=(indices[i+2],indices[i+1]);
                    }
                    lods[distance]=indices;
                }
                result.AddSurfaceFromArrays(source.SurfaceGetPrimitiveType(surface), arrays, shapes, lods, source.SurfaceGetFormat(surface));
                if (result.GetSurfaceCount() != surface + 1) throw new ArgumentException("Could not create array surface.");
                result.SurfaceSetMaterial(surface, source.SurfaceGetMaterial(surface));
                result.SurfaceSetName(surface, source.SurfaceGetName(surface));
            }
            return result;
        }
        catch (Exception error) { GD.PushWarning("Could not preserve shape targets in array: " + error.Message); result.Dispose(); return null; }
    }

    private static ArrayMesh? DeformMesh(ArrayMesh source, string kind, int axis, float amount, Aabb bounds)
    {
        // Godot packs shape normals/tangents as unit directions even in
        // relative mode, so an arbitrary deformed direction delta cannot be
        // represented faithfully. Refuse that conversion instead of baking
        // incorrect shading into the imported targets.
        if (HasRelativeDirections(source)) return null;
        var result = new ArrayMesh { BlendShapeMode = source.BlendShapeMode };
        try
        {
            for (int i = 0; i < source.GetBlendShapeCount(); i++) result.AddBlendShape(source.GetBlendShapeName(i));
            var serialized = source.Get("_surfaces");
            var surfaces = serialized.VariantType == Variant.Type.Array ? serialized.AsGodotArray() : null;
            for (int surface = 0; surface < source.GetSurfaceCount(); surface++)
            {
                using var original = source.SurfaceGetArrays(surface);
                if (original.Count != (int)Mesh.ArrayType.Max || original[(int)Mesh.ArrayType.Vertex].VariantType != Variant.Type.PackedVector3Array)
                { result.Dispose(); return null; }
                Vector3[] vertices = original[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                Vector3[] normals = original[(int)Mesh.ArrayType.Normal].VariantType == Variant.Type.PackedVector3Array
                    ? original[(int)Mesh.ArrayType.Normal].AsVector3Array() : Array.Empty<Vector3>();
                float[] tangents = original[(int)Mesh.ArrayType.Tangent].VariantType == Variant.Type.PackedFloat32Array
                    ? original[(int)Mesh.ArrayType.Tangent].AsFloat32Array() : Array.Empty<float>();
                if ((normals.Length != 0 && normals.Length != vertices.Length) ||
                    (tangents.Length != 0 && tangents.Length != vertices.Length * 4)) { result.Dispose(); return null; }
                var arrays = original.Duplicate(true);
                var changedVertices = new Vector3[vertices.Length];
                var changedNormals = new Vector3[normals.Length];
                var changedTangents = (float[])tangents.Clone();
                for (int i = 0; i < vertices.Length; i++)
                {
                    if (!vertices[i].IsFinite()) { result.Dispose(); return null; }
                    changedVertices[i] = ModelModifiers.DeformPosition(kind, vertices[i], axis, amount, bounds);
                    if (!changedVertices[i].IsFinite()) { result.Dispose(); return null; }
                    if (normals.Length > 0)
                    {
                        if (!normals[i].IsFinite()) { result.Dispose(); return null; }
                        changedNormals[i] = ModelModifiers.DeformNormal(kind, vertices[i], normals[i], axis, amount, bounds);
                        if (!changedNormals[i].IsFinite()) { result.Dispose(); return null; }
                    }
                    if (tangents.Length > 0)
                    {
                        var tangent = ModelModifiers.DeformTangent(kind, vertices[i], Tangent(tangents, i), axis, amount, bounds);
                        if (!tangent.IsFinite() || tangent.IsZeroApprox()) { result.Dispose(); return null; }
                        PutTangent(changedTangents, i, tangent.Normalized());
                    }
                }
                arrays[(int)Mesh.ArrayType.Vertex] = changedVertices;
                if (normals.Length > 0) arrays[(int)Mesh.ArrayType.Normal] = changedNormals;
                if (tangents.Length > 0) arrays[(int)Mesh.ArrayType.Tangent] = changedTangents;
                var shapes = new Godot.Collections.Array<GArray>();
                var originalShapes = source.SurfaceGetBlendShapeArrays(surface);
                if (originalShapes.Count != source.GetBlendShapeCount()) { result.Dispose(); return null; }
                bool relative = source.BlendShapeMode == Mesh.BlendShapeMode.Relative;
                foreach (var originalShape in originalShapes)
                {
                    var shape = originalShape.Duplicate(true);
                    var shapeVertices = shape[(int)Mesh.ArrayType.Vertex].VariantType == Variant.Type.PackedVector3Array
                        ? shape[(int)Mesh.ArrayType.Vertex].AsVector3Array() : Array.Empty<Vector3>();
                    var shapeNormals = shape[(int)Mesh.ArrayType.Normal].VariantType == Variant.Type.PackedVector3Array
                        ? shape[(int)Mesh.ArrayType.Normal].AsVector3Array() : Array.Empty<Vector3>();
                    var shapeTangents = shape[(int)Mesh.ArrayType.Tangent].VariantType == Variant.Type.PackedFloat32Array
                        ? shape[(int)Mesh.ArrayType.Tangent].AsFloat32Array() : Array.Empty<float>();
                    if ((shapeVertices.Length != 0 && shapeVertices.Length != vertices.Length) ||
                        (shapeNormals.Length != 0 && (shapeNormals.Length != vertices.Length || normals.Length != vertices.Length)) ||
                        (shapeTangents.Length != 0 && (shapeTangents.Length != vertices.Length * 4 || tangents.Length != vertices.Length * 4)))
                    { result.Dispose(); return null; }
                    for (int i = 0; i < vertices.Length; i++)
                    {
                        Vector3 position = shapeVertices.Length == 0 ? vertices[i] : relative ? vertices[i] + shapeVertices[i] : shapeVertices[i];
                        if (!position.IsFinite()) { result.Dispose(); return null; }
                        if (shapeVertices.Length > 0)
                        {
                            Vector3 value = ModelModifiers.DeformPosition(kind, position, axis, amount, bounds);
                            shapeVertices[i] = relative ? value - changedVertices[i] : value;
                        }
                        if (shapeNormals.Length > 0)
                        {
                            Vector3 normal = relative ? normals[i] + shapeNormals[i] : shapeNormals[i];
                            if (!normal.IsFinite()) { result.Dispose(); return null; }
                            Vector3 value = ModelModifiers.DeformNormal(kind, position, normal, axis, amount, bounds);
                            if (!value.IsFinite()) { result.Dispose(); return null; }
                            shapeNormals[i] = relative ? value - changedNormals[i] : value;
                        }
                        if (shapeTangents.Length > 0)
                        {
                            Vector3 tangent = Tangent(shapeTangents, i);
                            if (relative) tangent += Tangent(tangents, i);
                            tangent = ModelModifiers.DeformTangent(kind, position, tangent, axis, amount, bounds);
                            if (!tangent.IsFinite() || tangent.IsZeroApprox()) { result.Dispose(); return null; }
                            tangent = tangent.Normalized();
                            PutTangent(shapeTangents, i, relative ? tangent - Tangent(changedTangents, i) : tangent);
                        }
                    }
                    if (shapeVertices.Length > 0) shape[(int)Mesh.ArrayType.Vertex] = shapeVertices;
                    if (shapeNormals.Length > 0) shape[(int)Mesh.ArrayType.Normal] = shapeNormals;
                    if (shapeTangents.Length > 0) shape[(int)Mesh.ArrayType.Tangent] = shapeTangents;
                    shapes.Add(shape);
                }
                using var lods = RigBindingGeometry.SurfaceLods(source, surfaces, surface, vertices.Length);
                result.AddSurfaceFromArrays(source.SurfaceGetPrimitiveType(surface), arrays, shapes, lods, source.SurfaceGetFormat(surface));
                if (result.GetSurfaceCount() != surface + 1) { result.Dispose(); return null; }
                result.SurfaceSetMaterial(surface, source.SurfaceGetMaterial(surface));
                result.SurfaceSetName(surface, source.SurfaceGetName(surface));
            }
            return result;
        }
        catch (Exception error) { GD.PushWarning("Could not deform imported shape targets: " + error.Message); result.Dispose(); return null; }
    }
}
