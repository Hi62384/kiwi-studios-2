using Godot;
using System;
using System.Collections.Generic;

/// <summary>Bounded correspondence of a single mesh's two historical poses.</summary>
internal sealed class FogMeshSurfaceMotion
{
    internal const int MaximumCellQueries = 8192;
    private const int MaximumTriangleTests = 256;
    private readonly Vector3[] _current, _previous;
    private readonly int[] _indices;
    private readonly ModelNearestSurface _surface;
    private FogMeshSurfaceMotion(Vector3[] current, Vector3[] previous, int[] indices, ModelNearestSurface surface)
    { _current = current; _previous = previous; _indices = indices; _surface = surface; }

    internal static FogMeshSurfaceMotion? Create(ArrayMesh current, Transform3D currentToLocal,
        ArrayMesh previous, Transform3D previousToLocal)
    {
        int surfaces = current.GetSurfaceCount();
        if (surfaces is < 1 or > 64 || surfaces != previous.GetSurfaceCount() ||
            !RigBindingGeometry.ValidTransform(currentToLocal) || !RigBindingGeometry.ValidTransform(previousToLocal)) return null;
        long vertices = 0, corners = 0;
        for (int s = 0; s < surfaces; s++)
        {
            int v = current.SurfaceGetArrayLen(s), i = current.SurfaceGetArrayIndexLen(s);
            if (v != previous.SurfaceGetArrayLen(s) || i != previous.SurfaceGetArrayIndexLen(s) ||
                current.SurfaceGetPrimitiveType(s) != Mesh.PrimitiveType.Triangles ||
                previous.SurfaceGetPrimitiveType(s) != Mesh.PrimitiveType.Triangles || v < 3) return null;
            int count = i > 0 ? i : v;
            if (count < 3 || count % 3 != 0) return null;
            vertices += v; corners += count;
            if (vertices > 30_000 || corners > 30_000) return null;
        }
        var now = new List<Vector3>((int)vertices);
        var old = new List<Vector3>((int)vertices);
        var indices = new List<int>((int)corners);
        for (int s = 0; s < surfaces; s++)
        {
            using var a = current.SurfaceGetArrays(s);
            using var b = previous.SurfaceGetArrays(s);
            var points = a[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var prior = b[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            if (points.Length != prior.Length || points.Length != current.SurfaceGetArrayLen(s)) return null;
            var ia = a[(int)Mesh.ArrayType.Index].VariantType == Variant.Type.Nil ? Array.Empty<int>() :
                a[(int)Mesh.ArrayType.Index].AsInt32Array();
            var ib = b[(int)Mesh.ArrayType.Index].VariantType == Variant.Type.Nil ? Array.Empty<int>() :
                b[(int)Mesh.ArrayType.Index].AsInt32Array();
            if (!ia.AsSpan().SequenceEqual(ib)) return null;
            int offset = now.Count;
            for (int i = 0; i < points.Length; i++)
            {
                var p = currentToLocal * points[i]; var q = previousToLocal * prior[i];
                if (!p.IsFinite() || !q.IsFinite()) return null;
                now.Add(p); old.Add(q);
            }
            int count = ia.Length > 0 ? ia.Length : points.Length;
            for (int i = 0; i < count; i++)
            {
                int index = ia.Length > 0 ? ia[i] : i;
                if ((uint)index >= (uint)points.Length) return null;
                indices.Add(offset + index);
            }
        }
        var aPoints = now.ToArray(); var bPoints = old.ToArray(); var triangles = indices.ToArray();
        var surface = ModelNearestSurface.CreateIndexedTriangles(aPoints, triangles);
        return surface == null ? null : new FogMeshSurfaceMotion(aPoints,bPoints,triangles,surface);
    }

    private static double Dot(Vector3 a, Vector3 b) => (double)a.X*b.X + (double)a.Y*b.Y + (double)a.Z*b.Z;

    internal bool TryVelocity(Vector3 point, float motion, out Vector3 speed)
    {
        speed = Vector3.Zero;
        if (!point.IsFinite() || !float.IsFinite(motion) || motion <= 0 ||
            !_surface.Find(point, Vector3.Zero, float.MaxValue, 0, out var hit, MaximumTriangleTests)) return false;
        int index = hit.Index * 3;
        int a = _indices[index], b = _indices[index+1], c = _indices[index+2];
        var u = _current[b]-_current[a]; var v = _current[c]-_current[a]; var q = hit.Position-_current[a];
        double uu = Dot(u,u), vv = Dot(v,v), uv = Dot(u,v), det = uu*vv-uv*uv;
        if (!double.IsFinite(det) || det <= uu*vv*1e-12) return false;
        double beta = (Dot(q,u)*vv-Dot(q,v)*uv)/det;
        double gamma = (Dot(q,v)*uu-Dot(q,u)*uv)/det;
        double alpha = Math.Clamp(1-beta-gamma,0,1);
        beta = Math.Clamp(beta,0,1); gamma = Math.Clamp(gamma,0,1);
        double total = alpha+beta+gamma;
        if (!double.IsFinite(total) || total <= 0) return false;
        // Interpolate the displacement directly, avoiding cancellation of
        // two independently reconstructed surface positions.
        speed = ((_current[a]-_previous[a])*(float)(alpha/total) +
            (_current[b]-_previous[b])*(float)(beta/total) +
            (_current[c]-_previous[c])*(float)(gamma/total))*motion;
        return speed.IsFinite();
    }
}
