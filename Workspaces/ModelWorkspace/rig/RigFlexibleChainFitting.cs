using Godot;
using System;
using System.Collections.Generic;

// Estimate the center of an elongated surface at each chain joint. The
// When projection overlaps itself, a bounded surface graph can recover an
// open curved chain; ambiguous geometry still keeps the editable fallback.
internal static class RigFlexibleChainFitting
{
    internal static Vector3[]? Centers(Vector3[] samples,Vector3 axis,Vector3[] joints)
    {
        if(samples.Length<100||joints.Length<2||joints.Length>65||!axis.IsFinite()||!joints[0].IsFinite()||!joints[^1].IsFinite())return null;
        double axisLength=Math.Sqrt((double)axis.X*axis.X+(double)axis.Y*axis.Y+(double)axis.Z*axis.Z);
        if(!double.IsFinite(axisLength)||axisLength<=0)return null;
        axis=new Vector3((float)(axis.X/axisLength),(float)(axis.Y/axisLength),(float)(axis.Z/axisLength));
        Vector3 anchor=joints[0];
        double length=(double)(joints[^1].X-anchor.X)*axis.X+(double)(joints[^1].Y-anchor.Y)*axis.Y+(double)(joints[^1].Z-anchor.Z)*axis.Z;
        if(!double.IsFinite(length)||length<=0)return null;
        int count=joints.Length;
        var sum=new Vector3[count];var squared=new double[count];var weights=new double[count];
        foreach(var point in samples)
        {
            if(!point.IsFinite())continue;
            var relative=point-anchor;
            double projection=(double)relative.X*axis.X+(double)relative.Y*axis.Y+(double)relative.Z*axis.Z;
            double station=projection/length*(count-1);
            if(station < -1 || station > count)continue;
            var radial=relative-axis*(float)projection;
            int first=Math.Max(0,(int)Math.Floor(station));
            for(int i=first;i<=Math.Min(count-1,first+1);i++)
            {
                double weight=Math.Max(0,1-Math.Abs(station-i));
                if(weight<=0)continue;
                sum[i]+=radial*(float)weight;weights[i]+=weight;
                squared[i]+=((double)radial.X*radial.X+(double)radial.Y*radial.Y+(double)radial.Z*radial.Z)*weight;
            }
        }
        var result=new Vector3[count];double minimumSpread=double.PositiveInfinity,maximumSpread=0;
        for(int i=0;i<count;i++)
        {
            // Sparse or very wide cross sections do not provide a reliable
            // centerline; keep the original rig instead of guessing.
            if(weights[i]<2)return CurvedCenters(samples,count);
            var radial=sum[i]/(float)weights[i];
            double variance=Math.Max(0,squared[i]/weights[i]-((double)radial.X*radial.X+(double)radial.Y*radial.Y+(double)radial.Z*radial.Z));
            if(!double.IsFinite(variance)||Math.Sqrt(variance)>length*.35)return CurvedCenters(samples,count);
            double spread=Math.Sqrt(variance);minimumSpread=Math.Min(minimumSpread,spread);maximumSpread=Math.Max(maximumSpread,spread);
            double projection=length*i/(count-1);
            result[i]=anchor+radial+axis*(float)projection;
            var offset=result[i]-joints[i];
            double distance=Math.Sqrt((double)offset.X*offset.X+(double)offset.Y*offset.Y+(double)offset.Z*offset.Z);
            if(!result[i].IsFinite()||!double.IsFinite(distance)||distance>length*.45)return CurvedCenters(samples,count);
        }
        // A folded tube may have two separate arms in the same projected
        // slice. Their average lies in empty space, even though each slice
        // has plenty of samples. Try the surface path when those slices are
        // much wider than the narrowest part of the shape.
        if(maximumSpread>length*.1&&maximumSpread>minimumSpread*1.35)
        {
            var curved=CurvedCenters(samples,count);
            if(curved!=null)return curved;
        }
        // Suppress sampling noise without moving the endpoints or flattening
        // the broad bends which motivated the fit.
        var smoothed=(Vector3[])result.Clone();
        for(int i=1;i<count-1;i++)smoothed[i]=result[i]*.5f+(result[i-1]+result[i+1])*.25f;
        return smoothed;
    }

