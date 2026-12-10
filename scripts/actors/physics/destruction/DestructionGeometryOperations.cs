using Godot;
using System;
using System.Linq;
using System.Collections.Generic;
using GArray=Godot.Collections.Array;
using Settings=Godot.Collections.Dictionary;
public partial class DestructionGeometryOperations:RefCounted
{
    private readonly ModelGeometryOperations _geometry=new();private readonly ModelMeshOperations _meshes=new();private readonly ModelPrimitives _primitives=new();
    private static Variant Get(Settings values,string key,Variant fallback=default)=>values.TryGetValue(key,out var value)?value:fallback;
    private static bool Fracture(int kind)=>kind is 0 or 1 or 2 or 3 or 6 or 7 or 8;
    public bool closed(Resource mesh){var snapshot=new ModelMeshOperations.Snapshot(mesh);return snapshot.Faces.Length>0&&_meshes.validate(mesh,true).Length==0&&ModelGeometryOperations.Edges(snapshot.Faces).All(edge=>edge.Faces.Count==2);}
    // Translate before accumulating signed tetrahedra to avoid catastrophic
    // cancellation on imported geometry far from the actor origin.
    public double volume(Resource mesh)=>Math.Abs(SignedVolume(mesh));
    private double SignedVolume(Resource mesh)
    {
        var data = new ModelMeshOperations.Snapshot(mesh);
        if (data.Vertices.Length == 0) return 0;
        var origin = data.Vertices[0];
        double result = 0;
        for (int f = 0; f < data.Faces.Length; f++)
        {
            var face = data.Faces[f];
            var triangles = data.Triangles(f);
            for (int i = 0; i < triangles.Length; i += 3)
            {
                var a = data.Vertices[face[triangles[i]]];
                var b = data.Vertices[face[triangles[i+1]]];
                var c = data.Vertices[face[triangles[i+2]]];
                double ax=(double)a.X-origin.X, ay=(double)a.Y-origin.Y, az=(double)a.Z-origin.Z;
                double bx=(double)b.X-origin.X, by=(double)b.Y-origin.Y, bz=(double)b.Z-origin.Z;
                double cx=(double)c.X-origin.X, cy=(double)c.Y-origin.Y, cz=(double)c.Z-origin.Z;
                result += ax*(by*cz-bz*cy)+ay*(bz*cx-bx*cz)+az*(bx*cy-by*cx);
            }
        }
        return result/6;
    }

    // Integrate mass moments rather than using the bounding-box midpoint.
    // Relative coordinates keep distant imported meshes numerically stable;
    // signed tetrahedra subtract enclosed inward-wound cavities.
    internal Vector3 CenterOfMass(Resource mesh)
    {
        var data=new ModelMeshOperations.Snapshot(mesh);
        if(data.Vertices.Length==0)return Vector3.Zero;
        var origin=data.Vertices[0];bool solid=closed(mesh);
        double weight=0,x=0,y=0,z=0,absolute=0;
        for(int f=0;f<data.Faces.Length;f++)
        {
            var face=data.Faces[f];var triangles=data.Triangles(f);
            for(int i=0;i+2<triangles.Length;i+=3)
            {
                var a=data.Vertices[face[triangles[i]]];
                var b=data.Vertices[face[triangles[i+1]]];
                var c=data.Vertices[face[triangles[i+2]]];
                double ax=(double)a.X-origin.X,ay=(double)a.Y-origin.Y,az=(double)a.Z-origin.Z;
                double bx=(double)b.X-origin.X,by=(double)b.Y-origin.Y,bz=(double)b.Z-origin.Z;
                double cx=(double)c.X-origin.X,cy=(double)c.Y-origin.Y,cz=(double)c.Z-origin.Z;
                double w=solid?ax*(by*cz-bz*cy)+ay*(bz*cx-bx*cz)+az*(bx*cy-by*cx):(b-a).Cross(c-a).Length();
                double divisor=solid?4:3;
                weight+=w;absolute+=Math.Abs(w);
                x+=w*(ax+bx+cx)/divisor;y+=w*(ay+by+cy)/divisor;z+=w*(az+bz+cz)/divisor;
            }
        }
        if(absolute>0&&Math.Abs(weight)>absolute*1e-12)
        {
            var center=origin+new Vector3((float)(x/weight),(float)(y/weight),(float)(z/weight));
            if(center.IsFinite())return center;
        }
        return _meshes.bounds(mesh).GetCenter();
    }

