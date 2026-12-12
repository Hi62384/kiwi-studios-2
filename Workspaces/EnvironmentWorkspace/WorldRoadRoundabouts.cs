using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;

public partial class WorldTerrainOperations
{
    // Convert a straight four-way intersection to four independently editable
    // approach roads and four one-way ring segments. The ring never passes
    // through the original intersection point.
    public Settings roundabout(RefCounted session,string id,Resource source,int first,int second)
    {
        var captured=_sources.copy(source);
        using var placement=new WorldPlacementOperations();
        string error=placement.capture(session,id,captured);
        if(error.Length>0)return Failure(error);
        if(source.Get("terrain_id").AsString().Length==0)return PlanRoundabout(captured,first,second,null);
        using var info=context(session,id,source);
        if(info["error"].AsString().Length>0)return Failure(info["error"].AsString());
        return PlanRoundabout(captured,first,second,point=>sample(info,point));
    }
    internal Settings PlanRoundabout(Resource source,int first,int second,Func<Vector2,Settings>? terrain)
    {
        var invalid=_sources.validate(source);if(invalid.Length>0)return Failure(invalid[0]);
        var roads=source.Get("roads").AsGodotArray();
        if(first<0||second<0||first>=roads.Count||second>=roads.Count||first==second)
            return Failure("Choose two distinct roads.");
        if(roads.Count>2042)return Failure("The roundabout would exceed the road budget.");
        var main=new[]{roads[first].AsGodotDictionary(),roads[second].AsGodotDictionary()};
        if(main.Any(road=>Get(road,"mode","Ground").AsString()!="Ground"||!Get(road,"enabled",true).AsBool()||
            Get(road,"locked",false).AsBool()||Get(road,"one_way",false).AsBool()))
            return Failure("Use two enabled, unlocked, bidirectional ground roads.");
        var paths=main.Select(road=>road["points"].AsVector3Array()).ToArray();
        if(paths.Any(path=>path.Length!=2))return Failure("Choose two straight, two-control-point roads.");
        Vector2 Xz(Vector3 point)=>new(point.X,point.Z);
        var a=paths[0];var b=paths[1];
        if(Math.Abs((Xz(a[1]-a[0])).Normalized().Cross((Xz(b[1]-b[0])).Normalized()))<.7f)
            return Failure("The main roads must cross at a suitable angle.");
        var hit=Geometry2D.SegmentIntersectsSegment(Xz(a[0]),Xz(a[1]),Xz(b[0]),Xz(b[1]));
        if(hit.VariantType!=Variant.Type.Vector2)return Failure("The two roads do not intersect.");
        var center=hit.AsVector2();
        float radius=Math.Max(14,(float)main.Max(road=>_sections.outer_half(road))*2.8f+6);
        var ring=_sections.defaults("Residential Street");ring["width"]=6.0;ring["lanes"]=1;ring["sidewalk"]=0.0;
        ring["curb_height"]=0.0;ring["shoulder"]=.35;ring["one_way"]=true;ring["speed_limit"]=25.0;
        float ringHalf=(float)_sections.outer_half(ring);
        var dimensions=source.Get("dimensions").AsVector2();
        if(!new Rect2(-dimensions*.5f,dimensions).Encloses(new Rect2(center-Vector2.One*(radius+ringHalf),Vector2.One*(radius+ringHalf)*2)))
            return Failure("The roundabout would leave the world bounds.");
        var anchors=new Vector3[2,2];float[] elevations=new float[2];
        for(int road=0;road<2;road++)
        {
            var points=paths[road];float length=Xz(points[1]-points[0]).Length(),at=Xz(points[0]).DistanceTo(center);
            if(length<.1f||at<radius+main[road]["width"].AsSingle()*2||length-at<radius+main[road]["width"].AsSingle()*2)
                return Failure("Extend the four road approaches to make room for the roundabout.");
            elevations[road]=points[0].Lerp(points[1],at/length).Y;
            for(int side=0;side<2;side++)anchors[road,side]=points[0].Lerp(points[1],(at+(side==0?-radius:radius))/length);
        }
        if(Math.Abs(elevations[0]-elevations[1])>.25f)return Failure("Use an at-grade road crossing.");
        for(int road=0;road<2;road++)for(int side=0;side<2;side++)
        {
            var start=paths[road][side];var end=anchors[road,side];float distance=Xz(end-start).Length();
            double grade=Get(main[road],"max_grade",.12).AsDouble();
            if(!double.IsFinite(grade)||grade<=0||Math.Abs(end.Y-start.Y)>distance*grade)
                return Failure("A roundabout approach exceeds its road's grade limit.");
            if(terrain==null)continue;
            if(distance>4096)return Failure("Split long approaches before building a roundabout.");
            int count=Math.Max(1,Mathf.CeilToInt(distance/2));var normal=Xz(end-start).Normalized().Orthogonal();
            float half=(float)_sections.outer_half(main[road]);
            for(int step=0;step<=count;step++)
            {
                var point=start.Lerp(end,step/(float)count);
                foreach(float offset in new[]{-half,0,half})
                {
                    using var surface=terrain(Xz(point)+normal*offset);
                    if(surface.Count==0||Get(surface,"water",false).AsBool()||Math.Abs(surface["height"].AsSingle()-point.Y)>.35f)
                        return Failure("Fit the four approaches to dry, sufficiently level terrain before generating the roundabout.");
                }
            }
        }
        var ordered=new List<(int Road,int Side,float Angle,Vector3 Point)>();
        for(int road=0;road<2;road++)for(int side=0;side<2;side++)
            ordered.Add((road,side,(Xz(anchors[road,side])-center).Angle(),anchors[road,side]));
        ordered=ordered.OrderBy(value=>value.Angle).ToList();
        var curves=new List<Vector3[]>();
        for(int segment=0;segment<4;segment++)
        {
            var from=ordered[segment];var to=ordered[(segment+1)%4];
            float sweep=Mathf.PosMod(to.Angle-from.Angle,Mathf.Tau);
            if(sweep*radius<12)return Failure("Two approaches are too close to create safe ring junctions.");
            int count=Math.Clamp(Mathf.CeilToInt(sweep*radius/1.5f),4,128);
            var points=new Vector3[count+1];
            for(int sampleIndex=0;sampleIndex<=count;sampleIndex++)
            {
                float t=sampleIndex/(float)count,angle=from.Angle+sweep*t;
                var radial=Vector2.FromAngle(angle);var horizontal=center+radial*radius;
                float height=Mathf.Lerp(from.Point.Y,to.Point.Y,t);
                var point=new Vector3(horizontal.X,height,horizontal.Y);
                if(sampleIndex==0)point=from.Point;else if(sampleIndex==count)point=to.Point;
                if(terrain!=null)
                {
                    foreach(float offset in new[]{-ringHalf,0,ringHalf})
                    {
                        using var surface=terrain(Xz(point)+radial*offset);
                        if(surface.Count==0||Get(surface,"water",false).AsBool()||Math.Abs(surface["height"].AsSingle()-point.Y)>.35f)
                            return Failure("The ring requires dry, sufficiently level terrain.");
                    }
                }
                if(sampleIndex>0&&Math.Abs(point.Y-points[sampleIndex-1].Y)>.12f*Xz(point-points[sampleIndex-1]).Length())
                    return Failure("The ring would exceed a 12% grade.");
                points[sampleIndex]=point;
            }
            curves.Add(points);
        }
        using var placement=new WorldSettlementOperations();
        var bounds=new Rect2(center-Vector2.One*(radius+ringHalf+4),Vector2.One*(radius+ringHalf+4)*2);
        foreach(var value in source.Get("settlements").AsGodotArray())
        {
            var town=value.AsGodotDictionary();if(!Get(town,"enabled",true).AsBool())continue;
            var pos=Xz(town["center"].AsVector3());float size=town["radius"].AsSingle();
            if(bounds.Intersects(new Rect2(pos-Vector2.One*size,Vector2.One*size*2),true))
                return Failure("Keep automatic roundabouts outside procedural settlement bounds.");
        }
        int examined=0;
        for(int i=0;i<roads.Count;i++)
        {
            if(i==first||i==second)continue;var road=roads[i].AsGodotDictionary();
            if(!Get(road,"enabled",true).AsBool())continue;
            var controls=road["points"].AsVector3Array();
            var points=Get(road,"linear_profile",false).AsBool()?controls:_geometry.sample(controls,2);
            examined+=points.Length;if(examined>65536)return Failure("The surrounding road network exceeds the scan budget.");
            for(int k=1;k<points.Length;k++)
                if(center.DistanceTo(Geometry2D.GetClosestPointToSegment(center,Xz(points[k-1]),Xz(points[k])))<
                    radius+ringHalf+_sections.outer_half(road))
                    return Failure("Another road occupies the roundabout site.");
        }
        foreach(string key in new[]{"exclusions","occupied"})
            foreach(var row in source.Get(key).AsGodotArray())
            {
                var mask=row.AsGodotDictionary();if(key=="exclusions"&&!Get(mask,"protected",true).AsBool())continue;
                var polygon=Get(mask,"polygon",Array.Empty<Vector2>()).AsVector2Array();
                if(polygon.Length>=3&&curves.Any(path=>placement.overlaps_road(polygon,ring,path)))
                    return Failure("The roundabout overlaps a protected or existing-object footprint.");
            }
        var next=_sources.copy(source);var result=next.Get("roads").AsGodotArray();var nodes=next.Get("nodes").AsGodotDictionary();
        string group=Guid.NewGuid().ToString("N");var anchorIds=new string[2,2];
        for(int road=0;road<2;road++)for(int side=0;side<2;side++)
        {
            string node=group+":node:"+road+":"+side;anchorIds[road,side]=node;nodes[node]=anchors[road,side];
            var original=main[road];var part=original.Duplicate(true);
            part["roundabout_id"]=group;part["source_family"]=Get(original,"source_family",original["id"]);
            part["linear_profile"]=true;part["follow_terrain"]=false;
            if(side==0)
            {
                part["to"]=node;part["points"]=new[]{paths[road][0],anchors[road,0]};result[road==0?first:second]=part;
            }
            else
            {
                part["id"]=group+":approach:"+road;part["from"]=node;part["points"]=new[]{anchors[road,1],paths[road][1]};
                part["distance_start"]=Get(original,"distance_start",0.0).AsDouble()+paths[road][0].DistanceTo(anchors[road,1]);result.Add(part);
            }
        }
        for(int segment=0;segment<4;segment++)
        {
            var from=ordered[segment];var to=ordered[(segment+1)%4];var part=ring.Duplicate(true);
            part["id"]=group+":ring:"+segment;part["name"]="Roundabout ring "+(segment+1);part["roundabout_id"]=group;
            part["from"]=anchorIds[from.Road,from.Side];part["to"]=anchorIds[to.Road,to.Side];part["points"]=curves[segment];
            part["mode"]="Ground";part["linear_profile"]=true;part["follow_terrain"]=false;
            part["enabled"]=true;part["max_grade"]=.12;result.Add(part);
        }
        var errors=_sources.validate(next);
        return errors.Length==0?new Settings {["source"]=next,["error"]=""}:Failure(errors[0]);
    }
}