    internal static Vector3[]? CurvedCenters(Vector3[] samples,int count)
    {
        if(samples.Length<100||count<2||count>65)return null;
        bool first=true;Vector3 low=default,high=default;
        foreach(var point in samples)
        {
            if(!point.IsFinite())continue;
            if(first){low=high=point;first=false;}else{low=low.Min(point);high=high.Max(point);}
        }
        if(first)return null;
        // Work in a bounded, normalized grid so the graph is stable for very
        // small or very large models and never grows with world dimensions.
        Vector3 span=high-low;
        float scale=Math.Max(span.X,Math.Max(span.Y,span.Z));
        if(!float.IsFinite(scale)||scale<=0)return null;
        const float cell=1f/40;
        var cells=new Dictionary<Vector3I,int>();var sums=new List<Vector3>();var populations=new List<int>();
        foreach(var point in samples)
        {
            if(!point.IsFinite())continue;
            Vector3 p=(point-low)/scale;
            if(!p.IsFinite())continue;
            var key=new Vector3I((int)Math.Floor(p.X/cell),(int)Math.Floor(p.Y/cell),(int)Math.Floor(p.Z/cell));
            if(!cells.TryGetValue(key,out int index)){index=sums.Count;cells[key]=index;sums.Add(Vector3.Zero);populations.Add(0);}
            sums[index]+=p;populations[index]++;
        }
        if(cells.Count<24||cells.Count>80000)return null;
        var positions=new Vector3[cells.Count];var keys=new Vector3I[cells.Count];
        foreach(var entry in cells){keys[entry.Value]=entry.Key;positions[entry.Value]=sums[entry.Value]/populations[entry.Value];}
        (int Farthest,double[] Distances,int[] Parents,int Visited) Search(int start)
        {
            var distance=new double[positions.Length];Array.Fill(distance,double.PositiveInfinity);
            var parent=new int[positions.Length];Array.Fill(parent,-1);
            var queue=new PriorityQueue<int,double>();distance[start]=0;queue.Enqueue(start,0);int visited=0,far=start;
            while(queue.TryDequeue(out int current,out double cost))
            {
                if(cost>distance[current])continue;
                visited++;if(cost>distance[far])far=current;
                Vector3I key=keys[current];
                for(int z=-1;z<=1;z++)for(int y=-1;y<=1;y++)for(int x=-1;x<=1;x++)
                {
                    if(x==0&&y==0&&z==0)continue;
                    if(!cells.TryGetValue(key+new Vector3I(x,y,z),out int next))continue;
                    double step=positions[current].DistanceTo(positions[next]);
                    if(step<=0||!double.IsFinite(step))continue;
                    double candidate=cost+step;if(candidate>=distance[next])continue;
                    distance[next]=candidate;parent[next]=current;queue.Enqueue(next,candidate);
                }
            }
            return(far,distance,parent,visited);
        }
        var seed=Search(0);
        if(seed.Visited<positions.Length*.8)return null;
        var pathSearch=Search(seed.Farthest);
        int end=pathSearch.Farthest;double pathLength=pathSearch.Distances[end];
        double chord=positions[end].DistanceTo(positions[seed.Farthest]);
        // A graph path on a short, wide object is not evidence of a useful
        // armature. Require a clear fold and a meaningful open span.
        if(!double.IsFinite(pathLength)||chord<cell*3||pathLength<chord*1.2||pathLength>8)return null;
        var path=new List<int>();
        for(int at=end;at>=0;at=pathSearch.Parents[at]){path.Add(at);if(at==seed.Farthest)break;if(path.Count>positions.Length)return null;}
        if(path.Count<4||path[^1]!=seed.Farthest)return null;
        path.Reverse();
        // Average the nearby shell on both sides of the graph path. This
        // places joints inside a thin tube instead of on its visible surface.
        var centers=new Vector3[path.Count];
        for(int i=0;i<path.Count;i++)
        {
            int id=path[i];Vector3I key=keys[id];Vector3 sum=Vector3.Zero;double total=0;
            for(int z=-2;z<=2;z++)for(int y=-2;y<=2;y++)for(int x=-2;x<=2;x++)
            {
                if(!cells.TryGetValue(key+new Vector3I(x,y,z),out int neighbor))continue;
                float d=positions[id].DistanceTo(positions[neighbor]);
                if(d>cell*2)continue;
                double weight=1.0-d/(cell*2.01);sum+=positions[neighbor]*(float)weight;total+=weight;
            }
            centers[i]=total>0?sum/(float)total:positions[id];
        }
        var cumulative=new double[centers.Length];
        for(int i=1;i<centers.Length;i++)cumulative[i]=cumulative[i-1]+centers[i-1].DistanceTo(centers[i]);
        double totalLength=cumulative[^1];if(!double.IsFinite(totalLength)||totalLength<cell*3)return null;
        var normalized=new Vector3[count];int segment=1;
        for(int i=0;i<count;i++)
        {
            double target=totalLength*i/(count-1);
            while(segment<centers.Length-1&&cumulative[segment]<target)segment++;
            double width=cumulative[segment]-cumulative[segment-1];
            float t=width>0?(float)Math.Clamp((target-cumulative[segment-1])/width,0,1):0;
            normalized[i]=centers[segment-1].Lerp(centers[segment],t);
            if(!normalized[i].IsFinite())return null;
        }
        // A shortest path on a sphere or broad surface can also be curved.
        // Accept it only when most of the sampled surface lies near the path,
        // as expected for a hose or tail rather than a wide shell.
        double radius=Math.Max(cell*3,totalLength*.12),radiusSquared=radius*radius;
        int stride=Math.Max(1,positions.Length/2048),checkedCount=0,nearCount=0;
        for(int i=0;i<positions.Length;i+=stride)
        {
            var point=positions[i];double nearest=double.PositiveInfinity;
            for(int j=1;j<normalized.Length;j++)
            {
                var a=normalized[j-1];var direction=normalized[j]-a;
                double lengthSquared=direction.LengthSquared();
                double t=lengthSquared>0?Math.Clamp((point-a).Dot(direction)/lengthSquared,0,1):0;
                var delta=point-(a+direction*(float)t);
                nearest=Math.Min(nearest,(double)delta.X*delta.X+(double)delta.Y*delta.Y+(double)delta.Z*delta.Z);
            }
            checkedCount++;if(nearest<=radiusSquared)nearCount++;
        }
        if(checkedCount==0||nearCount<checkedCount*.8)return null;
        var result=new Vector3[count];
        for(int i=0;i<count;i++)
        {
            result[i]=low+normalized[i]*scale;
            if(!result[i].IsFinite())return null;
        }
        return result;
    }
}
