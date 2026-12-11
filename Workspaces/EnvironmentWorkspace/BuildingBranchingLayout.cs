using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;

public partial class BuildingLayoutOperations
{
    private readonly record struct PlanCell(Rect2 Bounds,int Band);
    private readonly record struct PlanPortal(int One,int Two,float X);

    // Orthogonal concave outlines are decomposed into scanline rectangles. A
    // connected tree of usable-width halls can then visit multiple wings.
    // The remaining polygon regions are split only when BOTH resulting rooms
    // retain a door-sized boundary with the same corridor.
    private bool BranchingLayout(Resource source,Settings floor,Vector2[] footprint,int roomCount,float corridorWidth,
        string[] types,float[] weights,List<Settings> exterior,List<float> axes,Vector2 center,float wallThickness)
    {
        double minimumDoor=Math.Max(1.05,.85+wallThickness);
        bool Usable(Vector2[] polygon,Vector2[] hall)
        {
            if(polygon.Length<3||polygon.Length>256||PlanArea(polygon)<2.25)return false;
            var size=PlanBounds(polygon).Size;
            return size.X>=1.5f&&size.Y>=1.5f&&Geometry2D.TriangulatePolygon(polygon).Length>0&&
                SharedPlanEdges(polygon,hall).Any(edge=>edge.Length>=minimumDoor);
        }
        foreach(float angle in axes)
        {
            var outline=footprint.Select(point=>(point-center).Rotated(-angle)).ToArray();
            if(PlanEdges(outline).Any(edge=>Math.Abs(edge.A.X-edge.B.X)>PlanTolerance&&Math.Abs(edge.A.Y-edge.B.Y)>PlanTolerance))
                continue;
            var bounds=PlanBounds(outline);
            if(bounds.Size.X>100000||bounds.Size.Y>100000)continue;
            var levels=new List<float>();
            foreach(float y in outline.Select(point=>point.Y).OrderBy(value=>value))
                if(levels.Count==0||y-levels[^1]>PlanTolerance)levels.Add(y);
            if(levels.Count<3||levels.Count>48)continue;
            var cells=new List<PlanCell>();bool complete=true;
            for(int band=1;band<levels.Count;band++)
            {
                float y=levels[band-1],depth=levels[band]-y;
                var parts=Geometry2D.IntersectPolygons(outline,polygon(new Rect2(bounds.Position.X,y,bounds.Size.X,depth)));
                foreach(var part in parts)
                {
                    if(part.Length<3||PlanArea(part)<.01)continue;
                    var box=PlanBounds(part);
                    if(Math.Abs(PlanArea(part)-(box.Size.X*box.Size.Y))>Math.Max(.01,(box.Size.X*box.Size.Y)*.0001)||
                        box.Size.X<corridorWidth+.02f||box.Size.Y<corridorWidth+.02f){complete=false;break;}
                    cells.Add(new PlanCell(box,band-1));
                }
                if(!complete||cells.Count>32)break;
            }
            if(!complete||cells.Count<2||cells.Count>32)continue;
            var portals=new List<PlanPortal>();
            var neighbors=Enumerable.Range(0,cells.Count).Select(_=>new List<int>()).ToArray();
            for(int i=0;i<cells.Count;i++)for(int j=i+1;j<cells.Count;j++)
            {
                var a=cells[i];var b=cells[j];
                if(Math.Abs(a.Band-b.Band)!=1)continue;
                float low=Math.Max(a.Bounds.Position.X,b.Bounds.Position.X);
                float high=Math.Min(a.Bounds.End.X,b.Bounds.End.X);
                if(high-low<corridorWidth+.02f)continue;
                int portal=portals.Count;portals.Add(new PlanPortal(i,j,(low+high)*.5f));
                neighbors[i].Add(portal);neighbors[j].Add(portal);
            }
            int root=Enumerable.Range(0,cells.Count).OrderByDescending(index=>neighbors[index].Count)
                .ThenByDescending(index=>(cells[index].Bounds.Size.X*cells[index].Bounds.Size.Y)).ThenBy(index=>index).First();
            var visited=new HashSet<int>{root};var queue=new Queue<int>();queue.Enqueue(root);
            var edges=new List<(int Parent,int Child,float X)>();
            var localPortals=Enumerable.Range(0,cells.Count).Select(_=>new List<float>()).ToArray();
            while(queue.TryDequeue(out int current))
                foreach(int index in neighbors[current].OrderBy(index=>portals[index].X))
                {
                    var portal=portals[index];int next=portal.One==current?portal.Two:portal.One;
                    if(!visited.Add(next))continue;
                    edges.Add((current,next,portal.X));localPortals[current].Add(portal.X);localPortals[next].Add(portal.X);queue.Enqueue(next);
                }
            if(visited.Count!=cells.Count)continue;
            using var rng=new RandomNumberGenerator();
            using var seed=new GArray {source.Get("seed"),floor["id"],angle};
            rng.Seed=unchecked((uint)GD.Hash(seed));
            // Alternate strategies allow compact dead-end branches or full
            // perpendicular wings, rather than forcing a single footprint grid.
            foreach(float fraction in new[]{.5f,.35f,.65f})
            foreach(int strategy in new[]{0,1,2})
            {
                var heights=new float[cells.Count];var bands=new Rect2[cells.Count];float half=corridorWidth*.5f;
                for(int cell=0;cell<cells.Count;cell++)
                {
                    var box=cells[cell].Bounds;
                    float y=Math.Clamp(box.Position.Y+box.Size.Y*fraction,box.Position.Y+half,box.End.Y-half);
                    heights[cell]=y;
                    float low=Math.Min(box.GetCenter().X,localPortals[cell].Count>0?localPortals[cell].Min():box.GetCenter().X)-half;
                    float high=Math.Max(box.GetCenter().X,localPortals[cell].Count>0?localPortals[cell].Max():box.GetCenter().X)+half;
                    if(cell==root||strategy==2){low=box.Position.X;high=box.End.X;}
                    bands[cell]=new Rect2(Math.Max(box.Position.X,low),y-half,Math.Min(box.End.X,high)-Math.Max(box.Position.X,low),corridorWidth);
                }
                var hall=polygon(bands[root]);bool joined=true;
                bool Add(Rect2 rectangle)
                {
                    if(rectangle.Size.X<PlanTolerance||rectangle.Size.Y<PlanTolerance)return true;
                    var union=Geometry2D.MergePolygons(hall,polygon(rectangle));
                    if(union.Count!=1||union[0].Length>256)return false;
                    hall=union[0];return true;
                }
                foreach(var edge in edges)
                {
                    float start=Math.Min(heights[edge.Parent],heights[edge.Child]),end=Math.Max(heights[edge.Parent],heights[edge.Child]);
                    if(!Add(new Rect2(edge.X-half,start, corridorWidth,end-start))||!Add(bands[edge.Child]))
                    {joined=false;break;}
                    // Extend terminal stems to a far exterior wall in the second
                    // variant, which creates additional usable room divisions.
                    if(strategy==1&&localPortals[edge.Child].Count==1)
                    {
                        var child=cells[edge.Child].Bounds;
                        float target=heights[edge.Parent]<heights[edge.Child]?child.End.Y:child.Position.Y;
                        if(!Add(new Rect2(edge.X-half,Math.Min(target,heights[edge.Child]),corridorWidth,Math.Abs(target-heights[edge.Child]))))
                        {joined=false;break;}
                    }
                }
                if(!joined||hall.Length<3||Geometry2D.TriangulatePolygon(hall).Length==0)continue;
                double total=PlanArea(outline),hallArea=PlanArea(hall);
                if(hallArea>total*.65||total-hallArea<roomCount*2.25)continue;
                double inside=Geometry2D.IntersectPolygons(outline,hall).Sum(part=>PlanArea(part));
                if(Math.Abs(inside-hallArea)>Math.Max(.01,hallArea*.0001))continue;
                var remaining=Geometry2D.ClipPolygons(outline,hall).Where(part=>part.Length>=3&&PlanArea(part)>.001)
                    .OrderBy(part=>PlanBounds(part).Position.Y).ThenBy(part=>PlanBounds(part).Position.X).ToList();
                // Hole contours are not independent rooms. Their unsigned area
                // would exceed the true remainder, so reject those candidates.
                if(remaining.Count==0||remaining.Count>roomCount||Math.Abs(remaining.Sum(part=>PlanArea(part))+hallArea-total)>Math.Max(.01,total*.0001)||
                    remaining.Any(part=>!Usable(part,hall)))continue;
                while(remaining.Count<roomCount)
                {
                    int chosen=-1;Vector2[]? one=null,two=null;double best=double.NegativeInfinity;
                    for(int index=0;index<remaining.Count;index++)
                    {
                        var part=remaining[index];var box=PlanBounds(part);double area=PlanArea(part);
                        for(int axis=0;axis<2;axis++)
                        foreach(float cut in new[]{.5f,.35f,.65f,.25f,.75f})
                        {
                            var low=box;var high=box;
                            var lowSize=box.Size;lowSize[axis]*=cut;low.Size=lowSize;
                            var highPosition=box.Position;highPosition[axis]+=lowSize[axis];high.Position=highPosition;
                            var highSize=box.Size;highSize[axis]-=lowSize[axis];high.Size=highSize;
                            if(lowSize[axis]<1.5f||highSize[axis]<1.5f)continue;
                            var a=ClipPlan(part,low);var b=ClipPlan(part,high);
                            if(a==null||b==null||!Usable(a,hall)||!Usable(b,hall))continue;
                            double aa=PlanArea(a),bb=PlanArea(b);
                            if(Math.Abs(aa+bb-area)>Math.Max(.01,area*.0001))continue;
                            double desired=remaining.Count<weights.Length?Math.Max(.1,weights[remaining.Count]):1;
                            double balance=Math.Min(aa,bb)/Math.Max(aa,bb);
                            double score=area*(.75+.25*balance)-Math.Abs(aa/(aa+bb)-desired/(desired+1))*.1+rng.Randf()*.0001;
                            if(score>best){best=score;chosen=index;one=a;two=b;}
                        }
                    }
                    if(chosen<0||one==null||two==null)break;
                    remaining[chosen]=one;remaining.Insert(chosen+1,two);
                }
                if(remaining.Count!=roomCount)continue;
                var rooms=new List<PlanRoom>{new(-1,-1,hall)};
                for(int i=0;i<remaining.Count;i++)rooms.Add(new PlanRoom(i,i,remaining[i]));
                if(InstallPolygonRooms(source,floor,exterior,rooms,angle,center,wallThickness,types))return true;
            }
        }
        return false;
    }
}
