using Godot;
using System;
using System.Linq;
using System.Collections.Generic;
using GArray=Godot.Collections.Array;
using Settings=Godot.Collections.Dictionary;
public partial class DestructionGeometryOperations
{
    public Settings evaluate(Resource source,Settings operations,int interior)
    {
        try { return EvaluateChecked(source,operations,interior); }
        catch(InvalidOperationException ex) { return Failure(ex.Message+" Original geometry was preserved."); }
    }

    private Settings EvaluateChecked(Resource source,Settings operations,int interior)
    {
        if(_meshes.validate(source,true).Length>0)return Failure("Invalid source geometry; repair the mesh before destroying it.");var parts=new List<Resource>{_meshes.copy_mesh(source)};bool detached=false,needsSolids=false;foreach(var value in operations.Values){var operation=value.AsGodotDictionary();needsSolids|=Get(operation,"enabled",true).AsBool()&&Fracture(Get(operation,"type",0).AsInt32());}if(needsSolids){var islands=SolidComponents(source);if(islands.Count>1)parts=islands;}if(parts.Count>48)return Failure("Source contains more than 48 solid sections. Split it into smaller actors before fracturing.");var expanded=ExpandPaths(operations);
        foreach(var entry in expanded)
        {
            string id=entry.Key.AsString();var operation=entry.Value.AsGodotDictionary();int rawKind=Get(operation,"type",0).AsInt32();if(!Get(operation,"enabled",true).AsBool()||rawKind is 12 or 13 or 14)continue;int kind=Math.Clamp(rawKind,0,14);var next=new List<Resource>();var point=Get(operation,"position",Vector3.Zero).AsVector3();var axis=Get(operation,"direction",Vector3.Right).AsVector3().Normalized();double radius=Math.Max(.001,Get(operation,"radius",.5).AsDouble()),amount=Get(operation,"amount",1.0).AsDouble();if(!point.IsFinite()||!axis.IsFinite()||!double.IsFinite(amount)||!double.IsFinite(radius))return Failure("Damage parameters must be finite.");if(axis.IsZeroApprox())axis=Vector3.Right;
            foreach(var part in parts)
            {
                var bounds=_meshes.bounds(part);int surface=Get(operation,"region_surface",-1).AsInt32();var regionCenter=Get(operation,"region_center",Vector3.Zero).AsVector3();if((surface>=0&&!part.Get("materials").AsInt32Array().Contains(surface))||(Get(operation,"region_enabled",false).AsBool()&&regionCenter.DistanceTo(regionCenter.Clamp(bounds.Position,bounds.End))>Math.Max(0,Get(operation,"region_radius",.5).AsDouble()))){next.Add(part);continue;}if(part.Get("vertices").AsVector3Array().Length>20000)return Failure("Destruction supports at most 20,000 editable vertices per piece. Use a simpler source.");if(Fracture(kind)&&!closed(part))return Failure("Solid fracture/carving requires closed manifold components. Repair open or nonmanifold surfaces first. The original mesh was preserved.");
                if(kind is 0 or 1 or 2 or 5)
                {
                    if(kind==5&&closed(part))return Failure("Tear currently supports thin/open sheets. Use plane fracture for a closed solid.");var pieces=new List<Resource>{part};long seed=Get(operation,"seed",1).AsInt64();using var random=new RandomNumberGenerator{Seed=unchecked((ulong)(seed*1000003L+(long)GD.Hash(id)*9176L+37))&0x7fffffffffffffffUL};int count=kind is 1 or 2?Math.Clamp((int)Math.Ceiling(Get(operation,"pieces",6).AsDouble()/Math.Max(1,parts.Count)),1,16):2;
                    int attempts=count>2?(count-1)*4:count-1;string lastFailure="";int successful=0;for(int unused=0;unused<attempts&&pieces.Count<count;unused++){int largest=0;float size=0;for(int i=0;i<pieces.Count;i++){float candidate=_meshes.bounds(pieces[i]).Size.LengthSquared();if(candidate>size){size=candidate;largest=i;}}var piece=pieces[largest];var normal=count==2?axis:new Vector3(random.RandfRange(-1,1),random.RandfRange(-1,1),random.RandfRange(-1,1)).Normalized();if(count>2){var grain=Get(operation,"grain_direction",Vector3.Up).AsVector3().Normalized();var aligned=grain.Cross(normal).Normalized();if(aligned.IsZeroApprox())aligned=grain.Cross(Vector3.Right).Normalized();normal=normal.Lerp(aligned,(float)Math.Clamp(Get(operation,"anisotropy",0).AsDouble(),0,.98)).Normalized();if(Get(operation,"branching",0).AsDouble()>.75)normal=normal.Lerp(axis.Cross(normal).Normalized(),.4f).Normalized();}var pieceBounds=_meshes.bounds(piece);var at=count==2?point:pieceBounds.GetCenter();if(count>2)at+=normal*random.RandfRange(-.15f,.15f)*pieceBounds.Size.Length()*Get(operation,"irregularity",0).AsSingle();if(kind==2&&successful==0)at=pieceBounds.GetCenter().Lerp(point,.5f);bool protect=false;foreach(var value in Get(operation,"protected_regions",new GArray()).AsGodotArray()){var region=value.AsGodotDictionary();if(Math.Abs(normal.Dot(region["position"].AsVector3()-at))<region["radius"].AsDouble()){protect=true;break;}}if(protect)continue;List<Resource> divided;try{divided=Split(piece,normal,at,interior);}catch(InvalidOperationException ex){lastFailure=ex.Message;if(count==2)throw;continue;}if(divided.Count>=2){if(next.Count+pieces.Count-1+divided.Count>48)return Failure("Damage exceeded the 48-piece safety limit.");pieces.RemoveAt(largest);pieces.AddRange(divided);detached=true;successful++;}}if(successful==0&&lastFailure.Length>0)return Failure(lastFailure);
                    if(kind==5&&pieces.Count>1)for(int i=0;i<pieces.Count;i++){var vertices=pieces[i].Get("vertices").AsVector3Array();for(int v=0;v<vertices.Length;v++)vertices[v]+=axis*(i%2==0?1:-1)*(float)Math.Abs(amount)*.02f;pieces[i].Set("vertices",vertices);}next.AddRange(pieces);
                }
                else if(kind is 3 or 6 or 7 or 8)
                {
                    var cutter=kind==6?_primitives.create("Sphere",new Settings{["radius"]=radius,["segments"]=8,["rings"]=4}):kind==8?_primitives.create("Cylinder",new Settings{["radius"]=radius,["height"]=Math.Max(.001,Math.Abs(amount)),["segments"]=10}):_primitives.box(new Vector3((float)(kind==3?Math.Max(.002,radius*.06):radius*2),(float)Math.Max(.002,Math.Abs(amount)),(float)(radius*2)));var rotation=new Quaternion(Vector3.Up,axis);var vertices=cutter.Get("vertices").AsVector3Array();for(int i=0;i<vertices.Length;i++)vertices[i]=rotation*vertices[i]+point;cutter.Set("vertices",vertices);var cutterBounds=_meshes.bounds(cutter);bool protectedCut=false;foreach(var item in Get(operation,"protected_regions",new GArray()).AsGodotArray()){var region=item.AsGodotDictionary();var center=region["position"].AsVector3();if(center.DistanceTo(center.Clamp(cutterBounds.Position,cutterBounds.End))<region["radius"].AsDouble()){protectedCut=true;break;}}if(protectedCut)next.Add(part);else next.AddRange(Subtract(part,cutter,interior));
                }
                else
                {
                    next.Add(Deform(part, kind, point, axis, radius, amount, Get(operation, "falloff", 2).AsDouble()));
                }
            }
            parts=next;if(parts.Count>48)return Failure("Damage exceeded the 48-piece safety limit; reduce cut or fracture detail.");
        }
        foreach(var part in parts)if(_meshes.validate(part,true).Length>0)return Failure("The operation produced degenerate geometry. Adjust its position or amount; original geometry was preserved.");var result=new GArray();foreach(var part in parts)result.Add(part);return new Settings{["error"]="",["parts"]=result,["detached"]=detached};
    }

