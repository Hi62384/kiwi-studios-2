using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Topology=ModelGeometryOperations.Topology;

public partial class BuildingGeometryOperations
{
    // A single watertight roof, including the ridge, gable ends, underside and eaves.
    // All roof triangles share vertices; there are no overlapping independent roof solids.
    private static Topology? PolygonRoof(Resource source,Vector2[] footprint,int kind,List<string> warnings)
    {
        if(footprint.Length<3||footprint.Any(point=>!point.IsFinite()))return null;
        var outline=footprint;
        double overhang=source.Get("roof_overhang").AsDouble();
        if(overhang>.0001)
        {
            var offset=Geometry2D.OffsetPolygon(footprint,(float)overhang,Geometry2D.PolyJoinType.Miter);
            if(offset.Count==1&&offset[0].Length>=3&&offset[0].Length<=512&&Geometry2D.TriangulatePolygon(offset[0]).Length>0)
                outline=offset[0];
            else warnings.Add("The roof overhang could not be offset safely; the roof follows the original perimeter.");
        }
        var indices=Geometry2D.TriangulatePolygon(outline);
        if(indices.Length==0){warnings.Add("The roof outline cannot be triangulated. Edit the footprint or use roof sections.");return null;}
        var longest=Vector2.Right;
        for(int i=0;i<footprint.Length;i++)
        {
            var edge=footprint[(i+1)%footprint.Length]-footprint[i];
            if(edge.LengthSquared()>longest.LengthSquared())longest=edge;
        }
        var axis=longest.Normalized().Orthogonal();
        // Canonical orientation makes ridge placement independent of polygon winding.
        if(axis.X<-.0001f||(Math.Abs(axis.X)<.0001f&&axis.Y<0))axis=-axis;
        float low=outline.Min(point=>point.Dot(axis)),high=outline.Max(point=>point.Dot(axis)),ridge=(low+high)*.5f;
        float slope=(float)Math.Tan(Mathf.DegToRad(Math.Clamp(source.Get("roof_pitch").AsDouble(),1,75)));
        float thickness=(float)Math.Max(.02,source.Get("slab_thickness").AsDouble());
        float Height(Vector2 point)
        {
            float position=point.Dot(axis);
            if(kind==2)return thickness+Math.Max(0,position-low)*slope;
            if(kind==1)return thickness+Math.Max(0,Math.Min(position-low,high-position))*slope;
            float distance=float.PositiveInfinity;
            for(int i=0;i<outline.Length;i++)
                distance=Math.Min(distance,point.DistanceTo(Geometry2D.GetClosestPointToSegment(point,outline[i],outline[(i+1)%outline.Length])));
            return thickness+distance*slope;
        }
        var planePoints=new List<Vector2>();
        var lookup=new Dictionary<Vector2,int>();
        var triangles=new List<(int A,int B,int C)>();
        int Vertex(Vector2 point)
        {
            if(lookup.TryGetValue(point,out int id))return id;
            id=planePoints.Count;planePoints.Add(point);lookup[point]=id;return id;
        }
        void Triangle(Vector2 a,Vector2 b,Vector2 c)
        {
            float cross=(b-a).Cross(c-a);
            if(Math.Abs(cross)<1e-8f)return;
            // Consistent planar winding also makes boundary-edge orientation reliable.
            if(cross<0)(b,c)=(c,b);
            triangles.Add((Vertex(a),Vertex(b),Vertex(c)));
        }
        Vector2 AtRidge(Vector2 a,Vector2 b)
        {
            // Evaluate the same shared triangulation edge in the same order.
            if(a.X>b.X||(a.X==b.X&&a.Y>b.Y))(a,b)=(b,a);
            float from=a.Dot(axis)-ridge,to=b.Dot(axis)-ridge;
            if(Math.Abs(from)<1e-6f)return a;if(Math.Abs(to)<1e-6f)return b;
            return a.Lerp(b,from/(from-to));
        }
        void GableHalf(Vector2[] triangle,bool negative)
        {
            var part=new List<Vector2>();
            bool Inside(Vector2 point)=>negative?point.Dot(axis)<=ridge:point.Dot(axis)>=ridge;
            for(int i=0;i<triangle.Length;i++)
            {
                var a=triangle[i];var b=triangle[(i+1)%triangle.Length];
                bool one=Inside(a),two=Inside(b);
                if(one)part.Add(a);
                if(one!=two)part.Add(AtRidge(a,b));
            }
            for(int i=1;i+1<part.Count;i++)Triangle(part[0],part[i],part[i+1]);
        }
        // The nonrectangular hip uses a bounded, shared distance-field tessellation.
        // It approximates a straight skeleton without disjoint surfaces at concave valleys.
        int subdivisions=0;
        if(kind==3)
        {
            int faces=indices.Length/3;
            while(subdivisions<3&&faces*4<=4096){subdivisions++;faces*=4;}
            warnings.Add("Nonrectangular hip roof uses a bounded approximate ridge/valley tessellation.");
        }
        void Refine(Vector2 a,Vector2 b,Vector2 c,int depth)
        {
            if(depth==0){Triangle(a,b,c);return;}
            var ab=(a+b)*.5f;var bc=(b+c)*.5f;var ca=(c+a)*.5f;
            Refine(a,ab,ca,depth-1);Refine(ab,b,bc,depth-1);Refine(ca,bc,c,depth-1);Refine(ab,bc,ca,depth-1);
        }
        for(int i=0;i<indices.Length;i+=3)
        {
            var a=outline[indices[i]];var b=outline[indices[i+1]];var c=outline[indices[i+2]];
            if(kind==1){var triangle=new[]{a,b,c};GableHalf(triangle,true);GableHalf(triangle,false);}
            else Refine(a,b,c,subdivisions);
        }
        if(triangles.Count==0){warnings.Add("The roof has no usable surface.");return null;}
        var mesh=new Topology();
        foreach(var point in planePoints)mesh.Points.Add(new Vector3(point.X,0,point.Y));
        int top=mesh.Points.Count;
        foreach(var point in planePoints)mesh.Points.Add(new Vector3(point.X,Height(point),point.Y));
        var edges=new Dictionary<(int,int),(int From,int To,int Count)>();
        void Edge(int a,int b)
        {
            var key=(Math.Min(a,b),Math.Max(a,b));
            if(edges.TryGetValue(key,out var old))edges[key]=(old.From,old.To,old.Count+1);
            else edges[key]=(a,b,1);
        }
        void Face(int[] ids,Vector3 normal)
        {
            if(ModelGeometryOperations.Normal(mesh.Points,ids).Dot(normal)<0)Array.Reverse(ids);
            mesh.AddFace(ids);
        }
        foreach(var face in triangles)
        {
            Face(new[]{face.A,face.B,face.C},Vector3.Down);
            Face(new[]{face.A+top,face.B+top,face.C+top},Vector3.Up);
            Edge(face.A,face.B);Edge(face.B,face.C);Edge(face.C,face.A);
        }
        foreach(var edge in edges.Values)
        {
            if(edge.Count>2){warnings.Add("The roof contains nonmanifold triangulation.");return null;}
            if(edge.Count!=1)continue;
            var direction=planePoints[edge.To]-planePoints[edge.From];
            Face(new[]{edge.From,edge.To,edge.To+top,edge.From+top},new Vector3(direction.Y,0,-direction.X));
        }
        return mesh;
    }
}