    // Sutherland-Hodgman clipping can bridge disjoint portions of a concave
    // n-gon. Tessellate those faces only, retaining source corner attributes.
    private Resource ClipInput(Resource mesh)
    {
        var data = new ModelMeshOperations.Snapshot(mesh);
        bool Concave(int f)
        {
            var face = data.Faces[f];
            if (face.Length < 4) return false;
            var n = data.Normal(f);
            bool positive = false, negative = false;
            for (int i = 0; i < face.Length; i++)
            {
                var a = data.Vertices[face[i]];
                var b = data.Vertices[face[(i+1)%face.Length]];
                var c = data.Vertices[face[(i+2)%face.Length]];
                double turn = (b-a).Cross(c-b).Dot(n);
                positive |= turn > 0; negative |= turn < 0;
            }
            return positive && negative;
        }
        var tessellate = Enumerable.Range(0,data.Faces.Length).Where(Concave).ToHashSet();
        if (tessellate.Count == 0) return mesh;
        var output = new ModelGeometryOperations.Topology(data,true);
        for (int f = 0; f < data.Faces.Length; f++)
        {
            var face = data.Faces[f];
            if (!tessellate.Contains(f))
            {
                output.AddFace(face,data.Uv[f],data.Materials[f],normalSourceFace:f,
                    colors:f<data.CornerColors.Length?data.CornerColors[f]:null);
                continue;
            }
            var triangles = data.Triangles(f);
            if (triangles.Length != (face.Length-2)*3)
                throw new InvalidOperationException("A concave source face could not be triangulated.");
            for (int i = 0; i < triangles.Length; i+=3)
            {
                var corners = new[]{triangles[i],triangles[i+1],triangles[i+2]};
                output.AddFace(corners.Select(c=>face[c]).ToArray(),
                    corners.Select(c=>data.Uv[f][c]).ToArray(),data.Materials[f],
                    normalSourceFace:f, colors:f<data.CornerColors.Length&&data.CornerColors[f].Length==face.Length
                        ?corners.Select(c=>data.CornerColors[f][c]).ToArray():null);
            }
        }
        return output.Build();
    }

    public Resource cut(Resource mesh, Vector3 normal, double distance, int interior)
    {
        var points=mesh.Get("vertices").AsVector3Array();
        if(points.Length==0)return new KiwiModelMesh();
        double length=normal.Length();
        if(!normal.IsFinite()||!double.IsFinite(distance)||length<=1e-12)
            throw new InvalidOperationException("The destruction plane is invalid.");
        double epsilon=Bounds(points).Size.Length()*length*1e-7;
        double minimum=double.PositiveInfinity,maximum=double.NegativeInfinity;
        foreach(var p in points)
        {
            double signed=(double)normal.X*p.X+(double)normal.Y*p.Y+(double)normal.Z*p.Z-distance;
            minimum=Math.Min(minimum,signed);maximum=Math.Max(maximum,signed);
        }
        // Tangential or missed cuts do not relabel existing exterior faces.
        if(maximum<=epsilon)return _meshes.copy_mesh(mesh);
        if(minimum>=-epsilon)return new KiwiModelMesh();
        bool solid=closed(mesh);
        var result=_geometry.ClipPlaneWithOrigins(ClipInput(mesh),normal,distance);
        var data=new ModelMeshOperations.Snapshot(result);
        if(solid&&!result.GetMeta("clip_plane_cap_complete",false).AsBool())
            throw new InvalidOperationException("Incomplete solid cap: "+result.GetMeta("clip_plane_cap_error","").AsString());
        var origins=result.GetMeta("clip_source_faces",Array.Empty<int>()).AsInt32Array();
        var materials=(int[])data.Materials.Clone();
        for(int f=0;f<materials.Length;f++)
            if(f<origins.Length&&origins[f]<0)materials[f]=interior;
        result.Set("materials",materials);
        var degenerate=new List<int>();
        for(int f=0;f<data.Faces.Length;f++)
            if(data.Normal(f).LengthSquared()<.5)degenerate.Add(f);
        if(degenerate.Count>0)result=_geometry.remove_faces(result,degenerate.ToArray());
        if(result.Get("faces").AsGodotArray().Count>0&&
            (_meshes.validate(result,true).Length>0||solid&&!closed(result)))
            throw new InvalidOperationException("The cut produced an incomplete or invalid mesh.");
        return result;
    }

