using Godot;
using System;
using System.Collections.Generic;

// A deterministic permutation of implicit cells. No allocated grid, even for
// huge authored regions. Candidate identity is the cell, not its acceptance.
internal sealed class ScatterCandidateGrid
{
    private readonly Rect2 _bounds;
    private readonly long _width,_height,_start,_stride;
    internal long Count {get;}
    private ScatterCandidateGrid(Rect2 bounds,long width,long height,long seed)
    {
        _bounds=bounds;_width=width;_height=height;Count=width*height;
        ulong Mix(ulong value)
        {
            value=unchecked(value+0x9e3779b97f4a7c15UL);
            value=unchecked((value^(value>>30))*0xbf58476d1ce4e5b9UL);
            value=unchecked((value^(value>>27))*0x94d049bb133111ebUL);
            return value^(value>>31);
        }
        _start=(long)(Mix(unchecked((ulong)seed))%(ulong)Count);
        long stride=Count==1?1:1+(long)(Mix(unchecked((ulong)seed+1))%(ulong)(Count-1));
        static long Gcd(long a,long b){while(b!=0){long t=a%b;a=b;b=t;}return a;}
        while(Gcd(stride,Count)!=1)stride=stride==Count-1?1:stride+1;
        _stride=stride;
    }
    internal static bool TryCreate(Rect2 bounds,double spacing,long seed,out ScatterCandidateGrid? grid)
    {
        grid=null;
        if(!bounds.Position.IsFinite()||!bounds.Size.IsFinite()||bounds.Size.X<=0||bounds.Size.Y<=0||
            !double.IsFinite(spacing)||spacing<.001)return false;
        // With at most 200k attempts, products remain well below Int64.MaxValue.
        const double limit=1e12;
        double width=Math.Max(1,Math.Floor(bounds.Size.X/spacing)),height=Math.Max(1,Math.Floor(bounds.Size.Y/spacing));
        if(!double.IsFinite(width*height)||width*height>limit)return false;
        grid=new ScatterCandidateGrid(bounds,(long)width,(long)height,seed);return true;
    }
    internal long Cell(int attempt)=>(_start+_stride*attempt)%Count;
    internal Vector2 Point(long cell,float jitter,RandomNumberGenerator rng)
    {
        double Offset()=>.5+(Math.Min(rng.Randf(),.99999994f)-.5)*jitter;
        double x=(cell%_width+Offset())/_width,z=(cell/_width+Offset())/_height;
        return _bounds.Position+new Vector2((float)(x*_bounds.Size.X),(float)(z*_bounds.Size.Y));
    }
}

// Immutable area-weighted triangle snapshot. Uses the same local coordinates as
// scatter placements. Godot front-face winding is clockwise.
internal sealed class ScatterMeshSurface
{
    internal const int MaxTriangles=100000;
    private readonly record struct Triangle(Vector3 A,Vector3 B,Vector3 C,Vector3 Normal,double End);
    private readonly Triangle[] _triangles;
    internal double Area {get;}
    private static double TriangleArea(Vector3 a,Vector3 b,Vector3 c)=>.5*(c-a).Cross(b-a).Length();
    internal static double Measure(Vector3[] faces)
    {
        if(faces.Length<3||faces.Length%3!=0||faces.Length>MaxTriangles*3)return 0;
        double area=0;
        for(int i=0;i<faces.Length;i+=3)
        {
            if(!faces[i].IsFinite()||!faces[i+1].IsFinite()||!faces[i+2].IsFinite())return 0;
            double next=TriangleArea(faces[i],faces[i+1],faces[i+2]);
            if(!double.IsFinite(next))return 0;
            if(next>1e-10)area+=next;
        }
        return area;
    }
    internal static bool Valid(Vector3[] faces)=>Measure(faces)>0;
    internal ScatterMeshSurface(Vector3[] faces)
    {
        var entries=new List<Triangle>(faces.Length/3);double area=0;
        for(int i=0;i<faces.Length;i+=3)
        {
            Vector3 a=faces[i],b=faces[i+1],c=faces[i+2],cross=(c-a).Cross(b-a);
            double amount=.5*cross.Length();
            if(amount<=1e-10||!double.IsFinite(amount))continue;
            area+=amount;entries.Add(new Triangle(a,b,c,cross.Normalized(),area));
        }
        _triangles=entries.ToArray();Area=area;
    }
    internal (Vector3 Position,Vector3 Normal)? Sample(RandomNumberGenerator rng)
    {
        if(_triangles.Length==0)return null;
        double choice=Math.Min(rng.Randf(),.99999994f)*Area;
        int low=0,high=_triangles.Length-1;
        while(low<high){int middle=low+(high-low)/2;if(choice<_triangles[middle].End)high=middle;else low=middle+1;}
        var triangle=_triangles[low];
        float root=Mathf.Sqrt(rng.Randf()),v=rng.Randf();
        return (triangle.A*(1-root)+triangle.B*(root*(1-v))+triangle.C*(root*v),triangle.Normal);
    }
    internal static Vector3[]? Capture(KiwiModelComponent source,Transform3D pose)
    {
        if(source.mesh==null||!pose.IsFinite()||Math.Abs(pose.Basis.Determinant())<1e-8f||
            source.mesh.vertices.Length>MaxTriangles*3||source.mesh.faces.Count>MaxTriangles)return null;
        using var mesh=source.render_mesh();
        if(mesh==null)return null;
        long count=0;
        for(int i=0;i<mesh.GetSurfaceCount();i++)
        {
            if(mesh.SurfaceGetPrimitiveType(i)!=Mesh.PrimitiveType.Triangles)return null;
            int indices=mesh.SurfaceGetArrayIndexLen(i);
            count+=indices>0?indices:mesh.SurfaceGetArrayLen(i);
            if(count>MaxTriangles*3)return null;
        }
        var faces=mesh.GetFaces();
        for(int i=0;i<faces.Length;i++)faces[i]=pose*faces[i];
        if(pose.Basis.Determinant()<0)
            for(int i=0;i+2<faces.Length;i+=3)(faces[i+1],faces[i+2])=(faces[i+2],faces[i+1]);
        return Valid(faces)?faces:null;
    }
}
