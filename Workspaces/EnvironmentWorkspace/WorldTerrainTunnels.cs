using Godot;
using System;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;

public partial class WorldTerrainOperations
{
    public Settings tunnel_terrain(RefCounted session, string id, Resource source, int index)
    {
        var roads = source.Get("roads").AsGodotArray();
        if (index < 0 || index >= roads.Count) return Failure("Choose an existing road.");
        var road = roads[index].AsGodotDictionary();
        if (Get(road, "mode", "Ground").AsString() != "Ground")
            return Failure("Select a ground road to find a tunnel.");
        if (!Get(road, "enabled", true).AsBool())
            return Failure("Enable the road before finding its tunnel.");
        float grade = Get(road, "max_grade", .12).AsSingle();
        if (!float.IsFinite(grade) || grade <= 0)
            return Failure("The selected road needs a positive maximum grade.");
        var points = RoadTunnelGeometry.Sample(road,_geometry);
        if (points.Length < 2) return Failure("A tunnel needs two road endpoints.");
        for (int point = 1; point < points.Length; point++)
        {
            var segment = points[point] - points[point - 1];
            if (Math.Abs(segment.Y) > new Vector2(segment.X, segment.Z).Length() * grade + .0001f)
                return Failure("The selected path exceeds its maximum grade. Lower the grade before choosing a tunnel.");
        }
        var next = _sources.copy(source);
        var changed = next.Get("roads").AsGodotArray()[index].AsGodotDictionary();
        changed["mode"] = "Tunnel";
        changed["follow_terrain"] = false;
        var plan = tunnels_plan(session, id, next);
        return plan["error"].AsString().Length == 0
            ? new Settings { ["source"] = next, ["error"] = "" }
            : Failure(plan["error"].AsString());
    }

    public Settings tunnels_plan(RefCounted session,string id,Resource source)
    {
        string terrainId=source.Get("terrain_id").AsString();var original=_documents.terrain(session.Get("document").As<Resource>(),terrainId);bool needed=false;var roads=source.Get("roads").AsGodotArray();foreach(var value in roads){var road=value.AsGodotDictionary();needed|=Get(road,"enabled",true).AsBool()&&Get(road,"mode","Ground").AsString()=="Tunnel";}if(original!=null)foreach(var value in original.Get("caves").AsGodotArray()){var cave=value.As<Resource>();needed|=cave.HasMeta("world_road_owner")&&cave.GetMeta("world_road_owner").AsString()==id;}if(!needed)return Failure("");var info=context(session,id,source);if(info["error"].AsString().Length>0)return info;var caves=original!.Get("caves").AsGodotArray().Duplicate();caves.Clear();var portals=new Settings();var frames=new Settings();foreach(var value in original.Get("caves").AsGodotArray()){var cave=value.As<Resource>();if(!cave.HasMeta("world_road_owner")||cave.GetMeta("world_road_owner").AsString()!=id)caves.Add(cave);}
        foreach(var value in roads)
        {
            var road=value.AsGodotDictionary();if(!Get(road,"enabled",true).AsBool()||Get(road,"mode","Ground").AsString()!="Tunnel")continue;var points=RoadTunnelGeometry.Sample(road,_geometry);if(points.Length<2)return Failure("Simplify the tunnel path or split it into shorter roads.");double width=road["width"].AsDouble(),height=width*.65+2,radius=Math.Sqrt(Math.Pow(width*.5+.35,2)+Math.Pow(height*.5,2));foreach(var endpoint in new[]{points[0],points[^1]}){var ground=sample(info,new Vector2(endpoint.X,endpoint.Z));if(ground.Count==0||ground["height"].AsDouble()>endpoint.Y+.3)return Failure("Extend both tunnel endpoints beyond the hillside so the entrances can open to the surface.");}
            var portalPoints=new List<Vector3>();var portalFrames=new Godot.Collections.Array();bool lastInside=false;var previous=points[0];double previousDepth=-1;foreach(var point in points){var ground=sample(info,new Vector2(point.X,point.Z));if(ground.Count==0)return Failure("The tunnel must stay within its referenced terrain.");double depth=ground["height"].AsDouble()-point.Y-height*.5-radius+.3;bool inside=depth>0;if(inside!=lastInside){double t=Math.Clamp(-previousDepth/Math.Max(.00001,Math.Abs(depth-previousDepth))*(depth>previousDepth?1:-1),0,1);var entrance=previous.Lerp(point,(float)t);portalPoints.Add(entrance);portalFrames.Add(new Settings {["position"]=entrance,["direction"]=(point-previous).Normalized()});lastInside=inside;}previous=point;previousDepth=depth;}
            if(portalPoints.Count<2)return Failure("This road does not pass beneath enough terrain to form a tunnel. Use a ground road or lower its elevation.");portals[road["id"]]=portalPoints.ToArray();frames[road["id"]]=portalFrames;var path=new List<Vector3>();var toGround=info["to_ground"].AsTransform3D();var scale=toGround.Basis.Scale.Abs();double localRadius=radius*Math.Max(scale.X,Math.Max(scale.Y,scale.Z));for(int index=0;index<points.Length;index++){if(index>0&&index<points.Length-1&&(points[index]-points[index-1]).Normalized().Dot((points[index+1]-points[index]).Normalized())>.9995)continue;path.Add(toGround*(points[index]+Vector3.Up*(float)(height*.5)));}path[0]-=(path[1]-path[0]).Normalized()*(float)localRadius;path[^1]+=(path[^1]-path[^2]).Normalized()*(float)localRadius;var cave=new KiwiTerrainCave();cave.Set("cave_id",id+":tunnel:"+road["id"].AsString());cave.Set("title","Road tunnel · "+Get(road,"name","Road").AsString());cave.Set("radius",localRadius);cave.Set("radius_variation",0.0);cave.Set("roughness",0.0);cave.Set("junction_smoothing",.1);cave.Get("paths").AsGodotArray().Add(path.ToArray());cave.SetMeta("world_road_owner",id);caves.Add(cave);
        }
        return new Settings {["error"]="",["id"]=source.Get("terrain_id"),["source"]=original,["signature"]=_terrain.signature(original),["portal_points"]=portals,["portal_frames"]=frames,["settings"]=new Settings {["caves"]=caves}};
    }
}