    private Settings ExpandPaths(Settings operations)
    {
        var expanded=new Settings();
        foreach(var entry in operations)
        {
            var operation=entry.Value.AsGodotDictionary();
            var path=Get(operation,"path",Array.Empty<Vector3>()).AsVector3Array();
            int kind=Get(operation,"type",0).AsInt32();
            if(!Get(operation,"enabled",true).AsBool()||path.Length<2||kind is not (0 or 1 or 2 or 3 or 5 or 6 or 7 or 8))
            {expanded[entry.Key]=operation;continue;}
            if(path.Length>33||path.Any(p=>!p.IsFinite()))throw new InvalidOperationException("A damage path needs at most 32 finite segments.");
            bool carve=kind is 3 or 6 or 7 or 8;
            double spacing=Math.Max(.005,Math.Min(Get(operation,"radius",.5).AsDouble()*.75,Get(operation,"path_spacing",.1).AsDouble()));
            if(!double.IsFinite(spacing))throw new InvalidOperationException("Invalid carving path spacing.");
            int count=0;
            void Add(Vector3 position,Vector3 direction)
            {
                if(++count>48)throw new InvalidOperationException("Damage path exceeds 48 geometry samples. Increase spacing or shorten the path.");
                var copy=operation.Duplicate();copy.Remove("path");
                copy["type"]=carve?kind:kind==5?5:0;copy["position"]=position;copy["direction"]=direction;
                expanded[entry.Key.AsString()+":path:"+(count-1)]=copy;
            }
            var axis=Get(operation,"direction",Vector3.Forward).AsVector3().Normalized();
            if(carve)Add(path[0],axis);
            for(int k=0;k<path.Length-1;k++)
            {
                var delta=path[k+1]-path[k];float length=delta.Length();
                if(length<=1e-7f)continue;
                if(carve)
                {
                    double requested=Math.Ceiling(length/spacing);
                    if(requested>48-count)throw new InvalidOperationException("Carving path exceeds the bounded sample count.");
                    int samples=Math.Max(1,(int)requested);
                    for(int sample=1;sample<=samples;sample++)Add(path[k].Lerp(path[k+1],(float)sample/samples),axis);
                }
                else
                {
                    var normal=delta.Cross(axis).Normalized();
                    if(!normal.IsZeroApprox())Add((path[k]+path[k+1])*.5f,normal);
                }
            }
            if(count==0)expanded[entry.Key]=operation;
        }
        return expanded;
    }

