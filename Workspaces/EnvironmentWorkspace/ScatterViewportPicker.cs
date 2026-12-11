using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

internal static class ScatterViewportPicker
{
    private readonly record struct Candidate(Mesh Mesh,Transform3D Pose,string Id,float Near);
    internal static bool RayBox(Aabb box,Vector3 origin,Vector3 direction,float limit,out float near)
    {
        near=0;float far=limit;
        for(int axis=0;axis<3;axis++)
        {
            if(Math.Abs(direction[axis])<1e-12f)
            {if(origin[axis]<box.Position[axis]||origin[axis]>box.End[axis])return false;continue;}
            float a=(box.Position[axis]-origin[axis])/direction[axis],b=(box.End[axis]-origin[axis])/direction[axis];
            near=Math.Max(near,Math.Min(a,b));far=Math.Min(far,Math.Max(a,b));
            if(near>far)return false;
        }
        return far>=0&&near<=limit;
    }

    // Only the rendered native batches of the chosen layer participate; no
    // per-instance nodes, colliders or persistent triangle copies are required.
    internal static string Pick(Node3D layer,Vector3 origin,Vector3 direction,Vector3 camera,float maximum)
    {
        if(!layer.IsVisibleInTree()||!origin.IsFinite()||!direction.IsFinite()||direction.IsZeroApprox()||maximum<=0)return "";
        direction=direction.Normalized();
        var candidates=new List<Candidate>();
        foreach(var batch in layer.GetChildren().OfType<MultiMeshInstance3D>())
        {
            if(!batch.IsVisibleInTree()||batch.Multimesh is not { } instances||instances.Mesh is not { } mesh||
                !batch.HasMeta("kiwi_scatter_ids"))continue;
            var ids=batch.GetMeta("kiwi_scatter_ids").AsStringArray();
            int count=instances.VisibleInstanceCount<0?instances.InstanceCount:Math.Min(instances.InstanceCount,instances.VisibleInstanceCount);
            if(count==0||ids.Length==0)continue;
            var bounds=batch.GlobalTransform*batch.GetAabb();
            if(batch.VisibilityRangeEnd>0&&camera.DistanceTo(bounds.GetCenter())>batch.VisibilityRangeEnd+batch.VisibilityRangeEndMargin)continue;
            if(!RayBox(bounds,origin,direction,maximum,out _))continue;
            var meshBounds=mesh.GetAabb();var global=batch.GlobalTransform;
            for(int i=0;i<Math.Min(count,ids.Length);i++)
            {
                if(ids[i].Length==0)continue;
                var pose=global*instances.GetInstanceTransform(i);
                if(!pose.IsFinite()||Math.Abs(pose.Basis.Determinant())<1e-8f)continue;
                var inverse=pose.AffineInverse();
                if(RayBox(meshBounds,inverse*origin,inverse.Basis*direction,maximum,out float near))
                    candidates.Add(new Candidate(mesh,pose,ids[i],near));
            }
        }
        var cache=new Dictionary<ulong,TriangleMesh?>();
        string best="";float distance=maximum;
        try
        {
            foreach(var item in candidates.OrderBy(item=>item.Near))
            {
                if(item.Near>distance)break;
                ulong key=item.Mesh.GetInstanceId();
                if(!cache.TryGetValue(key,out var triangles))cache[key]=triangles=item.Mesh.GenerateTriangleMesh();
                if(triangles==null)continue;
                var inverse=item.Pose.AffineInverse();
                using var hit=triangles.IntersectRay(inverse*origin,(inverse.Basis*direction).Normalized());
                if(hit.Count==0)continue;
                var world=item.Pose*hit["position"].AsVector3();
                float depth=(world-origin).Dot(direction);
                if(depth<0||depth>distance)continue;
                best=item.Id;distance=depth;
            }
        }
        finally{foreach(var triangle in cache.Values)triangle?.Dispose();}
        return best;
    }
}