    private List<Resource> Split(Resource mesh,Vector3 normal,Vector3 point,int interior)
    {
        normal=normal.Normalized();
        if(normal.IsZeroApprox())normal=Vector3.Right;
        var result=new List<Resource>();
        bool solid=closed(mesh);
        double sourceVolume=solid?volume(mesh):0;
        foreach(float sign in new[]{1f,-1f})
        {
            var piece=cut(mesh,normal*sign,point.Dot(normal)*sign,interior);
            if(piece.Get("faces").AsGodotArray().Count==0)continue;
            if(solid&&volume(piece)<=sourceVolume*1e-9)continue;
            // A concave cut can yield several separate bodies on one side.
            var islands=SolidComponents(piece);
            result.AddRange(islands.Count>1?islands:new List<Resource>{piece});
        }
        if(solid&&(result.Any(p=>!closed(p))||
            Math.Abs(result.Sum(volume)-sourceVolume)>Math.Max(1e-12,sourceVolume*.002)))
            throw new InvalidOperationException("The cut failed closed-volume conservation.");
        return result;
    }
    public GArray split(Resource mesh,Vector3 normal,Vector3 point,int interior)
    {
        var result=new GArray();
        try{foreach(var piece in Split(mesh,normal,point,interior))result.Add(piece);}
        catch(InvalidOperationException){result.Clear();}
        return result;
    }
    private List<Resource> Subtract(Resource mesh,Resource cutter,int interior)
    {
        if(!_meshes.bounds(mesh).Intersects(_meshes.bounds(cutter)))return new List<Resource>{mesh};var result=new List<Resource>();var inside=mesh;var used=new HashSet<string>();
        double initial=volume(mesh);
        var data=new ModelMeshOperations.Snapshot(cutter);
        // An entirely enclosed convex cutter is a cavity, not dozens of separately clipped solids.
        if(StrictlyInsideConvex(mesh,data.Vertices))
        {
            var cavity=new ModelGeometryOperations.Topology(new ModelMeshOperations.Snapshot(mesh),true);
            var outer=new ModelMeshOperations.Snapshot(mesh);
            for(int f=0;f<outer.Faces.Length;f++)cavity.AddFace(outer.Faces[f],outer.Uv[f],outer.Materials[f],normalSourceFace:f,colors:f<outer.CornerColors.Length?outer.CornerColors[f]:null);
            int offset=cavity.Points.Count;
            cavity.Points.AddRange(data.Vertices);
            for(int f=0;f<data.Faces.Length;f++)cavity.AddFace(data.Faces[f].Reverse().Select(v=>v+offset).ToArray(),data.Uv[f].Reverse().ToArray(),interior);
            var hollow=cavity.Build();
            if(closed(hollow)&&Math.Abs(volume(hollow)-(initial-volume(cutter)))<=Math.Max(1e-12,initial*.002))return new List<Resource>{hollow};
        }
        for(int f=0;f<data.Faces.Length;f++)
        {
            if(inside.Get("faces").AsGodotArray().Count==0)break;
            var normal=data.Normal(f);float distance=normal.Dot(data.Center(f));
            string key=Variant.From(normal.Snapped(Vector3.One*.0001f)).ToString()+Variant.From(Mathf.Snapped(distance,.0001f)).ToString();
            if(!used.Add(key))continue;
            var outside=cut(inside,-normal,-distance,interior);
            if(outside.Get("faces").AsGodotArray().Count>0&&volume(outside)>initial*1e-9)
            {
                result.Add(outside);
                if(result.Count>48)throw new InvalidOperationException("Carving exceeded the 48-piece safety limit.");
            }
            inside=cut(inside,normal,distance,interior);
        }
        if(result.Any(p=>!closed(p))||
            Math.Abs(result.Sum(volume)+volume(inside)-initial)>Math.Max(1e-12,initial*.002))
            throw new InvalidOperationException("Carving failed closed-volume conservation.");
        if(volume(inside)<=initial*1e-9)return new List<Resource>{_meshes.copy_mesh(mesh)};
        return result;
    }
    public GArray subtract(Resource mesh,Resource cutter,int interior)
    {
        var result=new GArray();
        try{foreach(var piece in Subtract(mesh,cutter,interior))result.Add(piece);}
        catch(InvalidOperationException){result.Clear();}
        return result;
    }
    internal static int NearestSurface(Resource mesh,Vector3 point,int exclude=-1)
    {
        var data=new ModelMeshOperations.Snapshot(mesh);double best=double.PositiveInfinity;int result=-1;
        for(int face=0;face<data.Faces.Length;face++)
        {
            if(data.Materials[face]==exclude)continue;
            var corners=data.Faces[face];var triangles=data.Triangles(face);
            for(int i=0;i<triangles.Length;i+=3)
            {
                var a=data.Vertices[corners[triangles[i]]];var b=data.Vertices[corners[triangles[i+1]]];var c=data.Vertices[corners[triangles[i+2]]];
                var u=b-a;var v=c-a;var n=u.Cross(v);double nn=n.LengthSquared();double distance=double.PositiveInfinity;
                if(nn>1e-20)
                {
                    double d=(point-a).Dot(n);var q=point-a-n*(float)(d/nn);
                    double uu=u.Dot(u),vv=v.Dot(v),uv=u.Dot(v),qu=q.Dot(u),qv=q.Dot(v),den=uu*vv-uv*uv;
                    if(den>1e-20)
                    {
                        double x=(vv*qu-uv*qv)/den,y=(uu*qv-uv*qu)/den;
                        if(x>=0&&y>=0&&x+y<=1)distance=d*d/nn;
                    }
                }
                double Edge(Vector3 x,Vector3 y){var edge=y-x;float length=edge.LengthSquared();return point.DistanceSquaredTo(x+edge*(length>0?Math.Clamp((point-x).Dot(edge)/length,0,1):0));}
                distance=Math.Min(distance,Math.Min(Edge(a,b),Math.Min(Edge(b,c),Edge(c,a))));
                if(distance<best){best=distance;result=data.Materials[face];}
            }
        }
        return result;
    }

