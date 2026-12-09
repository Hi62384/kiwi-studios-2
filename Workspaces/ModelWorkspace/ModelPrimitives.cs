using Godot;
using System;
using System.Linq;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;
using Topology=ModelGeometryOperations.Topology;

public partial class ModelPrimitives : RefCounted
{
    private static readonly string[] PrimitiveKinds = { "Box","Rounded box","Sphere","Cylinder","Cone","Capsule","Plane","Torus","Prism","Gear","Pipe","Ring","Tube","Bolt","Arch","Stairs","Beam","Panel" };
    private readonly ModelMeshOperations _mesh=new();
    private readonly ModelNaturalSettings _naturalSettings=new();
    private readonly ModelNaturalGenerator _natural=new();
    private static Variant Value(Settings values,string key,Variant fallback)=>values.TryGetValue(key,out var value)?value:fallback;
    public static string[] shapes() => (string[])PrimitiveKinds.Clone();
    public bool supports(string kind) => System.Array.IndexOf(PrimitiveKinds, kind) >= 0 || ModelNaturalSettings.Accepts(kind);
    public Settings defaults(string kind)
    {
        if (!supports(kind)) throw new ArgumentException($"Unknown model primitive: {kind}", nameof(kind));
        if(ModelNaturalSettings.Accepts(kind))return _naturalSettings.defaults(kind);
        if(kind=="Tube")return new Settings { ["path"] = ModelTubeGeometry.DefaultPath, ["radius"] = .15,
            ["segments"] = 12, ["curve_steps"] = 4 };
        return new Settings{["size"]=kind=="Beam"?new Vector3(.25f,.25f,3):kind=="Panel"?new Vector3(2,.1f,2):Vector3.One,["radius"]=kind=="Rounded box"?.12:.5,["height"]=kind=="Ring"?.1:1.0,["segments"]=kind=="Rounded box"?4:24,["ring_segments"]=12,["teeth"]=16,["tooth_depth"]=.12,["hole"]=(kind is "Pipe" or "Ring") ? .325 : 0,["hub_radius"]=.25,["hub_height"]=0.0,["gear_bevel"]=0.0,["steps"]=6,["inner_ratio"]=.7,["torus_inner_ratio"]=.65};
    }
    public Resource create(string kind,Settings parameters)
    {
        if (!supports(kind)) throw new ArgumentException($"Unknown model primitive: {kind}", nameof(kind));
        if(ModelNaturalSettings.Accepts(kind))return _natural.Generate(kind,parameters,()=>false)["mesh"].As<Resource>();
        var defaultsForKind=defaults(kind);var settings=defaultsForKind.Duplicate(true);settings.Merge(parameters,true);
        bool FiniteVector(Vector3 value)=>float.IsFinite(value.X)&&float.IsFinite(value.Y)&&float.IsFinite(value.Z);
        Vector3 dimensions=Value(settings,"size",Vector3.One).AsVector3();
        if(!FiniteVector(dimensions))dimensions=Value(defaultsForKind,"size",Vector3.One).AsVector3();
        dimensions=dimensions.Abs().Clamp(Vector3.One*.001f,Vector3.One*10000);
        double Number(string key,double fallback)
        {
            if(!settings.TryGetValue(key,out var value)||value.VariantType is not Variant.Type.Float and not Variant.Type.Int)return fallback;
            double number=value.AsDouble();return double.IsFinite(number)?number:fallback;
        }
        double fallbackRadius=Value(defaultsForKind,"radius",.5).AsDouble(),fallbackHeight=Value(defaultsForKind,"height",1.0).AsDouble();
        float radius=(float)Math.Clamp(Number("radius",fallbackRadius),kind=="Rounded box"?0:.001,10000),height=(float)Math.Clamp(Number("height",fallbackHeight),.001,10000);
        settings["size"]=dimensions;settings["radius"]=radius;settings["height"]=height;
        foreach(string key in new[]{"hole","hub_radius","hub_height","gear_bevel","tooth_depth","inner_ratio","torus_inner_ratio"})
            settings[key]=Number(key,Value(defaultsForKind,key,0).AsDouble());
        foreach(string key in new[]{"hole","hub_radius","hub_height","gear_bevel","tooth_depth"})
            settings[key]=Math.Clamp(settings[key].AsDouble(),0,10000);
        settings["inner_ratio"]=Math.Clamp(settings["inner_ratio"].AsDouble(),0,.99);
        settings["torus_inner_ratio"]=Math.Clamp(settings["torus_inner_ratio"].AsDouble(),0,.99);
        parameters=settings;int segments=Math.Clamp(Value(parameters,"segments",24).AsInt32(),kind=="Rounded box"?1:3,128);
        if(kind=="Tube")return ModelTubeGeometry.Build(parameters["path"].AsVector3Array(),radius,segments,parameters["curve_steps"].AsInt32());
        if(kind=="Rounded box")return rounded_box(dimensions,radius,segments);
        if(kind is "Box" or "Beam" or "Panel")return box(dimensions);
        if(kind is "Cylinder" or "Cone" or "Gear" or "Pipe" or "Ring" or "Bolt")
        {
            var profile=new List<Vector2>();
            if(kind=="Gear")
            {int teeth=Math.Clamp(Value(parameters,"teeth",16).AsInt32(),4,64);for(int i=0;i<teeth*4;i++){double angle=Math.Tau*i/(teeth*4.0),r=radius+(i%4 is 1 or 2?Value(parameters,"tooth_depth",.12).AsDouble():0);profile.Add(new Vector2((float)Math.Cos(angle),(float)Math.Sin(angle))*(float)r);}}
            else if(kind!="Bolt") {for(int i=0;i<segments;i++){double angle=Math.Tau*i/segments;profile.Add(new Vector2((float)Math.Cos(angle),(float)Math.Sin(angle))*radius);}}
            if(kind=="Bolt")
            {
                // The hex head needs a whole number of subdivisions on each
                // side while the shaft uses the same ring for a closed mesh.
                int sides=Math.Clamp((int)Math.Round(segments/6.0)*6,6,126);
                var bolt=new Topology { Smooth=true };
                // Four rings form the shaft, the underside of the hex head,
                // and the top. Connecting the rings avoids the hidden,
                // intersecting caps produced by two overlapping prisms.
                for(int ring=0;ring<4;ring++)for(int i=0;i<sides;i++)
                {
                    double angle=Math.Tau*i/sides;
                    double sector=angle%(Math.PI/3);
                    double hexRadius=radius*Math.Cos(Math.PI/6)/Math.Cos(sector-Math.PI/6);
                    float r=ring<2?radius*.45f:(float)hexRadius;
                    float y=ring==0?-height*.525f:ring==3?height*.5f:height*.3f;
                    bolt.Points.Add(new Vector3((float)Math.Cos(angle)*r,y,(float)Math.Sin(angle)*r));
                }
                void Face(int[] corners,Vector3 outward)
                {
                    int face=bolt.AddFace(corners);
                    if(ModelGeometryOperations.Normal(bolt.Points,corners).Dot(outward)<0)
                    {Array.Reverse(bolt.Faces[face]);Array.Reverse(bolt.Uv[face]);}
                }
                for(int i=0;i<sides;i++)
                {
                    int j=(i+1)%sides;
                    Vector3 radial=new(bolt.Points[i].X+bolt.Points[j].X,0,bolt.Points[i].Z+bolt.Points[j].Z);
                    Face(new[]{i,j,sides+j,sides+i},radial);
                    Face(new[]{sides+i,sides+j,2*sides+j,2*sides+i},Vector3.Down);
                    Face(new[]{2*sides+i,2*sides+j,3*sides+j,3*sides+i},radial);
                    // Smooth the circular shaft, but keep the cap, head
                    // shoulder and the six hex corners sharp.
                    for(int ring=0;ring<4;ring++)bolt.MarkHard(ring*sides+i,ring*sides+j);
                    if(i%(sides/6)==0)bolt.MarkHard(2*sides+i,3*sides+i);
                }
                int bottomCenter=bolt.Points.Count;bolt.Points.Add(new Vector3(0,-height*.525f,0));
                int topCenter=bolt.Points.Count;bolt.Points.Add(new Vector3(0,height*.5f,0));
                for(int i=0;i<sides;i++)
                {
                    int j=(i+1)%sides;
                    Face(new[]{bottomCenter,i,j},Vector3.Down);
                    Face(new[]{topCenter,3*sides+i,3*sides+j},Vector3.Up);
                }
                return bolt.Build();
            }
            if (kind == "Gear" && (Value(parameters,"hub_height",0.0).AsDouble() > .00001 || Value(parameters,"gear_bevel",0.0).AsDouble() > .00001))
                return GearWithHub(profile.ToArray(), height, Value(parameters,"hole",0.0).AsDouble(),
                    Value(parameters,"hub_radius",.25).AsDouble(), Value(parameters,"hub_height",0.0).AsDouble(),
                    Value(parameters,"gear_bevel",0.0).AsDouble()).Build();
            return prism(profile.ToArray(),height,Value(parameters,"hole",0.0).AsDouble(),kind=="Cone"?0:1);
        }
        if(kind=="Arch")
        {
            var profile=new List<Vector2>();double inner=radius*Value(parameters,"inner_ratio",.7).AsDouble();
            for(int i=0;i<=segments;i++){double angle=Math.PI*i/segments;profile.Add(new Vector2((float)Math.Cos(angle),(float)Math.Sin(angle))*radius);}
            // At zero inner radius the entire inner arc is a single point.
            // Repeating it once per segment creates degenerate side faces.
            // Collapse extremely small arcs as well, before float precision
            // makes their neighboring corners indistinguishable.
            if(inner<=radius*1e-6)profile.Add(Vector2.Zero);
            else for(int i=segments;i>=0;i--){double angle=Math.PI*i/segments;profile.Add(new Vector2((float)Math.Cos(angle),(float)Math.Sin(angle))*(float)inner);}
            var result=Prism(profile.ToArray(),height,0,1);for(int i=0;i<result.Points.Count;i++){Vector3 p=result.Points[i];result.Points[i]=new Vector3(p.X,p.Z,p.Y);}for(int f=0;f<result.Faces.Count;f++){Array.Reverse(result.Faces[f]);Array.Reverse(result.Uv[f]);}return result.Build();
        }
        if(kind=="Stairs")
        {
            int count=Math.Clamp(Value(parameters,"steps",6).AsInt32(),1,64);
            // Extrude the staircase's side outline as one solid. Overlapping
            // boxes leave buried faces and disconnected shells, making even a
            // simple staircase awkward to select, bevel, or use in Booleans.
            var profile=new List<Vector2> {new(-dimensions.Z*.5f,0),new(dimensions.Z*.5f,0)};
            for(int i=count-1;i>=0;i--)
            {
                float top=dimensions.Y*(i+1f)/count;
                float end=dimensions.Z*((i+1f)/count-.5f);
                float start=dimensions.Z*(i/(float)count-.5f);
                profile.Add(new Vector2(end,top));
                profile.Add(new Vector2(start,top));
            }
            var result=Prism(profile.ToArray(),dimensions.X,0,1);
            // Prism uses X/Z for its profile and Y for extrusion; rotate that
            // frame into Z/Y for the side outline and X for stair width.
            for(int i=0;i<result.Points.Count;i++)
            {Vector3 point=result.Points[i];result.Points[i]=new Vector3(point.Y,point.Z,point.X);}
            return result.Build();
        }
        using PrimitiveMesh? primitive=kind switch
        {
            "Sphere"=>new SphereMesh{Radius=radius,Height=radius*2,RadialSegments=segments,Rings=Math.Max(4,segments/2)},
            "Capsule"=>new CapsuleMesh{Radius=radius,Height=Mathf.Max(height,radius*2),RadialSegments=segments},
            "Plane"=>new PlaneMesh{Size=new Vector2(dimensions.X,dimensions.Z)},
            "Torus"=>new TorusMesh{InnerRadius=radius*(float)Math.Clamp(Value(parameters,"torus_inner_ratio",.65).AsDouble(),0,.99),OuterRadius=radius,Rings=segments,RingSegments=Math.Clamp(Value(parameters,"ring_segments",12).AsInt32(),3,128)},
            "Prism"=>new PrismMesh{Size=dimensions},_=>null
        };
        var mesh=_mesh.from_mesh(primitive);mesh.Set("smooth",kind is "Sphere" or "Capsule" or "Torus");return mesh;
    }
    public Resource rounded_box(Vector3 size,float radius,int segments)
    {
        Vector3 half=size.Abs()*.5f;
        float corner=Math.Clamp(radius,0,Math.Min(half.X,Math.Min(half.Y,half.Z))*.999f);
        int subdivisions=Math.Clamp(segments,1,32);
        var topology=new Topology { Smooth=corner>1e-4f };
        var vertexIds=new Dictionary<(long X,long Y,long Z),int>();
        int Vertex(Vector3 point)
        {
            Vector3 core=new(Math.Max(0,half.X-corner),Math.Max(0,half.Y-corner),Math.Max(0,half.Z-corner));
            Vector3 center=point.Clamp(-core,core);Vector3 normal=point-center;
            Vector3 surface=normal.LengthSquared()>1e-12f?center+normal.Normalized()*corner:point;
            var key=((long)Math.Round(surface.X*1_000_000),(long)Math.Round(surface.Y*1_000_000),(long)Math.Round(surface.Z*1_000_000));
            if(vertexIds.TryGetValue(key,out int existing))return existing;
            int created=topology.Points.Count;topology.Points.Add(surface);vertexIds.Add(key,created);return created;
        }
        const float atlasPadding=.012f;
        float atlasCellWidth=1f/3,atlasCellHeight=.5f;
        for(int axis=0;axis<3;axis++)
        {
            int uAxis=axis==0?1:axis==1?2:0,vAxis=axis==0?2:axis==1?0:1;
            for(int side=-1;side<=1;side+=2)
            for(int y=0;y<subdivisions;y++)for(int x=0;x<subdivisions;x++)
            {
                float u0=-half[uAxis]+2*half[uAxis]*x/subdivisions,u1=-half[uAxis]+2*half[uAxis]*(x+1)/subdivisions;
                float v0=-half[vAxis]+2*half[vAxis]*y/subdivisions,v1=-half[vAxis]+2*half[vAxis]*(y+1)/subdivisions;
                Vector3 Point(float u,float v){var p=Vector3.Zero;p[axis]=half[axis]*side;p[uAxis]=u;p[vAxis]=v;return p;}
                var points=new[]{Point(u0,v0),Point(u1,v0),Point(u1,v1),Point(u0,v1)};
                int[] face=points.Select(Vertex).ToArray();
                int tile=axis*2+(side>0?1:0);float tileX=(tile%3)*atlasCellWidth+atlasPadding,tileY=(tile/3)*atlasCellHeight+atlasPadding;
                float uvWidth=atlasCellWidth-atlasPadding*2,uvHeight=atlasCellHeight-atlasPadding*2;
                float uStart=tileX+uvWidth*x/subdivisions,uEnd=tileX+uvWidth*(x+1)/subdivisions;
                float vStart=tileY+uvHeight*y/subdivisions,vEnd=tileY+uvHeight*(y+1)/subdivisions;
                var uv=new[]{new Vector2(uStart,vStart),new Vector2(uEnd,vStart),new Vector2(uEnd,vEnd),new Vector2(uStart,vEnd)};
                Vector3 outward=Vector3.Zero;outward[axis]=side;
                if(ModelGeometryOperations.Normal(topology.Points,face).Dot(outward)<0){Array.Reverse(face);Array.Reverse(uv);}
                topology.AddFace(face,uv);
            }
        }
        return topology.Build();
    }
    public Resource box(Vector3 size)=>Box(size).Build();
    internal static Topology Box(Vector3 size)
    {
        var result=new Topology();for(int i=0;i<8;i++)result.Points.Add((new Vector3(i&1,(i>>1)&1,(i>>2)&1)-Vector3.One*.5f)*size);
        foreach(int[] face in new[]{new[]{0,1,3,2},new[]{4,6,7,5},new[]{0,4,5,1},new[]{2,3,7,6},new[]{0,2,6,4},new[]{1,5,7,3}})
        {int f=result.AddFace(face,new[]{Vector2.Zero,Vector2.Right,Vector2.One,Vector2.Down});Vector3 center=Vector3.Zero;foreach(int index in face)center+=result.Points[index];center/=face.Length;if(ModelGeometryOperations.Normal(result.Points,face).Dot(center)<0){Array.Reverse(face);Array.Reverse(result.Uv[f]);}}
        return result;
    }
    public Resource prism(Vector2[] profile,double height,double hole,double topScale)=>Prism(profile,height,hole,topScale).Build();
    private static Topology GearWithHub(Vector2[] profile, double height, double hole, double hubRadius, double hubHeight, double bevel)
    {
        var result = new Topology();
        int count = profile.Length;
        double rootRadius = profile.Min(point => (double)point.Length());
        bevel=Math.Clamp(bevel,0,Math.Min(height*.49,rootRadius*.2));
        if(bevel<=.00001)bevel=0;
        double innerRoot=rootRadius-bevel;
        double bore = Math.Clamp(hole, 0, innerRoot * .9);
        bool hasHub=hubHeight>.00001;
        double hub = Math.Clamp(hubRadius, Math.Max(innerRoot * .02, bore * 1.05), innerRoot * .98);
        float bottom = (float)(-height * .5), shoulder = (float)(height * .5), top = (float)(height * .5 + hubHeight);
        int Ring(double radius, float y, bool outer, double inset=0)
        {
            int start=result.Points.Count;
            foreach (Vector2 point in profile)
            {
                Vector2 radial = outer ? point.Normalized()*(float)(point.Length()-inset) : point.Normalized() * (float)radius;
                result.Points.Add(new Vector3(radial.X, y, radial.Y));
            }
            return start;
        }
        bool chamfer=bevel>.00001;
        int outerBottom=Ring(0,bottom+(float)bevel,true),outerTop=Ring(0,shoulder-(float)bevel,true);
        int bottomCap=chamfer?Ring(0,bottom,true,bevel):outerBottom;
        int topCap=chamfer?Ring(0,shoulder,true,bevel):outerTop;
        int hubBase=hasHub?Ring(hub,shoulder,false):-1,hubTop=hasHub?Ring(hub,top,false):-1;
        int boreBottom=bore>0?Ring(bore,bottom,false):-1,boreTop=bore>0?Ring(bore,hasHub?top:shoulder,false):-1;
        void Face(int[] face, Vector3 outward)
        {
            if (ModelGeometryOperations.Normal(result.Points, face).Dot(outward) < 0) Array.Reverse(face);
            result.AddFace(face);
        }
        for (int i = 0; i < count; i++)
        {
            int j = (i + 1) % count;
            Vector2 edge = profile[j] - profile[i];
            Vector3 radial = new(profile[i].X + profile[j].X, 0, profile[i].Y + profile[j].Y);
            Face(new[] { outerBottom+i,outerBottom+j,outerTop+j,outerTop+i }, new Vector3(edge.Y, 0, -edge.X));
            if(chamfer)
            {
                Face(new[] { bottomCap+i,bottomCap+j,outerBottom+j,outerBottom+i },Vector3.Down);
                Face(new[] { outerTop+i,outerTop+j,topCap+j,topCap+i },Vector3.Up);
            }
            if(hasHub)
            {
                Face(new[] { topCap+i,topCap+j,hubBase+j,hubBase+i },Vector3.Up);
                Face(new[] { hubBase+i,hubBase+j,hubTop+j,hubTop+i },radial);
            }
            if (bore > 0)
            {
                Face(new[] { bottomCap+i,bottomCap+j,boreBottom+j,boreBottom+i },Vector3.Down);
                int topRing=hasHub?hubTop:topCap;
                Face(new[] { topRing+i,topRing+j,boreTop+j,boreTop+i },Vector3.Up);
                Face(new[] { boreBottom+i,boreBottom+j,boreTop+j,boreTop+i },-radial);
            }
        }
        if (bore <= 0)
        {
            Face(Enumerable.Range(bottomCap,count).ToArray(),Vector3.Down);
            Face(Enumerable.Range(hasHub?hubTop:topCap,count).ToArray(),Vector3.Up);
        }
        return result;
    }
    internal static Topology Prism(Vector2[] profile,double height,double hole,double topScale)
    {
        var result=new Topology();int count=profile.Length;
        for(int level=0;level<2;level++)foreach(Vector2 p in profile)result.Points.Add(new Vector3(p.X*(float)(level==1?topScale:1),(float)((level-.5)*height),p.Y*(float)(level==1?topScale:1)));
        if(topScale==0){result.Points.RemoveRange(count,count);result.Points.Add(new Vector3(0,(float)(height*.5),0));}
        for(int i=0;i<count;i++){int j=(i+1)%count;result.AddFace(topScale==0?new[]{i,j,count}:new[]{i,j,j+count,i+count});}
        if(hole>0&&topScale>0)
        {
            int offset=result.Points.Count;for(int level=0;level<2;level++)foreach(Vector2 p in profile){Vector2 q=p.Normalized()*(float)Math.Min(hole,p.Length()*.95);result.Points.Add(new Vector3(q.X,(float)((level-.5)*height),q.Y));}
            for(int i=0;i<count;i++){int j=(i+1)%count;result.AddFace(new[]{offset+j,offset+i,offset+i+count,offset+j+count});result.AddFace(new[]{i,offset+i,offset+j,j});result.AddFace(new[]{i+count,j+count,offset+j+count,offset+i+count});}
        }
        else {result.AddFace(Enumerable.Range(0,count).Select(i=>count-1-i).ToArray());if(topScale>0)result.AddFace(Enumerable.Range(count,count).ToArray());}
        double area=0;for(int i=0;i<count;i++)area+=profile[i].Cross(profile[(i+1)%count]);
        for(int f=0;f<result.Faces.Count;f++)
        {
            Vector3 expected=Vector3.Zero;
            if(f<count){Vector2 edge=profile[(f+1)%count]-profile[f];expected=new Vector3(edge.Y,0,-edge.X)*(area>=0?1:-1);}else if(hole<=0)expected=f==count?Vector3.Down:Vector3.Up;
            if(!expected.IsZeroApprox()&&ModelGeometryOperations.Normal(result.Points,result.Faces[f]).Dot(expected)<0){Array.Reverse(result.Faces[f]);Array.Reverse(result.Uv[f]);}
        }
        return result;
    }
}
