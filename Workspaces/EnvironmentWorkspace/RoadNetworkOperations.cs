using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;

public partial class RoadNetworkOperations : RefCounted
{
    private readonly RoadGeometryOperations _geometry=new();
    private static Variant Get(Settings values,Variant key,Variant fallback=default)=>values.TryGetValue(key,out var value)?value:fallback;
    private static Func<bool> Cancellation(Settings state)
    => () => WorldGenerationCallbacks.Cancelled(state);
    private static int CompareText(string a,string b)
    {var first=a.EnumerateRunes().GetEnumerator();var last=b.EnumerateRunes().GetEnumerator();while(true){bool x=first.MoveNext(),y=last.MoveNext();if(!x||!y)return x?1:y?-1:0;int compared=first.Current.Value.CompareTo(last.Current.Value);if(compared!=0)return compared;}}
    private static (long X,long Y,long Z) NodeCell(Vector3 p)
    {
        long Axis(float v)=>(long)Math.Clamp(Math.Floor((double)v/.001),-9e18,9e18);
        return (Axis(p.X),Axis(p.Y),Axis(p.Z));
    }
    private sealed record NodeEntry(string Id,Vector3 Position,int Order);
    private sealed class NodeIndex
    {
        internal readonly Settings Nodes;
        private readonly Dictionary<(long,long,long),List<NodeEntry>> _cells=new();
        private readonly HashSet<string> _ids=new(StringComparer.Ordinal);
        private int _order;
        private void Insert(string id,Vector3 position)
        {
            var cell=NodeCell(position);
            if(!_cells.TryGetValue(cell,out var entries))_cells[cell]=entries=new();
            entries.Add(new NodeEntry(id,position,_order++));_ids.Add(id);
        }
        internal NodeIndex(Settings nodes){Nodes=nodes;foreach(var pair in nodes)Insert(pair.Key.AsString(),pair.Value.AsVector3());}
        internal string Find(Vector3 position,string prefix)
        {
            var cell=NodeCell(position);NodeEntry? match=null;
            for(int z=-1;z<=1;z++)for(int y=-1;y<=1;y++)for(int x=-1;x<=1;x++)
                if(_cells.TryGetValue((cell.X+x,cell.Y+y,cell.Z+z),out var entries))
                    foreach(var entry in entries)if((match==null||entry.Order<match.Order)&&entry.Position.DistanceTo(position)<.001)match=entry;
            if(match!=null)return match.Id;
            string basis=prefix+Variant.From(position.Snapped(Vector3.One*.001f)).ToString(),id=basis;
            for(int suffix=1;_ids.Contains(id);suffix++)id=basis+":"+suffix;
            Nodes[id]=position;Insert(id,position);return id;
        }
    }
    public string node(Settings nodes,Vector3 position,string prefix)=>new NodeIndex(nodes).Find(position,prefix);
    public Settings canonical(Settings input)
    {
        var result=new Settings();var aliases=new Settings();var cells=new Dictionary<(long,long,long),List<string>>();var keys=input.Keys.ToList();keys.Sort((a,b)=>CompareText(a.ToString(),b.ToString()));foreach(var key in keys)
        {
            var point=input[key].AsVector3();var cell=NodeCell(point);string found="";for(int z=-1;z<=1;z++)for(int y=-1;y<=1;y++)for(int x=-1;x<=1;x++)if(cells.TryGetValue((cell.X+x,cell.Y+y,cell.Z+z),out var candidates))foreach(string candidate in candidates)if(result[candidate].AsVector3().DistanceTo(point)<.001&&(found.Length==0||CompareText(candidate,found)<0))found=candidate;
            if(found.Length==0){found=key.ToString();result[found]=point;if(!cells.TryGetValue(cell,out var list)){list=new List<string>();cells[cell]=list;}list.Add(found);}aliases[key]=found;
        }
        return new Settings {["nodes"]=result,["aliases"]=aliases};
    }
    internal sealed record CandidateResult(List<Vector4I> Pairs,string Error,bool Cancelled);
    internal static CandidateResult Candidates(IReadOnlyList<Vector3[]> paths,Func<bool> cancelled)
    {
        var buckets=new Dictionary<Vector2I,List<Vector2I>>();var pairs=new HashSet<Vector4I>();var order=new List<Vector4I>();int count=0;long indexedCells=0;for(int path=0;path<paths.Count;path++)
        {
            var points=paths[path];count+=points.Length;if(count>65536)return new(order,"Road sampling exceeds 65,536 points. Generate smaller regions or simplify road paths.",false);for(int segment=0;segment<points.Length-1;segment++){if(cancelled())return new(order,"",true);var a=new Vector2(points[segment].X,points[segment].Z);var b=new Vector2(points[segment+1].X,points[segment+1].Z);var first=a.Min(b)/16;var last=a.Max(b)/16;if(!first.IsFinite()||!last.IsFinite()||Math.Abs((double)first.X)>=int.MaxValue-1.0||Math.Abs((double)first.Y)>=int.MaxValue-1.0||Math.Abs((double)last.X)>=int.MaxValue-1.0||Math.Abs((double)last.Y)>=int.MaxValue-1.0)return new(order,"Road coordinates exceed the spatial index range.",false);var low=(Vector2I)first.Floor();var high=(Vector2I)last.Floor();long width=(long)high.X-low.X+1,height=(long)high.Y-low.Y+1;if(width>262144||height>262144||width*height>262144)return new(order,"A road segment spans too many spatial cells. Split it into shorter segments.",false);indexedCells+=width*height;if(indexedCells>2000000)return new(order,"Road spatial indexing exceeds its cell budget. Generate smaller regions or simplify roads.",false);var current=new Vector2I(path,segment);for(int z=low.Y;z<=high.Y;z++)for(int x=low.X;x<=high.X;x++){var cell=new Vector2I(x,z);if(!buckets.TryGetValue(cell,out var candidates)){candidates=new List<Vector2I>();buckets[cell]=candidates;}foreach(var other in candidates){if(other.X==path)continue;var pair=new Vector4I(other.X,other.Y,path,segment);if(pairs.Add(pair)){order.Add(pair);if(order.Count>500000)return new(order,"This road region exceeds its intersection budget. Split dense networks into smaller regions.",false);}}candidates.Add(current);}}
        }
        return new(order,"",false);
    }
    public Settings candidates(GArray paths,Settings cancellation)
    {var result=Candidates(paths.Select(value=>value.AsGodotDictionary()["points"].AsVector3Array()).ToArray(),Cancellation(cancellation));if(result.Cancelled)return new Settings {["cancelled"]=true};if(result.Error.Length>0)return new Settings {["error"]=result.Error};var pairs=new GArray();foreach(var pair in result.Pairs)pairs.Add(pair);return new Settings {["pairs"]=pairs};}
    private sealed record Marker(int Segment,double T,string Node);
    private sealed record Path(Settings Source,Vector3[] Points,List<Marker> Markers);
    public Settings graph(Resource source,Settings cancellation,Settings settlementLayout)=>Graph(source,Cancellation(cancellation),settlementLayout);
    internal Settings Graph(Resource source,Func<bool> cancelled,Settings settlementLayout)
    {
        var input=source.Get("nodes").AsGodotDictionary().Duplicate();input.Merge(Get(settlementLayout,"nodes",new Settings()).AsGodotDictionary(),true);var canonicalNodes=canonical(input);var nodes=canonicalNodes["nodes"].AsGodotDictionary();var aliases=canonicalNodes["aliases"].AsGodotDictionary();var index=new NodeIndex(nodes);var edges=new Godot.Collections.Array<Settings>();var warnings=new List<string>();var paths=new List<Path>();var roads=source.Get("roads").AsGodotArray().ToList();roads.AddRange(Get(settlementLayout,"roads",new GArray()).AsGodotArray());var field=source.Get("terrain_field").As<RefCounted>();
        using var regionIndex=new WorldSpatialIndex();regionIndex.cell_size=Math.Max(16,source.Get("region_size").AsDouble());
        var regionBounds=new List<Rect2>();
        foreach(var value in source.Get("regions").AsGodotArray())
        {var bounds=value.AsGodotDictionary()["bounds"].AsRect2();regionIndex.add(bounds,regionBounds.Count);regionBounds.Add(bounds);}
        int sampled=0;
        foreach(var value in roads)
        {
            if(cancelled())return new Settings {["cancelled"]=true};var road=value.AsGodotDictionary().Duplicate(true);road["from"]=Get(aliases,road["from"],road["from"]);road["to"]=Get(aliases,road["to"],road["to"]);if(!Get(road,"enabled",true).AsBool())continue;
            var controls = road["points"].AsVector3Array();
            var points = Get(road,"mode","Ground").AsString()=="Tunnel"?RoadTunnelGeometry.Sample(road,_geometry):Get(road, "linear_profile", false).AsBool() ? controls : _geometry.sample(controls, 2);
            if(points.Length<2)return new Settings {["errors"]=new[]{"A road path is invalid or exceeds the tunnel sampling budget."}};
            sampled+=points.Length;if(sampled>65536)return new Settings {["errors"]=new[]{"Road sampling exceeds 65,536 points. Generate smaller regions or simplify road paths."}};
            points[0]=nodes[road["from"]].AsVector3();points[^1]=nodes[road["to"]].AsVector3();
            if(Get(road,"mode","Ground").AsString()=="Ground"&&Get(road,"follow_terrain",false).AsBool()&&field!=null){bool warned=false;for(int point=1;point<points.Length-1;point++){var coordinate=new Vector2(points[point].X,points[point].Z);var surface=field is WorldTerrainField terrain?terrain.sample(coordinate):field.Call("sample",coordinate).AsGodotDictionary();if(surface.Count==0)continue;points[point].Y=(float)(surface["height"].AsDouble()+.03);if(Get(surface,"water",false).AsBool()&&!warned){warnings.Add(Get(road,"name","Road").AsString()+" crosses water. Use bridge mode or route around it.");warned=true;}}}
            var markers=new List<Marker>{new(0,0,road["from"].AsString()),new(points.Length-2,1,road["to"].AsString())};paths.Add(new Path(road,points,markers));
            // Visit only tiles overlapping each sampled segment, retaining legacy hit order.
            var hits=new List<(int Region,int Segment,int Border,Vector2 Point)>();
            for(int segment=0;segment<points.Length-1;segment++)
            {
                if(cancelled())return new Settings {["cancelled"]=true};
                var a=new Vector2(points[segment].X,points[segment].Z);var b=new Vector2(points[segment+1].X,points[segment+1].Z);
                using var nearby=regionIndex.query(new Rect2(a.Min(b),a.Max(b)-a.Min(b)).Grow(.001f));
                foreach(var candidate in nearby)
                {
                    int r=candidate.AsInt32();var bounds=regionBounds[r];
                    var corners=new[]{bounds.Position,new Vector2(bounds.End.X,bounds.Position.Y),bounds.End,new Vector2(bounds.Position.X,bounds.End.Y)};
                    for(int border=0;border<4;border++)
                    {
                        var cross=Geometry2D.SegmentIntersectsSegment(a,b,corners[border],corners[(border+1)%4]);
                        if(cross.VariantType!=Variant.Type.Vector2)continue;
                        hits.Add((r,segment,border,cross.AsVector2()));
                        if(hits.Count>131072)return new Settings {["errors"]=new[]{"A road crosses too many region boundaries. Simplify region bounds."}};
                    }
                }
            }
            hits.Sort((a,b)=>{int r=a.Region.CompareTo(b.Region);if(r!=0)return r;r=a.Segment.CompareTo(b.Segment);return r!=0?r:a.Border.CompareTo(b.Border);});
            foreach(var hit in hits)
            {
                int segment=hit.Segment;var a=new Vector2(points[segment].X,points[segment].Z);var b=new Vector2(points[segment+1].X,points[segment+1].Z);
                double t=a.DistanceTo(hit.Point)/Math.Max(.0001,a.DistanceTo(b));
                markers.Add(new Marker(segment,t,index.Find(points[segment].Lerp(points[segment+1],(float)t),"border:")));
            }
        }
        var candidates=Candidates(paths.Select(path=>path.Points).ToArray(),cancelled);if(candidates.Cancelled)return new Settings {["cancelled"]=true};if(candidates.Error.Length>0)return new Settings {["errors"]=new[]{candidates.Error}};
        foreach(var pair in candidates.Pairs)
        {
            if(cancelled())return new Settings {["cancelled"]=true};int left=pair.X,right=pair.Z,i=pair.Y,j=pair.W;var a=paths[left].Points;var b=paths[right].Points;var first=new Vector2(a[i].X,a[i].Z);var firstEnd=new Vector2(a[i+1].X,a[i+1].Z);var last=new Vector2(b[j].X,b[j].Z);var lastEnd=new Vector2(b[j+1].X,b[j+1].Z);var cross=Geometry2D.SegmentIntersectsSegment(first,firstEnd,last,lastEnd);if(cross.VariantType!=Variant.Type.Vector2)continue;var point=cross.AsVector2();double t=first.DistanceTo(point)/Math.Max(.0001,first.DistanceTo(firstEnd)),u=last.DistanceTo(point)/Math.Max(.0001,last.DistanceTo(lastEnd)),ay=Mathf.Lerp((double)a[i].Y,a[i+1].Y,t),by=Mathf.Lerp((double)b[j].Y,b[j+1].Y,u);if(Math.Abs(ay-by)>1)continue;string id=index.Find(new Vector3(point.X,(float)((ay+by)*.5),point.Y),"junction:");paths[left].Markers.Add(new Marker(i,t,id));paths[right].Markers.Add(new Marker(j,u,id));
        }
        foreach(var entry in paths)
        {
            var cumulative=new double[entry.Points.Length];for(int segment=1;segment<cumulative.Length;segment++)cumulative[segment]=cumulative[segment-1]+entry.Points[segment-1].DistanceTo(entry.Points[segment]);entry.Markers.Sort((a,b)=>(a.Segment+a.T).CompareTo(b.Segment+b.T));var unique=new List<Marker>();foreach(var marker in entry.Markers)if(unique.Count==0||unique[^1].Node!=marker.Node)unique.Add(marker);for(int cut=0;cut<unique.Count-1;cut++){var first=unique[cut];var last=unique[cut+1];if(first.Node==last.Node)continue;var points=new List<Vector3>{nodes[first.Node].AsVector3()};var path=entry.Points;for(int point=first.Segment+1;point<=last.Segment;point++)if(new Vector2(points[^1].X,points[^1].Z).DistanceTo(new Vector2(path[point].X,path[point].Z))>.001)points.Add(path[point]);var end=nodes[last.Node].AsVector3();if(new Vector2(points[^1].X,points[^1].Z).DistanceTo(new Vector2(end.X,end.Z))>.001)points.Add(end);else if(points.Count>1)points[^1]=end;if(points.Count<2)continue;var edge=entry.Source.Duplicate(true);edge["source_road_id"]=edge["id"];edge["source_from"]=edge["from"];edge["source_to"]=edge["to"];edge["id"]=edge["id"].AsString()+":"+first.Node+":"+last.Node;edge["from"]=first.Node;edge["to"]=last.Node;edge["points"]=points.ToArray();double distance=Get(entry.Source,"distance_start",0.0).AsDouble()+cumulative[first.Segment];distance+=path[first.Segment].DistanceTo(nodes[first.Node].AsVector3());edge["distance_start"]=distance;edges.Add(edge);}
        }
        var adjacency=new Settings();foreach(var edge in edges)foreach(var id in new[]{edge["from"],edge["to"]}){if(!adjacency.ContainsKey(id))adjacency[id]=new GArray();adjacency[id].AsGodotArray().Add(edge["id"]);}var lanes=RoadLaneConnectivity.Build(new GArray(edges.Select(edge=>Variant.From(edge))),cancelled);if(Get(lanes,"cancelled",false).AsBool())return new Settings {["cancelled"]=true};if(Get(lanes,"limited",false).AsBool())warnings.Add("Lane connectivity reached its bounded metadata budget.");return new Settings {["nodes"]=nodes,["edges"]=edges,["adjacency"]=adjacency,["warnings"]=warnings.ToArray(),["node_aliases"]=aliases,["lane_graph"]=lanes};
    }
}
