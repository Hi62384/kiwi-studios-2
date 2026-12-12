using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;

// A derived, bounded report; it never changes generated or authored geometry.
internal static class WorldQualityReport
{
    internal static IEnumerable<WorldRoadDiagnostics.Finding> PlotFindings(GArray plots,GArray blocks,Func<bool> cancelled)
    {
        var byId=new Dictionary<string,Vector2[]>(StringComparer.Ordinal);
        foreach(var row in blocks)
        {
            var block=row.AsGodotDictionary();byId[block["id"].AsString()]=block["polygon"].AsVector2Array();
        }
        using var operations=new WorldBlockOperations();
        foreach(var row in plots)
        {
            if(cancelled())yield break;
            var plot=row.AsGodotDictionary();var polygon=plot["polygon"].AsVector2Array();
            var pose=plot["pose"].AsTransform3D();
            if(!operations.contains_rectangle(polygon,pose,plot["width"].AsDouble(),plot["depth"].AsDouble()))
                yield return new(WorldRoadDiagnostics.Kind.BuildingOutsidePlot,"A generated building footprint extends outside its plot.",pose.Origin);
            if(byId.TryGetValue(plot.GetValueOrDefault("block","").AsString(),out var block))
            {
                double expected=Math.Abs(operations.area(polygon)),covered=0;
                foreach(var clipped in Geometry2D.IntersectPolygons(polygon,block))covered+=Math.Abs(operations.area(clipped));
                if(expected-covered>Math.Max(.01,expected*.0001))
                    yield return new(WorldRoadDiagnostics.Kind.PlotOutsideBlock,"A generated plot extends outside its block.",pose.Origin);
            }
        }
    }
    internal static Settings Create(Resource source,Settings layout,Settings graph,Func<bool> cancelled,Resource? document=null)
    {
        var plots=layout["plots"].AsGodotArray();var blocks=layout["blocks"].AsGodotArray();
        var protectedAreas=source.Get("exclusions").AsGodotArray();var occupied=source.Get("occupied").AsGodotArray();
        int samples=0;
        foreach(var row in graph["edges"].AsGodotArray())
        {
            if(cancelled())return new Settings();
            samples+=row.AsGodotDictionary()["points"].AsVector3Array().Length;
            if(samples>8192)break;
        }
        bool detailed=samples<=8192&&plots.Count<=1024&&protectedAreas.Count+occupied.Count<=1024;
        var terrain=detailed?source.Get("terrain_field").AsGodotObject() as WorldTerrainField:null;
        using var reservations=detailed&&document!=null?WorldVolumeDiagnostics.Reservations(document,source.Get("world_id").AsString(),occupied):new GArray(occupied);
        var roadFindings=WorldRoadDiagnostics.Inspect(graph,terrain,plots,protectedAreas,reservations,detailed);
        var volumeFindings=detailed&&document!=null?WorldVolumeDiagnostics.Inspect(document,source.Get("world_id").AsString(),reservations,cancelled):Enumerable.Empty<WorldRoadDiagnostics.Finding>();
        var rows=new GArray();int issues=0,advisories=0;
        bool scanLimited=false;
        foreach(var finding in roadFindings.Concat(PlotFindings(plots,blocks,cancelled)).Concat(volumeFindings))
        {
            if(cancelled())return new Settings();
            if(finding.Type==WorldRoadDiagnostics.Kind.DeadEnd)advisories++;else issues++;
            scanLimited|=finding.Type==WorldRoadDiagnostics.Kind.ScanLimit;
            if(rows.Count<256)rows.Add(new Settings {["kind"]=(int)finding.Type,["message"]=finding.Message,["position"]=finding.Position});
        }
        return new Settings {["issues"]=issues,["advisories"]=advisories,["findings"]=rows,
            ["limited"]=!detailed||scanLimited||issues+advisories>rows.Count,
            ["note"]=detailed?"":"Large network: automatic road-water and pairwise collision checks were deferred to the detailed inspector."};
    }
}
