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
        var captured=_sources.copy(source);
        using var placement=new WorldPlacementOperations();
        string error=placement.capture(session,id,captured);
        if(error.Length>0)return Failure(error);
        return PlanDiamond(captured,upperIndex,lowerIndex,point=>sample(info,point));
    }

    internal Settings PlanDiamond(Resource source,int upperIndex,int lowerIndex,Func<Vector2,Settings> terrain)
    {
        var invalid=_sources.validate(source);if(invalid.Length>0)return Failure(invalid[0]);
        var roads=source.Get("roads").AsGodotArray();
        if(upperIndex<0||lowerIndex<0||upperIndex>=roads.Count||lowerIndex>=roads.Count||upperIndex==lowerIndex)
            return Failure("Choose two distinct roads.");
        if(roads.Count>2040)return Failure("The interchange would exceed the road budget.");
        var upper=roads[upperIndex].AsGodotDictionary();var lower=roads[lowerIndex].AsGodotDictionary();
        bool lowerElevated=Get(lower,"mode","Ground").AsString()=="Bridge";
        if(Get(upper,"mode","Ground").AsString()!="Bridge"||(!lowerElevated&&Get(lower,"mode","Ground").AsString()!="Ground")||
            !Get(upper,"enabled",true).AsBool()||!Get(lower,"enabled",true).AsBool())
            return Failure("Choose a higher bridge and a lower enabled ground road or bridge.");
        if(Get(upper,"locked",false).AsBool()||Get(lower,"locked",false).AsBool())return Failure("Unlock both roads before building an interchange.");
        if(Get(upper,"one_way",false).AsBool()||Get(lower,"one_way",false).AsBool())return Failure("This interchange requires two bidirectional main roads.");
        var a=RoadInterchangePath.Create(upper,_geometry);var b=RoadInterchangePath.Create(lower,_geometry);
        if(a==null||b==null)return Failure("The main roads exceed the bounded path budget or contain invalid vertical segments. Split or simplify them.");
        Vector2 Xz(Vector3 point)=>RoadInterchangePath.Xz(point);
        if(!RoadInterchangePath.SingleCrossing(a,b,out float atA,out float atB,out var center))
            return Failure("The two main roads must have exactly one non-collinear crossing.");
        var axisA=a.Tangent(atA);var axisB=b.Tangent(atB);
        float sine=Math.Abs(axisA.Cross(axisB));
        if(sine<.7f)return Failure("The local road directions must cross at a suitable angle.");
        float heightA=a.At(atA).Y,heightB=b.At(atB).Y;
        if(heightA-heightB<WorldRoadOverpasses.DeckClearance)return Failure("The higher deck needs at least 5.2 meters of vertical road clearance.");
        float halfA=(float)_sections.outer_half(upper),halfB=(float)_sections.outer_half(lower);
        float distance=Math.Max(24,Math.Max(halfA,halfB)*4+12);
        distance=Math.Max(distance,(heightA-heightB)/.12f+8);
        float spareA=halfA*2+4,spareB=halfB*2+4;
        if(atA<distance+spareA||a.Length-atA<distance+spareA||atB<distance+spareB||b.Length-atB<distance+spareB)
            return Failure("Extend the main roads to leave room for grade-limited ramps and junctions.");
        // Check the actual retained road surface. Existing grade and curvature
        // are retained exactly as a sampled editable linear profile.
        string ValidatePath(RoadInterchangePath path,Settings road,bool elevated)
        {
            float half=(float)_sections.outer_half(road);
            float grade=Get(road,"max_grade",.12).AsSingle();
            if(!float.IsFinite(grade)||grade<=0)return "Main-road grade limits must be positive.";
            for(int i=0;i<path.Points.Length;i++)
            {
                var point=path.Points[i];var normal=path.Tangent(path.Arc[i]).Orthogonal();
                if(i>0&&Math.Abs(point.Y-path.Points[i-1].Y)>grade*(path.Arc[i]-path.Arc[i-1])+.01f)
                    return "A retained main-road section exceeds its maximum grade.";
                foreach(float offset in new[]{-half,0,half})
                {
                    using var surface=terrain(Xz(point)+normal*offset);
                    if(surface.Count==0)return "The main road leaves the terrain boundary.";
                    float ground=surface["height"].AsSingle();
                    bool water=Get(surface,"water",false).AsBool();
                    if(!elevated&&(Math.Abs(point.Y-ground)>.35f||water))
                        return "Fit the lower ground road to a dry terrain grade first.";
                    if(elevated&&(point.Y<ground-.15f||water&&point.Y<Get(surface,"water_level",ground).AsSingle()+.5f))
                        return "A main-road bridge intersects terrain or water.";
                }
            }
            return "";
        }
        string error=ValidatePath(a,upper,true);if(error.Length>0)return Failure(error);
        error=ValidatePath(b,lower,lowerElevated);if(error.Length>0)return Failure(error);
        var anchorsA=new[]{a.At(atA-distance),a.At(atA+distance)};
        var anchorsB=new[]{b.At(atB-distance),b.At(atB+distance)};
        var bounds=new Rect2(center,Vector2.Zero);
        foreach(var point in anchorsA.Concat(anchorsB))bounds=bounds.Expand(Xz(point));
        bounds=bounds.Grow(Math.Max(halfA,halfB)+4);
        if(!new Rect2(-source.Get("dimensions").AsVector2()*.5f,source.Get("dimensions").AsVector2()).Encloses(bounds))
            return Failure("The interchange would leave the world bounds.");
        foreach(var entry in source.Get("settlements").AsGodotArray())
        {
            var town=entry.AsGodotDictionary();if(!Get(town,"enabled",true).AsBool())continue;
            var townCenter=Xz(town["center"].AsVector3());float radius=town["radius"].AsSingle();
            if(bounds.Intersects(new Rect2(townCenter-Vector2.One*radius,Vector2.One*radius*2),true))
                return Failure("Reserve the interchange outside existing procedural settlement bounds.");
        }
        using var placement=new WorldSettlementOperations();
        var masks=new List<Vector2[]>();
        foreach(string key in new[]{"exclusions","occupied"})foreach(var value in source.Get(key).AsGodotArray())
        {
            var mask=value.AsGodotDictionary();if(key=="exclusions"&&!Get(mask,"protected",true).AsBool())continue;
            var polygon=Get(mask,"polygon",Array.Empty<Vector2>()).AsVector2Array();
            if(polygon.Length<3)continue;
            var box=new Rect2(polygon[0],Vector2.Zero);foreach(var point in polygon)box=box.Expand(point);
            if(box.Intersects(bounds,true))masks.Add(polygon);
        }
        var rampSettings=_sections.defaults("Rural Road");rampSettings["width"]=5.0;rampSettings["shoulder"]=.25;
        float rampHalf=(float)_sections.outer_half(rampSettings);
        var paths=new List<Vector3[]>();var clearances=new List<Rect2>[6];for(int i=0;i<clearances.Length;i++)clearances[i]=new();
        var surfaces=new List<(Vector3[] Points,float Half,bool Elevated)>{(a.Points,halfA,true),(b.Points,halfB,lowerElevated)};
        float junctionRadius=Math.Max(halfA,halfB)*2+5;
        void AddClear(int index,Rect2 rect)
        {
            // Merge adjacent pier-exclusion strips; cap the authored list size.
            for(int i=0;i<clearances[index].Count;i++)
                if(clearances[index][i].Grow(.1f).Intersects(rect,true)){clearances[index][i]=clearances[index][i].Merge(rect);return;}
            if(clearances[index].Count>=256)throw new InvalidOperationException("Interchange exceeds the support-clearance budget.");
            clearances[index].Add(rect);
        }
        bool NearJunction(RoadSweptClearance.Contact contact,Vector3[] joints)=>
            joints.Any(joint=>Xz(joint).DistanceTo(contact.OnA)<=junctionRadius&&Xz(joint).DistanceTo(contact.OnB)<=junctionRadius);
        string CheckPair(int one,int two,Vector3[] joints)
        {
            var first=surfaces[one];var second=surfaces[two];
            foreach(var contact in RoadSweptClearance.Contacts(first.Points,second.Points,first.Half+second.Half))
            {
                if(NearJunction(contact,joints))continue;
                if(first.Elevated&&contact.Above>=WorldRoadOverpasses.DeckClearance-.01f)
                {AddClear(one,RoadSweptClearance.Bounds(second.Points[contact.B-1],second.Points[contact.B]).Grow(second.Half+1));continue;}
                if(second.Elevated&&contact.Below>=WorldRoadOverpasses.DeckClearance-.01f)
                {AddClear(two,RoadSweptClearance.Bounds(first.Points[contact.A-1],first.Points[contact.A]).Grow(first.Half+1));continue;}
                return "Road surfaces overlap without a shared junction or sufficient vertical clearance.";
            }
            return "";
        }
        try
        {
            error=CheckPair(0,1,Array.Empty<Vector3>());if(error.Length>0)return Failure(error);
            for(int i=0;i<2;i++)for(int j=0;j<2;j++)
            {
                var from=anchorsA[i];var to=anchorsB[j];var chord=Xz(to-from);float run=chord.Length();
                if(run<12)return Failure("The selected anchors leave too little room for an interchange ramp.");
                // Cubic controls introduce gentle curvature while retaining a
                // non-tangent departure angle at the native junction.
                var heading=chord/run;
                var inDirection=(heading*.8f+a.Tangent(atA+(i==0?-distance:distance))*(i==0?.2f:-.2f)).Normalized();
                var outDirection=(heading*.8f+b.Tangent(atB+(j==0?-distance:distance))*(j==0?-.2f:.2f)).Normalized();
                Vector2 u=Xz(from),v=Xz(to),c1=u+inDirection*run*.32f,c2=v-outDirection*run*.32f;
                int count=Math.Max(4,Mathf.CeilToInt(run/1.8f));if(count>=512)return Failure("The ramp exceeds the control-point budget.");
                var horizontal=new Vector2[count+1];var arc=new float[count+1];
                for(int k=0;k<=count;k++)
                {
                    float t=k/(float)count,s=1-t;
                    horizontal[k]=u*s*s*s+3*c1*s*s*t+3*c2*s*t*t+v*t*t*t;
                    if(k>0)arc[k]=arc[k-1]+horizontal[k-1].DistanceTo(horizontal[k]);
                }
                if(Math.Abs(to.Y-from.Y)/arc[^1]>.12f)return Failure("One ramp exceeds the 12% grade limit.");
                var points=new Vector3[count+1];
                for(int k=0;k<=count;k++)
                {
                    var point=new Vector3(horizontal[k].X,Mathf.Lerp(from.Y,to.Y,arc[k]/arc[^1]),horizontal[k].Y);
                    if(k==0)point=from;else if(k==count)point=to;
                    points[k]=point;
                    var side=(horizontal[Math.Min(k+1,count)]-horizontal[Math.Max(0,k-1)]).Normalized().Orthogonal()*rampHalf;
                    foreach(var offset in new[]{Vector2.Zero,side,-side})
                    {
                        using var sample=terrain(Xz(point)+offset);
                        if(sample.Count==0||point.Y<sample["height"].AsSingle()-.15f||
                            Get(sample,"water",false).AsBool()&&point.Y<Get(sample,"water_level",0.0).AsSingle()+.5f)
                            return Failure("A ramp intersects terrain, water or the terrain boundary.");
                    }
                }
                if(masks.Any(mask=>placement.overlaps_road(mask,rampSettings,points)))
                    return Failure("A ramp would occupy a protected or existing-object footprint.");
                int index=surfaces.Count;surfaces.Add((points,rampHalf,true));
                error=CheckPair(index,0,new[]{from});if(error.Length>0)return Failure(error);
                error=CheckPair(index,1,new[]{to});if(error.Length>0)return Failure(error);
                for(int prior=0;prior<paths.Count;prior++)
                {
                    var joints=new List<Vector3>();
                    if(prior/2==i)joints.Add(from);if(prior%2==j)joints.Add(to);
                    error=CheckPair(index,prior+2,joints.ToArray());if(error.Length>0)return Failure(error);
                }
                foreach(var anchor in new[]{from,to})AddClear(index,new Rect2(Xz(anchor)-Vector2.One*junctionRadius,Vector2.One*junctionRadius*2));
                // Both main bridges need their own support masks at ramp junctions.
                AddClear(0,new Rect2(Xz(from)-Vector2.One*junctionRadius,Vector2.One*junctionRadius*2));
                if(lowerElevated)AddClear(1,new Rect2(Xz(to)-Vector2.One*junctionRadius,Vector2.One*junctionRadius*2));
                paths.Add(points);
            }
            int sampled=0;
            for(int roadIndex=0;roadIndex<roads.Count;roadIndex++)
            {
                if(roadIndex==upperIndex||roadIndex==lowerIndex)continue;
                var road=roads[roadIndex].AsGodotDictionary();if(!Get(road,"enabled",true).AsBool()||Get(road,"mode","Ground").AsString()=="Tunnel")continue;
                var controls=road["points"].AsVector3Array();
                var otherBounds=new Rect2(Xz(controls[0]),Vector2.Zero);
                foreach(var point in controls)otherBounds=otherBounds.Expand(Xz(point));
                float half=(float)_sections.outer_half(road);
                if(!otherBounds.Grow(half+8).Intersects(bounds,true))continue;
                var other=RoadInterchangePath.Create(road,_geometry);
                if(other==null)return Failure("Simplify nearby road paths before planning an interchange.");
                sampled+=other.Points.Length;if(sampled>16384)return Failure("The surrounding road network exceeds the interchange scan budget.");
                for(int ramp=0;ramp<paths.Count;ramp++)
                    foreach(var contact in RoadSweptClearance.Contacts(paths[ramp],other.Points,rampHalf+half))
                    {
                        if(contact.Above<WorldRoadOverpasses.DeckClearance-.01f)
                            return Failure("A ramp overlaps another authored road or its possible support columns.");
                        AddClear(ramp+2,RoadSweptClearance.Bounds(other.Points[contact.B-1],other.Points[contact.B]).Grow(half+1));
                    }
                for(int main=0;main<2;main++)
                {
                    if(!surfaces[main].Elevated)continue;
                    var path=surfaces[main].Points;
                    foreach(var contact in RoadSweptClearance.Contacts(path,other.Points,surfaces[main].Half+half))
                        if(contact.Above>=WorldRoadOverpasses.DeckClearance-.01f)
                            AddClear(main,RoadSweptClearance.Bounds(other.Points[contact.B-1],other.Points[contact.B]).Grow(half+1));
                }
            }
        }
        catch(InvalidOperationException ex){return Failure(ex.Message);}
        var next=_sources.copy(source);var result=next.Get("roads").AsGodotArray();var nodes=next.Get("nodes").AsGodotDictionary();
        string group=Guid.NewGuid().ToString("N");
        string[]? Split(Settings original,RoadInterchangePath path,float at,int index,int maskIndex,bool elevated)
        {
            float[] distances={0,at-distance,at+distance,path.Length};
            var parts=new Vector3[3][];
            for(int k=0;k<3;k++){parts[k]=path.Slice(distances[k],distances[k+1]);if(parts[k].Length>512)return null;}
            var ids=new[]{group+":main:"+maskIndex+":0",group+":main:"+maskIndex+":1"};
            nodes[ids[0]]=parts[0][^1];nodes[ids[1]]=parts[1][^1];
            string[] junctions={original["from"].AsString(),ids[0],ids[1],original["to"].AsString()};
            double offset=Get(original,"distance_start",0.0).AsDouble();
            for(int k=0;k<3;k++)
            {
                var part=original.Duplicate(true);if(k>0)part["id"]=group+":road:"+maskIndex+":"+k;
                part["source_family"]=Get(original,"source_family",original["id"]);part["interchange_group"]=group;
                part["from"]=junctions[k];part["to"]=junctions[k+1];part["points"]=parts[k];
                part["linear_profile"]=true;part["distance_start"]=offset;offset+=RoadInterchangePath.Distance3D(parts[k]);part["follow_terrain"]=false;
                if(elevated)
                {
                    part["auto_piers"]=true;
                    var pierMasks=Get(part,"pier_clearances",new GArray()).AsGodotArray().Duplicate();
                    foreach(var rect in clearances[maskIndex])pierMasks.Add(rect);
                    part["pier_clearances"]=pierMasks;
                }
                if(k==0)result[index]=part;else result.Add(part);
            }
            return ids;
        }
        var idsA=Split(upper,a,atA,upperIndex,0,true);var idsB=Split(lower,b,atB,lowerIndex,1,lowerElevated);
        if(idsA==null||idsB==null)return Failure("A split section exceeds 512 editable points. Simplify the main roads.");
        for(int i=0;i<2;i++)for(int j=0;j<2;j++)
        {
            int index=i*2+j;var ramp=rampSettings.Duplicate(true);
            ramp["id"]=group+":ramp:"+index;ramp["name"]="Interchange ramp "+(index+1);ramp["interchange_id"]=group;
            ramp["from"]=idsA[i];ramp["to"]=idsB[j];ramp["points"]=paths[index];
            ramp["mode"]="Bridge";ramp["linear_profile"]=true;ramp["auto_piers"]=true;ramp["pier_spacing"]=8.0;
            ramp["max_grade"]=.12;ramp["enabled"]=true;ramp["follow_terrain"]=false;
            var pierMasks=new GArray();foreach(var rect in clearances[index+2])pierMasks.Add(rect);
            ramp["pier_clearances"]=pierMasks;result.Add(ramp);
        }
        var errors=_sources.validate(next);
        return errors.Length==0?new Settings {["source"]=next,["error"]=""}:Failure(errors[0]);
    }
}
