using Godot;
using System;
using System.Collections.Generic;

// Bounded segment-level sweep of road widths and vertical intervals. Used by
// interchange planning and world diagnostics; no scene nodes or mesh allocation.
internal static class RoadSweptClearance
{
    internal readonly record struct Contact(int A,int B,Vector2 OnA,Vector2 OnB,float Gap,float MinA,float MaxA,float MinB,float MaxB)
    {
        internal float Above=>MinA-MaxB;
        internal float Below=>MinB-MaxA;
    }
    internal static Rect2 Bounds(Vector3 a,Vector3 b)=>new Rect2(RoadInterchangePath.Xz(a),Vector2.Zero).Expand(RoadInterchangePath.Xz(b));
    internal static Contact Closest(Vector3 a0,Vector3 a1,Vector3 b0,Vector3 b1,int ai,int bi)
    {
        var a=RoadInterchangePath.Xz(a0);var ae=RoadInterchangePath.Xz(a1);var b=RoadInterchangePath.Xz(b0);var be=RoadInterchangePath.Xz(b1);
        var onA=a;var onB=b;float gap=float.PositiveInfinity;
        void Consider(Vector2 one,Vector2 two)
        {float distance=one.DistanceSquaredTo(two);if(distance<gap){gap=distance;onA=one;onB=two;}}
        var cross=Geometry2D.SegmentIntersectsSegment(a,ae,b,be);
        if(cross.VariantType==Variant.Type.Vector2)Consider(cross.AsVector2(),cross.AsVector2());
        else
        {
            Consider(a,Geometry2D.GetClosestPointToSegment(a,b,be));Consider(ae,Geometry2D.GetClosestPointToSegment(ae,b,be));
            Consider(Geometry2D.GetClosestPointToSegment(b,a,ae),b);Consider(Geometry2D.GetClosestPointToSegment(be,a,ae),be);
        }
        return new(ai,bi,onA,onB,Mathf.Sqrt(gap),Math.Min(a0.Y,a1.Y),Math.Max(a0.Y,a1.Y),Math.Min(b0.Y,b1.Y),Math.Max(b0.Y,b1.Y));
    }
    internal static IEnumerable<Contact> Contacts(Vector3[] a,Vector3[] b,float combinedHalf,Func<bool>? cancelled=null)
    {
        using var index=new WorldSpatialIndex();index.cell_size=16;
        for(int j=1;j<b.Length;j++)index.add(Bounds(b[j-1],b[j]),j);
        int examined=0;
        for(int i=1;i<a.Length;i++)
        {
            if(cancelled?.Invoke()==true)yield break;
            using var candidates=index.query(Bounds(a[i-1],a[i]).Grow(combinedHalf));
            foreach(var value in candidates)
            {
                if(++examined>250000)throw new InvalidOperationException("Road clearance scan exceeded its segment budget.");
                int j=value.AsInt32();
                var contact=Closest(a[i-1],a[i],b[j-1],b[j],i,j);
                if(contact.Gap<=combinedHalf)yield return contact;
            }
        }
    }
}
