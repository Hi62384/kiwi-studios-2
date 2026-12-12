using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;

// Height-aware broad phase for authored and generated building reservations.
// Actual bridge piers are independent box solids; check those as well as decks.
internal static class WorldVolumeDiagnostics
{
    private sealed record Volume(string Id,Vector2[] Outline,Vector2 Height,Rect2 Bounds);
    private static bool IntersectsHeight(Vector2 a,Vector2 b)=>a.Y>b.X+.01f&&b.Y>a.X+.01f;
    private static bool IntersectsPolygon(Vector2[] a,Vector2[] b)
    {
        foreach(var part in Geometry2D.IntersectPolygons(a,b))
        {
            double area=0;for(int i=0;i<part.Length;i++)area+=part[i].Cross(part[(i+1)%part.Length]);
            if(Math.Abs(area)>.002)return true;
        }
        return false;
    }
    internal static GArray Reservations(Resource document,string owner,GArray captured)
    {
        var result=new GArray(captured);var seen=new HashSet<string>();
        foreach(var value in captured)seen.Add(value.AsGodotDictionary().GetValueOrDefault("owner","").AsString());
        using var models=new ModelDocumentOperations();
        var root=models.component(document,owner);if(root==null)return result;
        var pose=models.world_transform(document,root);if(Math.Abs(pose.Basis.Determinant())<.000001)return result;
        var inverse=pose.AffineInverse();
        using var hierarchy=models.hierarchy_state(document,new Godot.Collections.Array<string>());
        using var poses=hierarchy["poses"].AsGodotDictionary();
        foreach(var value in document.Get("components").AsGodotArray())
        {
            var item=value.As<Resource>();var parameters=item.Get("parameters").AsGodotDictionary();
            string id=item.Get("id").AsString();
            if(seen.Contains(id)||parameters.GetValueOrDefault("world_owner","").AsString()!=owner||
                !parameters.TryGetValue("architecture_source",out var source)||source.AsGodotObject() is not Resource building)continue;
            if(!poses.TryGetValue(id,out var world))continue;
            var local=inverse*world.AsTransform3D();
            result.Add(new Settings {["owner"]=id,["polygon"]=WorldPlacementOperations.ProjectBuildingFootprint(building,local),
                ["vertical_range"]=WorldPlacementOperations.BuildingHeightRange(building,local)});
        }
        return result;
    }
    internal static IEnumerable<WorldRoadDiagnostics.Finding> Inspect(Resource document,string owner,GArray reservations,Func<bool> cancelled)
    {
        using var index=new WorldSpatialIndex();index.cell_size=32;
        var volumes=new List<Volume>();int examined=0;
        foreach(var value in reservations)
        {
            if(cancelled())yield break;
            var row=value.AsGodotDictionary();
            if(!row.TryGetValue("vertical_range",out var range)||range.VariantType!=Variant.Type.Vector2)continue;
            var polygon=row.GetValueOrDefault("polygon",Array.Empty<Vector2>()).AsVector2Array();
            if(polygon.Length<3)continue;
            var height=range.AsVector2();if(!height.IsFinite())continue;
            string id=row.GetValueOrDefault("owner","").AsString();
            var bounds=index.polygon_bounds(polygon);
            using var near=index.query(bounds);
            foreach(var candidate in near)
            {
                if(++examined>250000)
                {yield return new(WorldRoadDiagnostics.Kind.ScanLimit,"Structure collision scan reached its comparison budget.",new Vector3(bounds.GetCenter().X,height.X,bounds.GetCenter().Y));yield break;}
                var other=volumes[candidate.AsInt32()];
                if(id==other.Id||!IntersectsHeight(height,other.Height)||!IntersectsPolygon(polygon,other.Outline))continue;
                var center=bounds.Intersection(other.Bounds).GetCenter();
                yield return new(WorldRoadDiagnostics.Kind.StructureCollision,"Two structure volumes overlap.",new Vector3(center.X,Math.Max(height.X,other.Height.X),center.Y));
            }
            index.add(bounds,volumes.Count);volumes.Add(new Volume(id,polygon,height,bounds));
        }
        if(volumes.Count==0)yield break;
        using var models=new ModelDocumentOperations();
        var root=models.component(document,owner);if(root==null)yield break;
        var pose=models.world_transform(document,root);if(Math.Abs(pose.Basis.Determinant())<.000001)yield break;
        var inverse=pose.AffineInverse();
        using var hierarchy=models.hierarchy_state(document,new Godot.Collections.Array<string>());
        using var poses=hierarchy["poses"].AsGodotDictionary();
        foreach(var value in document.Get("components").AsGodotArray())
        {
            if(cancelled())yield break;
            var item=value.As<Resource>();string id=item.Get("id").AsString();var parameters=item.Get("parameters").AsGodotDictionary();
            if(!id.EndsWith(":supports",StringComparison.Ordinal)||parameters.GetValueOrDefault("world_owner","").AsString()!=owner||
                item.Get("mesh").AsGodotObject() is not Resource mesh||!poses.TryGetValue(id,out var world))continue;
            var transform=inverse*world.AsTransform3D();var vertices=mesh.Get("vertices").AsVector3Array();
            if(vertices.Length==0)continue;
            // A generated support is a sequence of eight-vertex boxes.
            // For independently modified geometry, use its conservative bounds.
            int stride=vertices.Length%8==0?8:vertices.Length;
            for(int start=0;start<vertices.Length;start+=stride)
            {
                if(cancelled())yield break;
                var first=transform*vertices[start];var bounds=new Rect2(new Vector2(first.X,first.Z),Vector2.Zero);
                Vector2 height=new(first.Y,first.Y);
                for(int i=start+1;i<Math.Min(start+stride,vertices.Length);i++)
                {var point=transform*vertices[i];bounds=bounds.Expand(new Vector2(point.X,point.Z));height=new Vector2(Math.Min(height.X,point.Y),Math.Max(height.Y,point.Y));}
                using var near=index.query(bounds);var corners=new[]{bounds.Position,new Vector2(bounds.End.X,bounds.Position.Y),bounds.End,new Vector2(bounds.Position.X,bounds.End.Y)};
                foreach(var candidate in near)
                {
                    if(++examined>250000)
                    {yield return new(WorldRoadDiagnostics.Kind.ScanLimit,"Bridge support collision scan reached its comparison budget.",first);yield break;}
                    var other=volumes[candidate.AsInt32()];
                    if(!IntersectsHeight(height,other.Height)||!IntersectsPolygon(corners,other.Outline))continue;
                    var center=bounds.GetCenter();
                    yield return new(WorldRoadDiagnostics.Kind.SupportCollision,"A bridge support intersects a structure.",new Vector3(center.X,Math.Max(height.X,other.Height.X),center.Y));
                    break;
                }
            }
        }
    }
}
