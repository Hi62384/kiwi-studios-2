using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;

public partial class BuildingLayoutOperations
{
    // Try connected corridors with an arbitrary simple outer polygon. Union
    // strips before clipping, so a branched hall may reach disconnected wings
    // that cannot be divided into exactly two rectangular room rows.
    private bool FlexibleLayout(Resource source,Settings floor,Vector2[] footprint,int roomCount,float width,
        string[] types,float[] weights,List<Settings> exterior,List<float> axes,Vector2 center,float wallThickness)
    {
        foreach(float angle in axes.Take(10))
        {
            var outline=footprint.Select(point=>(point-center).Rotated(-angle)).ToArray();
            var bounds=PlanBounds(outline);float half=width*.5f;
            if(bounds.Size.X<width+1.5f||bounds.Size.Y<width+1.5f||bounds.Size.X>100000||bounds.Size.Y>100000)continue;
            using var rng=new RandomNumberGenerator();
            using var seed=new GArray {source.Get("seed"),floor["id"],angle,"flexible"};
            rng.Seed=unchecked((uint)GD.Hash(seed));
            var candidates=new List<Vector2[]>();
            // Longitudinal strips, crosses and offset T/L branches.
            foreach(float x in new[]{.5f,.25f,.75f,.375f,.625f})
            {
                float column=bounds.Position.X+bounds.Size.X*x;
                if(column-half<=bounds.Position.X||column+half>=bounds.End.X)continue;
                var stem=new Rect2(column-half,bounds.Position.Y,width,bounds.Size.Y);
                candidates.Add(polygon(stem));
                foreach(float y in new[]{.5f,.25f,.75f})
                {
                    float row=bounds.Position.Y+bounds.Size.Y*y;
                    if(row-half<=bounds.Position.Y||row+half>=bounds.End.Y)continue;
                    foreach(int branch in new[]{0,1,2})
                    {
                        float low=branch==2?column-half:bounds.Position.X;
                        float high=branch==1?column+half:bounds.End.X;
                        var cross=new Rect2(low,row-half,high-low,width);
                        var merged=Geometry2D.MergePolygons(polygon(stem),polygon(cross));
                        if(merged.Count==1)candidates.Add(merged[0]);
                    }
                }
            }
            // Boundary-to-boundary corridors along diagonal visibility chords.
            // Only attempt long interior chords; the polygon clipping below
            // rejects disconnected corridors and insufficient-width doorways.
            var perimeter=PlanEdges(outline).Where(edge=>edge.Length>=width+1).OrderByDescending(edge=>edge.Length).Take(12).ToArray();
            for(int i=0;i<perimeter.Length;i++)for(int j=i+1;j<perimeter.Length;j++)
            {
                var a=perimeter[i].A.Lerp(perimeter[i].B,.5f);var b=perimeter[j].A.Lerp(perimeter[j].B,.5f);
                var delta=b-a;if(delta.Length()<width*3)continue;
                if(!Geometry2D.IsPointInPolygon(a.Lerp(b,.25f),outline)||!Geometry2D.IsPointInPolygon(a.Lerp(b,.5f),outline)||
                    !Geometry2D.IsPointInPolygon(a.Lerp(b,.75f),outline))continue;
                var forward=delta.Normalized();var side=forward.Orthogonal()*half;
                a-=forward*width;b+=forward*width;
                candidates.Add(new[]{a-side,b-side,b+side,a+side});
            }
            foreach(var corridor in candidates)
            {
                var clipped=Geometry2D.IntersectPolygons(outline,corridor);
                if(clipped.Count!=1)continue;
                var hall=clipped[0];
                if(PartitionHall(source,floor,outline,hall,roomCount,types,weights,exterior,angle,center,wallThickness,rng))return true;
            }
        }
        return false;
    }

    private bool PartitionHall(Resource source,Settings floor,Vector2[] outline,Vector2[] hall,int roomCount,
        string[] types,float[] weights,List<Settings> exterior,float angle,Vector2 center,float wallThickness,RandomNumberGenerator rng)
    {
        double minimumDoor=Math.Max(1.05,.85+wallThickness);
        bool Usable(Vector2[] polygon,Vector2[] hall)
        {
            if(polygon.Length<3||polygon.Length>256||PlanArea(polygon)<2.25)return false;
            var size=PlanBounds(polygon).Size;
            return size.X>=1.5f&&size.Y>=1.5f&&Geometry2D.TriangulatePolygon(polygon).Length>0&&
                SharedPlanEdges(polygon,hall).Any(edge=>edge.Length>=minimumDoor);
        }
        if(hall.Length<3||hall.Length>256||Geometry2D.TriangulatePolygon(hall).Length==0)return false;
        double total=PlanArea(outline),hallArea=PlanArea(hall);
        if(hallArea>total*.65||total-hallArea<roomCount*2.25)return false;
        double inside=Geometry2D.IntersectPolygons(outline,hall).Sum(part=>PlanArea(part));
        if(Math.Abs(inside-hallArea)>Math.Max(.01,hallArea*.0001))return false;
        var remaining=Geometry2D.ClipPolygons(outline,hall).Where(part=>part.Length>=3&&PlanArea(part)>.001)
            .OrderBy(part=>PlanBounds(part).Position.Y).ThenBy(part=>PlanBounds(part).Position.X).ToList();
        // Hole contours are not independent rooms. Their unsigned area
        // would exceed the true remainder, so reject those candidates.
        if(remaining.Count==0||remaining.Count>roomCount||Math.Abs(remaining.Sum(part=>PlanArea(part))+hallArea-total)>Math.Max(.01,total*.0001)||
            remaining.Any(part=>!Usable(part,hall)))return false;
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
        if(remaining.Count!=roomCount)return false;
        var rooms=new List<PlanRoom>{new(-1,-1,hall)};
        for(int i=0;i<remaining.Count;i++)rooms.Add(new PlanRoom(i,i,remaining[i]));
        return InstallPolygonRooms(source,floor,exterior,rooms,angle,center,wallThickness,types);
    }
}
