using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;

// Compact lane offsets reference the existing road centerline rather than
// duplicating sampled geometry. Connections are directed and deterministic.
internal static class RoadLaneConnectivity
{
    private sealed record Lane(string Id,string Edge,string Source,string Start,string End,int Ordinal,int Count,float Offset,
        Vector3 In,Vector3 Out,Vector3 StartPoint,Vector3 EndPoint,float Width,bool Forward);
    internal static Settings Build(GArray edges,Func<bool> cancelled)
    {
        const int laneBudget=65536,connectionBudget=200000;
        var lanes=new GArray();var links=new GArray();
        var arrivals=new Dictionary<string,List<Lane>>(StringComparer.Ordinal);
        var departures=new Dictionary<string,List<Lane>>(StringComparer.Ordinal);
        Vector3 Horizontal(Vector3 v)=>new Vector3(v.X,0,v.Z).Normalized();
        Vector3 Side(Vector3 v)=>new(-v.Z,0,v.X);
        void Add(Dictionary<string,List<Lane>> map,string key,Lane lane)
        {if(!map.TryGetValue(key,out var values))map[key]=values=new();values.Add(lane);}
        foreach(var row in edges)
        {
            if(cancelled())return new Settings {["cancelled"]=true};
            var edge=row.AsGodotDictionary();var points=edge["points"].AsVector3Array();
            if(points.Length<2)continue;
            int count=Math.Clamp(edge.GetValueOrDefault("lanes",2).AsInt32(),1,12);
            float width=edge.GetValueOrDefault("width",6.0).AsSingle()/count;
            bool oneWay=edge.GetValueOrDefault("one_way",false).AsBool();
            string id=edge["id"].AsString(),source=edge.GetValueOrDefault("source_road_id",id).AsString();
            string from=edge["from"].AsString(),to=edge["to"].AsString();
            var startDirection=Horizontal(points[1]-points[0]);var endDirection=Horizontal(points[^1]-points[^2]);
            foreach(bool forward in oneWay?new[]{true}:new[]{true,false})
            {
                int directionCount=oneWay?count:count==1?1:forward?(count+1)/2:count/2;
                for(int lane=0;lane<directionCount;lane++)
                {
                    if(lanes.Count>=laneBudget)return new Settings {["lanes"]=lanes,["connections"]=links,["limited"]=true};
                    float offset=count==1?0:oneWay?(lane+.5f-count*.5f)*width:
                        forward?(count-directionCount+lane+.5f-count*.5f)*width:(directionCount-lane-.5f-count*.5f)*width;
                    string laneId=id+(forward?":f:":":r:")+lane;
                    var entry=new Lane(laneId,id,source,forward?from:to,forward?to:from,lane,directionCount,offset,
                        forward?startDirection:-endDirection,forward?endDirection:-startDirection,
                        forward?points[0]+Side(startDirection)*offset:points[^1]+Side(endDirection)*offset,
                        forward?points[^1]+Side(endDirection)*offset:points[0]+Side(startDirection)*offset,width,forward);
                    Add(departures,entry.Start,entry);Add(arrivals,entry.End,entry);
                    lanes.Add(new Settings {["id"]=laneId,["edge"]=id,["from"]=entry.Start,["to"]=entry.End,["offset"]=offset,
                        ["width"]=width,["forward"]=forward,["ordinal"]=lane,["speed_limit"]=edge.GetValueOrDefault("speed_limit",30.0)});
                }
            }
        }
        foreach(var node in arrivals.OrderBy(pair=>pair.Key,StringComparer.Ordinal))
        {
            if(cancelled())return new Settings {["cancelled"]=true};
            if(!departures.TryGetValue(node.Key,out var outgoing))continue;
            var groups=outgoing.GroupBy(lane=>(lane.Edge,lane.Forward)).Select(group=>group.OrderBy(lane=>lane.Ordinal).ToArray()).ToArray();
            foreach(var arrival in node.Value)
            {
                var choices=groups.Where(group=>group[0].Edge!=arrival.Edge&&arrival.Out.Dot(group[0].In)>-.98f)
                    .Select(group=>(Lanes:group,Dot:arrival.Out.Dot(group[0].In),Turn:arrival.Out.Cross(group[0].In).Y)).ToArray();
                if(choices.Length==0)continue;
                float straightest=choices.Max(choice=>choice.Dot);
                foreach(var choice in choices)
                {
                    bool straight=choice.Dot>.85f||choice.Dot>=straightest-.001f;
                    // Inner lane takes left turns, outer lane takes right turns;
                    // every approach retains at least its best forward option.
                    if(!straight&&(choice.Turn>0?arrival.Ordinal!=0:arrival.Ordinal!=arrival.Count-1))continue;
                    var target=choice.Lanes[Math.Clamp((int)Math.Floor((arrival.Ordinal+.5)*choice.Lanes.Length/arrival.Count),0,choice.Lanes.Length-1)];
                    string kind=choice.Dot>.85f?(arrival.Count==target.Count?"through":"merge"):choice.Turn>0?"left":"right";
                    if(links.Count>=connectionBudget)return new Settings {["lanes"]=lanes,["connections"]=links,["limited"]=true};
                    links.Add(new Settings {["from"]=arrival.Id,["to"]=target.Id,["node"]=node.Key,["kind"]=kind,
                        ["from_position"]=arrival.EndPoint,["to_position"]=target.StartPoint});
                }
            }
        }
        return new Settings {["lanes"]=lanes,["connections"]=links,["limited"]=false};
    }
}
