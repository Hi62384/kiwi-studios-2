using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings=Godot.Collections.Dictionary;

// An arc-length parameterization of the actual editable road centerline.
// Resampling preserves every control corner and bounds the split-source budget.
internal sealed class RoadInterchangePath
{
    internal readonly Vector3[] Points;
    internal readonly float[] Arc;
    internal float Length=>Arc[^1];
    internal static Vector2 Xz(Vector3 p)=>new(p.X,p.Z);
    internal RoadInterchangePath(Vector3[] points)
    {
        Points=points;Arc=new float[points.Length];
        for(int i=1;i<points.Length;i++)Arc[i]=Arc[i-1]+Xz(points[i]-points[i-1]).Length();
    }
    internal static RoadInterchangePath? Create(Settings road,RoadGeometryOperations geometry)
    {
        var controls=road["points"].AsVector3Array();
        if(controls.Length<2||controls.Length>512)return null;
        bool linear=road.GetValueOrDefault("linear_profile",false).AsBool();
        long count=1;
        for(int i=1;i<controls.Length;i++)
        {
            double length=Xz(controls[i]-controls[i-1]).Length();
            if(!double.IsFinite(length)||length>3072)return null;
            count+=Math.Max(1,(int)Math.Ceiling(length/2));
            if(count>1530)return null;
        }
        var samples=linear||controls.Length==2?controls:geometry.sample(controls,2);
        var result=new List<Vector3>{samples[0]};
        for(int i=1;i<samples.Length;i++)
        {
            var a=samples[i-1];var b=samples[i];float length=Xz(b-a).Length();
            if(length<.0001f){if(Math.Abs(a.Y-b.Y)>.001f)return null;continue;}
            int steps=Math.Max(1,Mathf.CeilToInt(length/2));
            if(result.Count+steps>1530)return null;
            for(int j=1;j<=steps;j++)result.Add(a.Lerp(b,j/(float)steps));
        }
        return result.Count>=2?new RoadInterchangePath(result.ToArray()):null;
    }
    internal Vector3 At(float distance)
    {
        distance=Math.Clamp(distance,0,Length);
        int high=Array.BinarySearch(Arc,distance);
        if(high>=0)return Points[high];
        high=Math.Clamp(~high,1,Points.Length-1);
        return Points[high-1].Lerp(Points[high],(distance-Arc[high-1])/Math.Max(.0001f,Arc[high]-Arc[high-1]));
    }
    internal Vector2 Tangent(float distance)=>Xz(At(distance+1)-At(distance-1)).Normalized();
    internal Vector3[] Slice(float start,float end)
    {
        var points=new List<Vector3>{At(start)};
        for(int i=1;i<Points.Length-1;i++)
            if(Arc[i]>start+.001f&&Arc[i]<end-.001f)points.Add(Points[i]);
        points.Add(At(end));
        // Avoid flooding the editable spline with redundant collinear vertices.
        var clean=new List<Vector3>{points[0]};
        for(int i=1;i<points.Count-1;i++)
        {
            var previous=clean[^1];var current=points[i];var next=points[i+1];
            var direction=next-previous;float length=direction.LengthSquared();
            float t=length>.000001f?Math.Clamp((current-previous).Dot(direction)/length,0,1):0;
            if(length>.000001f&&previous.Lerp(next,t).DistanceSquaredTo(current)<.00000025f)continue;
            clean.Add(current);
        }
        clean.Add(points[^1]);return clean.ToArray();
    }
    internal static bool SingleCrossing(RoadInterchangePath a,RoadInterchangePath b,out float atA,out float atB,out Vector2 center)
    {
        atA=atB=0;center=default;bool found=false;
        for(int i=1;i<a.Points.Length;i++)for(int j=1;j<b.Points.Length;j++)
        {
            var a0=Xz(a.Points[i-1]);var a1=Xz(a.Points[i]);var b0=Xz(b.Points[j-1]);var b1=Xz(b.Points[j]);
            if(!new Rect2(a0,Vector2.Zero).Expand(a1).Grow(.001f).Intersects(new Rect2(b0,Vector2.Zero).Expand(b1),true))continue;
            var cross=Geometry2D.SegmentIntersectsSegment(a0,a1,b0,b1);
            if(cross.VariantType!=Variant.Type.Vector2)
            {
                if(RoadRouteCrossings.CollinearOverlap(a0,a1,b0,b1,out _))return false;
                continue;
            }
            var position=cross.AsVector2();
            float one=a.Arc[i-1]+a0.DistanceTo(position),two=b.Arc[j-1]+b0.DistanceTo(position);
            if(found&&(Math.Abs(one-atA)>.02f||Math.Abs(two-atB)>.02f))return false;
            found=true;atA=one;atB=two;center=position;
        }
        return found;
    }
    internal static double Distance3D(Vector3[] points)
    {double length=0;for(int i=1;i<points.Length;i++)length+=points[i-1].DistanceTo(points[i]);return length;}
}