    private Resource Deform(Resource part, int kind, Vector3 point, Vector3 axis, double radius, double amount, double falloff)
    {
        var mesh = _meshes.copy_mesh(part);
        if (kind is 4 or 9)
        {
            for (int pass = 0; pass < 2 && mesh.Get("vertices").AsVector3Array().Length < 2000; pass++)
                mesh = _geometry.subdivide(mesh, Array.Empty<int>());
        }

        var vertices = mesh.Get("vertices").AsVector3Array();
        if (kind == 4)
        {
            var side = axis.Cross(Math.Abs(axis.Y) < .9 ? Vector3.Up : Vector3.Right).Normalized();
            // Compute the curvature limit from the incoming mesh once, before any vertices move.
            double halfDiagonal = Math.Max(.001, Bounds(vertices).Size.Length() * .5);
            double curvature = Math.Clamp(amount / radius, -.85 / halfDiagonal, .85 / halfDiagonal);
            if (Math.Abs(curvature) > .00001)
            {
                for (int i = 0; i < vertices.Length; i++)
                {
                    var local = vertices[i] - point;
                    double axial = local.Dot(axis);
                    double across = local.Dot(side);
                    double sine = Math.Sin(curvature * axial);
                    double cosine = Math.Cos(curvature * axial);
                    vertices[i] += axis * (float)(sine / curvature - across * sine - axial)
                        + side * (float)((1 - cosine) / curvature + across * (cosine - 1));
                }
            }
        }
        else
        {
            for (int i = 0; i < vertices.Length; i++)
            {
                var local = vertices[i] - point;
                double axial = local.Dot(axis);
                var radial = local - axis * (float)axial;
                switch (kind)
                {
                    case 9:
                        local += axis * (float)(amount * Math.Pow(Math.Clamp(1 - radial.Length() / radius, 0, 1), Math.Max(.1, falloff)));
                        break;
                    case 10:
                        local = new Basis(axis, (float)(amount * axial / radius)) * local;
                        break;
                    case 11:
                        local += axis * (float)(axial * Math.Max(-.9, amount) * Math.Exp(-radial.LengthSquared() / (2 * radius * radius)));
                        break;
                }
                vertices[i] = local + point;
            }
        }

        mesh.Set("vertices", vertices);
        return mesh;
    }

}