    internal static int DominantSurface(Resource mesh,int interior)
    {
        var data=new ModelMeshOperations.Snapshot(mesh);var areas=new Dictionary<int,double>();
        for(int f=0;f<data.Faces.Length;f++)
        {
            int surface=data.Materials[f];if(surface==interior)continue;
            var face=data.Faces[f];var triangles=data.Triangles(f);
            double area=0;for(int i=0;i<triangles.Length;i+=3)
            {
                var a=data.Vertices[face[triangles[i]]];var b=data.Vertices[face[triangles[i+1]]];var c=data.Vertices[face[triangles[i+2]]];
                area+=(b-a).Cross(c-a).Length()*.5;
            }
            areas[surface]=areas.GetValueOrDefault(surface)+area;
        }
        return areas.Count==0?-1:areas.OrderByDescending(pair=>pair.Value).ThenBy(pair=>pair.Key).First().Key;
    }

    private bool StrictlyInsideConvex(Resource mesh,Vector3[] points)
    {
        if(!_geometry.convex(mesh)||points.Length==0)return false;
        var outer=new ModelMeshOperations.Snapshot(mesh);
        for(int f=0;f<outer.Faces.Length;f++)
        {
            var n=outer.Normal(f);var center=outer.Center(f);
            foreach(var point in points)if(n.Dot(point-center)>=-1e-6f)return false;
        }
        return true;
    }
    // Sheet mass is proportional to surface area; closed solids use volume.
    internal List<Resource> CollisionPieces(Resource mesh,int budget,out bool approximate)
    {
        var parts=new List<Resource>{mesh};var settled=new HashSet<Resource>();
        for(int attempt=0;attempt<budget*2&&parts.Count<budget;attempt++)
        {
            var candidate=parts.Where(p=>!settled.Contains(p)).OrderByDescending(p=>_meshes.bounds(p).Size.LengthSquared()).FirstOrDefault();
            if(candidate==null)break;
            if(candidate.Get("vertices").AsVector3Array().Length>3000||!closed(candidate)||_geometry.convex(candidate))
            {settled.Add(candidate);continue;}
            var box=_meshes.bounds(candidate);bool split=false;
            foreach(int axis in Enumerable.Range(0,3).OrderByDescending(a=>box.Size[a]))
            {
                var normal=axis==0?Vector3.Right:axis==1?Vector3.Up:Vector3.Back;
                try
                {
                    var pieces=Split(candidate,normal,box.GetCenter(),0);
                    if(pieces.Count<2||parts.Count-1+pieces.Count>budget)continue;
                    parts.Remove(candidate);parts.AddRange(pieces);split=true;break;
                }
                catch(InvalidOperationException){ }
            }
            if(!split)settled.Add(candidate);
        }
        approximate=parts.Any(p=>p.Get("vertices").AsVector3Array().Length>3000||!_geometry.convex(p));
        return parts;
    }

