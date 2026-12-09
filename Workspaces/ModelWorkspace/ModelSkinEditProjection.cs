using Godot;
using System;
using System.Linq;

// Maps editable component-local vertices to their currently displayed skin
// positions and back. It is prepared once per gesture so direct transforms
// can preserve both the authored rest mesh and the displayed pose.
internal sealed class ModelSkinEditProjection
{
    internal const int MaximumVertices = 100_000;
    private readonly Transform3D[] _forward, _inverse;
    private readonly Vector3[]? _offsets;
    private ModelSkinEditProjection(Transform3D[] forward, Transform3D[] inverse, Vector3[]? offsets)
    { _forward=forward; _inverse=inverse; _offsets=offsets; }
    internal int Count => _forward.Length;

    internal static bool TryCreate(KiwiRigBinding binding, Skeleton3D skeleton, Skin skin,
        Transform3D rigWorld, Transform3D componentWorld, Vector3[] vertices, float[] shapeWeights,
        out ModelSkinEditProjection? projection)
    {
        projection=null;
        if (binding.rigid_bone_id.Length != 0 || binding.source_mesh is not ArrayMesh source ||
            vertices.Length == 0 || vertices.Length > MaximumVertices ||
            shapeWeights.Length != source.GetBlendShapeCount() ||
            !RigBindingGeometry.ValidTransform(rigWorld) || !RigBindingGeometry.ValidTransform(componentWorld)) return false;
        var positions=new System.Collections.Generic.HashSet<Vector3>();
        foreach(var vertex in vertices){if(!vertex.IsFinite())return false;positions.Add(vertex);}
        if (!ModelViewportInput.ProjectionSkinFramesByPosition(binding, skeleton, skin, positions, out var mapped)) return false;
        System.Collections.Generic.Dictionary<Vector3,Vector3>? offsets=null;
        if (shapeWeights.Any(value => value != 0) &&
            !ModelViewportInput.ProjectionBlendOffsetsByPosition(source, positions, shapeWeights, out offsets)) return false;
        var forward=new Transform3D[vertices.Length]; var inverse=new Transform3D[vertices.Length];
        // Most skin edits have no active blend shapes. Avoid allocating a full
        // zero-filled offset array for every gesture in that common case.
        var shapeOffsets=offsets == null ? null : new Vector3[vertices.Length];
        Transform3D rigToComponent=componentWorld.AffineInverse()*rigWorld;
        for(int index=0;index<vertices.Length;index++)
        {
            if(!mapped.TryGetValue(vertices[index],out var frame)) return false;
            forward[index]=rigToComponent*frame;
            if(!RigBindingGeometry.ValidTransform(forward[index])) return false;
            inverse[index]=forward[index].AffineInverse();
            if(!inverse[index].IsFinite()) return false;
            Vector3 shapeOffset=Vector3.Zero;
            if(offsets!=null && !offsets.TryGetValue(vertices[index],out shapeOffset)) return false;
            if(shapeOffsets!=null)shapeOffsets[index]=shapeOffset;
            Vector3 displayed=forward[index]*(vertices[index]+shapeOffset);
            if(!displayed.IsFinite()) return false;
        }
        projection=new ModelSkinEditProjection(forward,inverse,shapeOffsets);
        return true;
    }

    internal bool Display(Vector3[] rest, out Vector3[] displayed)
    {
        displayed=Array.Empty<Vector3>();
        if(rest.Length!=Count)return false;
        var result=new Vector3[rest.Length];
        for(int index=0;index<rest.Length;index++)
        {
            result[index]=_forward[index]*(rest[index]+(_offsets?[index] ?? Vector3.Zero));
            if(!result[index].IsFinite())return false;
        }
        displayed=result;return true;
    }

    // New extrusion vertices inherit their source vertex's skin frame and
    // shape offset. Use explicit indices so coincident points do not get
    // assigned the wrong bone weights.
    internal bool DisplayOrigins(Vector3[] rest, int[] origins, out Vector3[] displayed)
    {
        displayed=Array.Empty<Vector3>();
        if(rest.Length!=origins.Length)return false;
        var result=new Vector3[rest.Length];
        for(int index=0;index<rest.Length;index++)
        {
            int origin=origins[index];
            if((uint)origin>=(uint)Count)return false;
            result[index]=_forward[origin]*(rest[index]+(_offsets?[origin] ?? Vector3.Zero));
            if(!result[index].IsFinite())return false;
        }
        displayed=result;return true;
    }

    internal bool DisplayDelta(int index, Vector3 restDelta, out Vector3 displayedDelta)
    {
        displayedDelta=Vector3.Zero;
        if((uint)index>=(uint)Count || !restDelta.IsFinite())return false;
        displayedDelta=_forward[index].Basis*restDelta;
        return displayedDelta.IsFinite();
    }

    internal bool TransformNormals(KiwiModelMesh topology, int[]? origins,
        out Godot.Collections.Array<Vector3[]> transformed)
    {
        transformed=new Godot.Collections.Array<Vector3[]>();
        if(topology.corner_normals.Count==0)return true;
        if(topology.corner_normals.Count!=topology.faces.Count ||
            (origins!=null && origins.Length!=topology.vertices.Length))return false;
        for(int face=0;face<topology.faces.Count;face++)
        {
            var indices=topology.faces[face];var source=topology.corner_normals[face];
            if(source.Length!=indices.Length)return false;
            var normals=new Vector3[source.Length];
            for(int corner=0;corner<source.Length;corner++)
            {
                int vertex=indices[corner];
                if((uint)vertex>=(uint)topology.vertices.Length)return false;
                int origin=origins==null?vertex:origins[vertex];
                if((uint)origin>=(uint)Count || !source[corner].IsFinite())return false;
                if(source[corner]==Vector3.Zero)continue;
                Vector3 direction=_inverse[origin].Basis.Transposed()*source[corner];
                double length=Math.Sqrt((double)direction.X*direction.X+(double)direction.Y*direction.Y+(double)direction.Z*direction.Z);
                if(!double.IsFinite(length) || length<=0)return false;
                normals[corner]=new Vector3((float)(direction.X/length),(float)(direction.Y/length),(float)(direction.Z/length));
                if(!normals[corner].IsFinite())return false;
            }
            transformed.Add(normals);
        }
        return true;
    }

    internal bool RestPosition(int index, Vector3 displayed, out Vector3 result)
    {
        result=Vector3.Zero;
        if((uint)index>=(uint)Count || !displayed.IsFinite())return false;
        result=_inverse[index]*displayed-(_offsets?[index] ?? Vector3.Zero);
        return result.IsFinite();
    }
}
