using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;
using Bounds=WorldMeshContacts.Bounds;

internal static class WorldMeshDiagnostics
{
    private sealed record Part(string Id,string Group,string Name,bool Owned,bool Road,KiwiModelMesh Mesh,Transform3D Pose,Bounds Bounds);
    internal static WorldRoadDiagnostics.Finding[] Inspect(Resource document,string owner,Func<bool> cancelled)
    {
        var findings=new List<WorldRoadDiagnostics.Finding>();var budget=new WorldMeshContacts.Budget(cancelled);
        using var models=new ModelDocumentOperations();
        var root=models.component(document,owner);if(root==null)return findings.ToArray();
        var worldPose=models.world_transform(document,root);if(Math.Abs(worldPose.Basis.Determinant())<.000001)return findings.ToArray();
        var inverse=worldPose.AffineInverse();
        using var hierarchy=models.hierarchy_state(document,new Godot.Collections.Array<string>());
        using var poses=hierarchy["poses"].AsGodotDictionary();using var visibility=hierarchy["visible"].AsGodotDictionary();
        using var index=new WorldSpatialIndex();index.cell_size=32;
        using var meshOperations=new ModelMeshOperations();
        var parts=new List<Part>();var cached=new Dictionary<string,WorldMeshContacts.MeshData?>(StringComparer.Ordinal);
        var reported=new HashSet<(string,string)>();bool limited=false;int skipped=0;
        foreach(var value in document.Get("components").AsGodotArray())
        {
            if(cancelled())break;
            if(value.AsGodotObject() is not KiwiModelComponent item||item.mesh==null||item.id==owner||
                !poses.TryGetValue(item.id,out var global)||!visibility.GetValueOrDefault(item.id,true).AsBool())continue;
            var p=item.parameters;bool owned=p.GetValueOrDefault("world_owner","").AsString()==owner;
            if(p.GetValueOrDefault("editor_proxy",false).AsBool()||p.ContainsKey("world_forest")||p.ContainsKey("world_prop")||item.is_skeleton)continue;
            if(p.GetValueOrDefault("world_lazy_building",false).AsBool())
            {skipped++;continue;} // a distance shell is NOT an exact collision mesh
            if(item.modifiers.Count>0||item.binding!=null||item.growth!=null){skipped++;continue;}
            if(document is KiwiEnvironmentDocument environment&&environment.component_kind(item.id)!="asset")continue;
            bool road=p.ContainsKey("world_road")||p.ContainsKey("road_detail")||item.id.StartsWith(owner+":road:",StringComparison.Ordinal)||
                item.id.StartsWith(owner+":junction:",StringComparison.Ordinal)||item.id.StartsWith(owner+":portals:",StringComparison.Ordinal)||
                item.id.StartsWith(owner+":tunnel:",StringComparison.Ordinal);
            string group=p.GetValueOrDefault("architecture_owner",item.id).AsString();if(group.Length==0)group=item.id;
            if(road)group=item.parent_id==owner?item.id:item.parent_id;
            var pose=inverse*global.AsTransform3D();var box=meshOperations.bounds(item.mesh);
            var first=pose*box.GetEndpoint(0);var bounds=new Bounds(first,first);
            for(int corner=1;corner<8;corner++)bounds=bounds.Add(pose*box.GetEndpoint(corner));
            if(!bounds.Low.IsFinite()||!bounds.High.IsFinite())continue;
            var part=new Part(item.id,group,item.title,owned,road,item.mesh,pose,bounds);
            if(parts.Count>=12000){limited=true;break;}
            WorldMeshContacts.MeshData? Get(Part candidate)
            {
                if(cached.TryGetValue(candidate.Id,out var mesh))return mesh;
                mesh=WorldMeshContacts.MeshData.Create(candidate.Mesh,candidate.Pose,budget);
                cached[candidate.Id]=mesh;return mesh;
            }
            using var nearby=index.query(bounds.Horizontal.Grow(.0001f));
            foreach(var candidate in nearby)
            {
                if(!budget.Spend()){limited=true;break;}
                var other=parts[candidate.AsInt32()];
                if(!part.Owned&&!other.Owned||part.Group==other.Group||part.Road&&other.Road||!part.Bounds.Overlaps(other.Bounds))continue;
                // Intended shared architectural pieces are skipped; road-road
                // junctions are covered by the road-envelope diagnostic.
                var key=string.CompareOrdinal(part.Group,other.Group)<0?(part.Group,other.Group):(other.Group,part.Group);
                if(reported.Contains(key))continue;
                var one=Get(part);var two=Get(other);
                if(one==null||two==null){limited=true;continue;}
                var result=one.Intersects(two,budget,out var position);
                if(result==WorldMeshContacts.Result.Limited){limited=true;continue;}
                if(result!=WorldMeshContacts.Result.Contact)continue;
                reported.Add(key);
                findings.Add(new(WorldRoadDiagnostics.Kind.MeshContact,$"{part.Name} and {other.Name} have contacting mesh surfaces or solid containment.",position));
                if(findings.Count>=256){limited=true;break;}
            }
            if(budget.Comparisons<0||findings.Count>=256){limited=true;break;}
            index.add(bounds.Horizontal,parts.Count);parts.Add(part);
        }
        if(limited||skipped>0)
            findings.Add(new(WorldRoadDiagnostics.Kind.ScanLimit,$"Mesh scan is partial: {skipped} streamed, modified, rigged or growth mesh(es) skipped; bounded geometry/comparison limits may also apply. Expand or bake those meshes and scan a smaller world.",Vector3.Zero));
        return findings.ToArray();
    }
}
