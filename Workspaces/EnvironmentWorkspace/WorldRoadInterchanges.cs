using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;

public partial class WorldTerrainOperations
{
    // A constrained diamond-style interchange. Both main roads remain normal
    // editable sources; four grade-limited, bidirectional ramps connect them.
    // Reject uncertain cases instead of silently cutting through other geometry.
    public Settings diamond_interchange(RefCounted session,string id,Resource source,int upperIndex,int lowerIndex)
    {
        var info=context(session,id,source);
        if(info["error"].AsString().Length>0)return Failure(info["error"].AsString());
        return PlanDiamond(source,upperIndex,lowerIndex,point=>sample(info,point));
    }

    internal Settings PlanDiamond(Resource source,int upperIndex,int lowerIndex,Func<Vector2,Settings> terrain)
    {
        var roads=source.Get("roads").AsGodotArray();
        if(upperIndex<0||lowerIndex<0||upperIndex>=roads.Count||lowerIndex>=roads.Count||upperIndex==lowerIndex)
            return Failure("Choose two distinct roads.");
        if(roads.Count>2040)return Failure("The interchange would exceed the road budget.");
        var upper=roads[upperIndex].AsGodotDictionary();var lower=roads[lowerIndex].AsGodotDictionary();
        if(Get(upper,"mode","Ground").AsString()!="Bridge"||Get(lower,"mode","Ground").AsString()!="Ground"||
            !Get(upper,"enabled",true).AsBool()||!Get(lower,"enabled",true).AsBool())
            return Failure("Choose an enabled bridge crossing an enabled ground road.");
        if(Get(upper,"one_way",false).AsBool()||Get(lower,"one_way",false).AsBool())
            return Failure("This interchange requires two bidirectional main roads.");
        var a=upper["points"].AsVector3Array();var b=lower["points"].AsVector3Array();
        if(a.Length!=2||b.Length!=2)return Failure("Use two straight, two-control-point roads for a diamond interchange.");
        Vector2 Xz(Vector3 v)=>new(v.X,v.Z);
        var axisA=Xz(a[1]-a[0]);var axisB=Xz(b[1]-b[0]);float lenA=axisA.Length(),lenB=axisB.Length();
        if(lenA<1||lenB<1)return Failure("The main roads are too short.");
        axisA/=lenA;axisB/=lenB;
        if(Math.Abs(axisA.Cross(axisB))<.85f)return Failure("The main roads must cross close to a right angle.");
        var crossing=Geometry2D.SegmentIntersectsSegment(Xz(a[0]),Xz(a[1]),Xz(b[0]),Xz(b[1]));
        if(crossing.VariantType!=Variant.Type.Vector2)return Failure("The two main roads do not cross.");
        var center=crossing.AsVector2();float atA=(center-Xz(a[0])).Dot(axisA),atB=(center-Xz(b[0])).Dot(axisB);
        float heightA=a[0].Lerp(a[1],atA/lenA).Y,heightB=b[0].Lerp(b[1],atB/lenB).Y;
        if(heightA-heightB<5.2f)return Failure("The bridge needs at least 5.2 meters of vertical road clearance.");
        float halfA=(float)_sections.outer_half(upper),halfB=(float)_sections.outer_half(lower);
        float distance=Math.Max(24,Math.Max(halfA,halfB)*4+12);
        distance=Math.Max(distance,(heightA-heightB)/.12f+8);
        float spareA=halfA*2+4,spareB=halfB*2+4;
        if(atA<distance+spareA||lenA-atA<distance+spareA||atB<distance+spareB||lenB-atB<distance+spareB)
            return Failure("Extend both ends of both roads to leave room for grade-limited ramps and junctions.");
        var anchorsA=new[]{a[0].Lerp(a[1],(atA-distance)/lenA),a[0].Lerp(a[1],(atA+distance)/lenA)};
        var anchorsB=new[]{b[0].Lerp(b[1],(atB-distance)/lenB),b[0].Lerp(b[1],(atB+distance)/lenB)};
        var paths=new List<Vector3[]>();
        var rampSettings=_sections.defaults("Rural Road");rampSettings["width"]=5.0;rampSettings["shoulder"]=.25;
        float rampHalf=(float)_sections.outer_half(rampSettings);
        using var placements=new WorldSettlementOperations();
        var masks=new List<Vector2[]>();
        foreach(string key in new[]{"exclusions","occupied"})
            foreach(var value in source.Get(key).AsGodotArray())
            {
                var mask=value.AsGodotDictionary();
                if(key=="exclusions"&&!Get(mask,"protected",true).AsBool())continue;
                var polygon=Get(mask,"polygon",Array.Empty<Vector2>()).AsVector2Array();if(polygon.Length>=3)masks.Add(polygon);
            }
        // Include the actual swept source paths of unrelated roads in the clearance test.
        var otherPaths=new List<(Vector3[] Points,float Half)>();int samples=0;
        for(int k=0;k<roads.Count;k++)
        {
            if(k==upperIndex||k==lowerIndex)continue;
            var other=roads[k].AsGodotDictionary();if(!Get(other,"enabled",true).AsBool())continue;
            var controls=other["points"].AsVector3Array();
            var points=Get(other,"linear_profile",false).AsBool()?controls:_geometry.sample(controls,2);
            samples+=points.Length;if(samples>65536)return Failure("The surrounding road network exceeds the interchange scan budget.");
            otherPaths.Add((points,(float)_sections.outer_half(other)));
        }
        for(int i=0;i<2;i++)for(int j=0;j<2;j++)
        {
            var from=anchorsA[i];var to=anchorsB[j];var delta=Xz(to-from);float run=delta.Length();
            if(Math.Abs(to.Y-from.Y)/run>.12f)return Failure("One ramp exceeds the 12% grade limit.");
            var side=new Vector2(-delta.Y,delta.X).Normalized()*rampHalf;
            int divisions=Math.Max(2,Mathf.CeilToInt(run/2));
            if(divisions>=512)return Failure("The interchange ramps exceed the control-point budget.");
            var points=new Vector3[divisions+1];
            for(int n=0;n<=divisions;n++)
            {
                var point=from.Lerp(to,n/(float)divisions);points[n]=point;
                foreach(var offset in new[]{Vector2.Zero,side,-side})
                {
                    using var surface=terrain(Xz(point)+offset);
                    if(surface.Count==0||point.Y<surface["height"].AsSingle()-.15f||
                        Get(surface,"water",false).AsBool()&&point.Y<Get(surface,"water_level",0.0).AsSingle()+.5f)
                        return Failure("A ramp intersects terrain, water or the terrain boundary.");
                }
            }
            if(masks.Any(mask=>placements.overlaps_road(mask,rampSettings,points)))
                return Failure("A ramp would occupy a protected or existing object footprint.");
            foreach(var other in otherPaths)for(int n=1;n<other.Points.Length;n++)
            {
                var u=Xz(other.Points[n-1]);var v=Xz(other.Points[n]);var f=Xz(from);var t=Xz(to);
                if(u.DistanceSquaredTo(v)<.000001f)continue;
                float gap=Math.Min(Math.Min(f.DistanceTo(Geometry2D.GetClosestPointToSegment(f,u,v)),t.DistanceTo(Geometry2D.GetClosestPointToSegment(t,u,v))),
                    Math.Min(u.DistanceTo(Geometry2D.GetClosestPointToSegment(u,f,t)),v.DistanceTo(Geometry2D.GetClosestPointToSegment(v,f,t))));
                if(gap<rampHalf+other.Half||Geometry2D.SegmentIntersectsSegment(f,t,u,v).VariantType==Variant.Type.Vector2)
                    return Failure("A ramp overlaps another authored road.");
            }
            paths.Add(points);
        }

        var next=_sources.copy(source);var result=next.Get("roads").AsGodotArray();var nodes=next.Get("nodes").AsGodotDictionary();
        string NewId()=>Guid.NewGuid().ToString("N");
        string[] Split(Settings original,Vector3[] endpoints,Vector3[] anchors,int index,bool elevated)
        {
            var ids=new[]{NewId(),NewId()};nodes[ids[0]]=anchors[0];nodes[ids[1]]=anchors[1];
            string[] junctions={original["from"].AsString(),ids[0],ids[1],original["to"].AsString()};
            Vector3[] points={endpoints[0],anchors[0],anchors[1],endpoints[1]};
            double offset=Get(original,"distance_start",0.0).AsDouble();
            for(int k=0;k<3;k++)
            {
                var part=original.Duplicate(true);if(k>0)part["id"]=NewId();
                part["source_family"]=Get(original,"source_family",original["id"]);
                part["from"]=junctions[k];part["to"]=junctions[k+1];part["points"]=new[]{points[k],points[k+1]};
                part["linear_profile"]=true;part["distance_start"]=offset;offset+=points[k].DistanceTo(points[k+1]);
                part["follow_terrain"]=false;
                if(elevated)
                {
                    part["auto_piers"]=true;
                    var clearances=Get(part,"pier_clearances",new GArray()).AsGodotArray().Duplicate();
                    float clearance=halfB+2;clearances.Add(new Rect2(center-Vector2.One*clearance,Vector2.One*clearance*2));
                    part["pier_clearances"]=clearances;
                }
                if(k==0)result[index]=part;else result.Add(part);
            }
            return ids;
        }
        var idsA=Split(upper,a,anchorsA,upperIndex,true);var idsB=Split(lower,b,anchorsB,lowerIndex,false);
        string interchange=NewId();
        for(int i=0;i<2;i++)for(int j=0;j<2;j++)
        {
            var ramp=rampSettings.Duplicate(true);
            ramp["id"]=NewId();ramp["name"]="Interchange ramp "+(i*2+j+1);ramp["interchange_id"]=interchange;
            ramp["from"]=idsA[i];ramp["to"]=idsB[j];ramp["points"]=paths[i*2+j];
            ramp["mode"]="Bridge";ramp["linear_profile"]=true;ramp["auto_piers"]=true;ramp["pier_spacing"]=8.0;
            ramp["max_grade"]=.12;ramp["enabled"]=true;ramp["follow_terrain"]=false;
            var clearances=new GArray();
            foreach(var anchor in new[]{anchorsA[i],anchorsB[j]})
            {float radius=Math.Max(halfA,halfB)*2+2;clearances.Add(new Rect2(Xz(anchor)-Vector2.One*radius,Vector2.One*radius*2));}
            ramp["pier_clearances"]=clearances;result.Add(ramp);
        }
        var errors=_sources.validate(next);
        return errors.Length==0?new Settings {["source"]=next,["error"]=""}:Failure(errors[0]);
    }
}
