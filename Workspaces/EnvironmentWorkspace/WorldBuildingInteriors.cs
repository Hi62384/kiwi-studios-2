using Godot;
using System;
using System.Linq;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;

public partial class WorldSettlementOperations
{
    // Keep open-plan buildings as the legacy default. Opted-in district interiors
    // are authored floor data, not transient decoration; streamed detail uses the
    // same source. On insufficient floor area, retain the existing open-plan source.
    internal static Resource? InteriorLayout(Resource authored,int requested,string category)
    {
        if(requested<=0)return null;
        using var layout=new BuildingLayoutOperations();
        var floors=authored.Get("floors").AsGodotArray();
        int levels=floors.Count;
        string[] types=Enumerable.Range(0,Math.Clamp(requested,2,12)).Select(i=>category switch
        {
            "Commercial" or "Downtown" or "Mixed Use"=>new[]{"Reception","Office","Meeting room","Office","Service room"}[i%5],
            "Industrial"=>new[]{"Work area","Storage","Office","Utility"}[i%4],
            "Civic"=>new[]{"Lobby","Hall","Office","Service room"}[i%4],
            _=>new[]{"Living area","Kitchen","Bedroom","Bedroom","Bathroom"}[i%5]
        }).ToArray();
        using var result=layout.generate(authored,Math.Clamp(requested,2,12),levels>1?2.8:1.2,types,Array.Empty<float>());
        if(result["errors"].AsStringArray().Length>0||result["source"].AsGodotObject() is not Resource next)return null;
        var nextFloors=next.Get("floors").AsGodotArray();
        if(levels>1)
        {
            Rect2? common=null;
            foreach(var row in nextFloors)
            {
                var floor=row.AsGodotDictionary();
                var hall=floor["rooms"].AsGodotArray().Select(value=>value.AsGodotDictionary()).FirstOrDefault(room=>room["id"].AsString()=="hall");
                if(hall==null)return null;
                var polygon=hall["polygon"].AsVector2Array();if(polygon.Length!=4)return null;
                var bounds=new Rect2(polygon[0],Vector2.Zero);foreach(var p in polygon)bounds=bounds.Expand(p);
                common=common.HasValue?common.Value.Intersection(bounds):bounds;
            }
            var corridor=common!.Value;
            bool alongZ=corridor.Size.Y>=corridor.Size.X;
            float cross=alongZ?corridor.Size.X:corridor.Size.Y,run=alongZ?corridor.Size.Y:corridor.Size.X;
            float wall=next.Get("wall_thickness").AsSingle();
            if(cross<2.5f+wall)return null;
            for(int level=0;level<levels-1;level++)
            {
                var low=nextFloors[level].AsGodotDictionary();var high=nextFloors[level+1].AsGodotDictionary();
                double rise=high["elevation"].AsDouble()-low["elevation"].AsDouble();
                if(rise<=0)return null;
                int steps=Math.Max(2,(int)Math.Ceiling(rise/.175));
                float length=(float)Math.Max(4,steps*.24);
                if(run<length+2.4f)return null;
                // Fit the stair along one edge of the corridor, preserving a
                // pedestrian aisle. Alternate direction for stacked landings.
                float side=(alongZ?corridor.Position.X:corridor.Position.Y)+.55f+wall*.5f;
                float start=(alongZ?corridor.Position.Y:corridor.Position.X)+1.2f;
                if(level%2==1)start+=length;
                var position=alongZ?new Vector2(side,start):new Vector2(start,side);
                float yaw=alongZ?(level%2==0?0:180):(level%2==0?90:-90);
                var stair=new Settings {["id"]="core:"+level,["from"]=low["id"],["to"]=high["id"],["type"]=0,
                    ["position"]=position,["width"]=.9,["length"]=length,["steps"]=steps,["yaw"]=yaw};
                next.Get("stairs").AsGodotArray().Add(stair);
            }
        }
        using var graph=layout.connectivity(next);
        if(graph["reachable"].AsGodotDictionary().Count!=graph["regions"].AsGodotDictionary().Count)return null;
        return next;
    }
}