    public double mass_measure(Resource mesh)
    {
        if(closed(mesh))return volume(mesh);
        var data=new ModelMeshOperations.Snapshot(mesh);double area=0;
        for(int f=0;f<data.Faces.Length;f++)
        {
            var face=data.Faces[f];var triangles=data.Triangles(f);
            for(int i=0;i<triangles.Length;i+=3)
            {
                var a=data.Vertices[face[triangles[i]]];var b=data.Vertices[face[triangles[i+1]]];var c=data.Vertices[face[triangles[i+2]]];
                area+=(b-a).Cross(c-a).Length()*.5;
            }
        }
        return area;
    }
    // A winding-number test handles concavities and inward-wound cavity shells.
    internal static bool ContainsPoint(Resource mesh,Vector3 p,double tolerance=.01)
    {
        var data=new ModelMeshOperations.Snapshot(mesh);double solidAngle=0;
        for(int f=0;f<data.Faces.Length;f++)
        {
            var face=data.Faces[f];var triangles=data.Triangles(f);
            for(int i=0;i<triangles.Length;i+=3)
            {
                var x=data.Vertices[face[triangles[i]]];var y=data.Vertices[face[triangles[i+1]]];var z=data.Vertices[face[triangles[i+2]]];
                var a=x-p;var b=y-p;var c=z-p;double la=a.Length(),lb=b.Length(),lc=c.Length();
                if(Math.Min(la,Math.Min(lb,lc))<=tolerance)return true;
                var e=y-x;var g=z-x;var n=e.Cross(g);double nn=n.LengthSquared();
                if(nn>1e-20)
                {
                    double distance=(p-x).Dot(n)/Math.Sqrt(nn);
                    if(Math.Abs(distance)<=tolerance)
                    {
                        var q=p-x-n*(float)(distance/Math.Sqrt(nn));
                        double ee=e.Dot(e),gg=g.Dot(g),eg=e.Dot(g),qe=q.Dot(e),qg=q.Dot(g),den=ee*gg-eg*eg;
                        if(den>1e-20){double u=(gg*qe-eg*qg)/den,v=(ee*qg-eg*qe)/den;if(u>=-1e-5&&v>=-1e-5&&u+v<=1.00001)return true;}
                    }
                }
                solidAngle+=2*Math.Atan2(a.Dot(b.Cross(c)),la*lb*lc+a.Dot(b)*lc+b.Dot(c)*la+c.Dot(a)*lb);
            }
        }
        return Math.Abs(solidAngle)>Math.PI*2;
    }
    // Oppositely oriented, enclosed shells represent voids, not loose solids.
    private List<Resource> SolidComponents(Resource source)
    {
        var islands=Islands(source);if(islands.Count<2||islands.Count>48)return islands;
        var signed=islands.Select(SignedVolume).ToArray();var keep=new List<Resource>();
        var attached=new HashSet<int>();
        for(int i=0;i<islands.Count;i++)
        {
            var vertices=islands[i].Get("vertices").AsVector3Array();if(vertices.Length==0||signed[i]==0)continue;
            int parent=-1;double size=double.MaxValue;
            for(int j=0;j<islands.Count;j++)
            {
                if(i==j||signed[i]*signed[j]>=0||Math.Abs(signed[j])<=Math.Abs(signed[i])||Math.Abs(signed[j])>=size)continue;
                var box=_meshes.bounds(islands[j]);if(vertices.Any(v=>!box.HasPoint(v)))continue;
                if(!ContainsPoint(islands[j],vertices[0],1e-6))continue;
                parent=j;size=Math.Abs(signed[j]);
            }
            if(parent>=0){_meshes.append_mesh(islands[parent],islands[i],Transform3D.Identity,0);attached.Add(i);}
        }
        for(int i=0;i<islands.Count;i++)if(!attached.Contains(i))keep.Add(islands[i]);
        return keep;
    }
    private static int Root(int[] parents,int index){while(parents[index]!=index){parents[index]=parents[parents[index]];index=parents[index];}return index;}
    private List<Resource> Islands(Resource source)
    {
        var data=new ModelMeshOperations.Snapshot(source);
        var parents=Enumerable.Range(0,data.Vertices.Length).ToArray();
        foreach(var face in data.Faces)
            for(int i=1;i<face.Length;i++)parents[Root(parents,face[i])]=Root(parents,face[0]);
        var islands=new Dictionary<int,ModelGeometryOperations.Topology>();
        var mappings=new Dictionary<int,Dictionary<int,int>>();
        int pinOffset=0;
        for(int f=0;f<data.Faces.Length;f++)
        {
            var face=data.Faces[f];if(face.Length==0)continue;
            int id=Root(parents,face[0]);
            if(!islands.TryGetValue(id,out var mesh))
            {
                islands[id]=mesh=new ModelGeometryOperations.Topology{Smooth=data.Smooth};
                mappings[id]=new Dictionary<int,int>();
            }
            var mapping=mappings[id];var indices=new int[face.Length];var pins=new byte[face.Length];
            for(int i=0;i<face.Length;i++)
            {
                int vertex=face[i];
                if(!mapping.TryGetValue(vertex,out int mapped))
                {mapping[vertex]=mapped=mesh.Points.Count;mesh.Points.Add(data.Vertices[vertex]);}
                indices[i]=mapped;
                if(pinOffset+i<data.UvPins.Length)pins[i]=data.UvPins[pinOffset+i];
            }
            mesh.AddFace(indices,data.Uv[f],data.Materials[f],
                f<data.CornerNormals.Length?data.CornerNormals[f]:null,pins:pins,
                colors:f<data.CornerColors.Length?data.CornerColors[f]:null);
            pinOffset+=face.Length;
        }
        foreach(var entry in islands)
        {
            var mapping=mappings[entry.Key];
            for(int i=0;i+1<data.HardEdges.Length;i+=2)
                if(mapping.TryGetValue(data.HardEdges[i],out int a)&&mapping.TryGetValue(data.HardEdges[i+1],out int b))entry.Value.MarkHard(a,b);
            for(int i=0;i+1<data.UvSeams.Length;i+=2)
                if(mapping.TryGetValue(data.UvSeams[i],out int a)&&mapping.TryGetValue(data.UvSeams[i+1],out int b))entry.Value.MarkUvSeam(a,b);
        }
        return islands.Values.Select(mesh=>mesh.Build()).ToList();
    }
    public GArray solid_islands(Resource source){var result=new GArray();foreach(var mesh in SolidComponents(source))result.Add(mesh);return result;}
    private static Settings Failure(string error)=>new Settings{["error"]=error,["parts"]=new GArray()};
    private static Aabb Bounds(Vector3[] points){var result=points.Length>0?new Aabb(points[0],Vector3.Zero):new Aabb();foreach(var point in points)result=result.Expand(point);return result;}
}
