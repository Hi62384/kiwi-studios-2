using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;

public partial class MorphAnalysisOperations : RefCounted
{
    internal const int MaximumFeatureCount=128;
    public Settings analyze(Image? image)
    {
        Settings Empty()=>new() {["empty"]=true,["valid"]=false,["contour"]=Array.Empty<Vector2>(),["contours"]=new GArray(),["regions"]=0,["holes"]=0,["palette"]=new GArray(),["mask"]=Array.Empty<byte>(),["bounds"]=new Rect2(Vector2.Zero,Vector2.One),["center"]=new Vector2(.5f,.5f),["size"]=image!=null&&!image.IsEmpty()?image.GetSize():Vector2I.Zero};
        if(image==null||image.IsEmpty())return Empty();
        var size=image.GetSize();
        if((long)size.X*size.Y>4_194_304)throw new ArgumentException("Morph analysis image exceeds the size limit.");
        using var converted=image.GetFormat()==Image.Format.Rgba8?null:(Image)image.Duplicate();
        converted?.Convert(Image.Format.Rgba8);
        var data=converted??image;
        var pixels=data.GetData();
        int pixelCount=checked(size.X*size.Y);
        if(pixels.LongLength<(long)pixelCount*4)throw new ArgumentException("Morph analysis image has incomplete pixel data.");
        double mass=0;
        // Large opaque regions can contain millions of pixels. Accumulating
        // their weighted coordinates in float loses low-order increments and
        // biases the landmark toward the beginning of the scan.
        double centerXSum=0,centerYSum=0;
        float maximum=0;
        double visibleMass=0;
        int minX=size.X,minY=size.Y,maxX=-1,maxY=-1;
        for(int index=0;index<pixelCount;index++)
        {
            float alpha=pixels[index*4+3]/255f;
            maximum=Math.Max(maximum,alpha);
            visibleMass+=alpha;
        }
        if(maximum<.003f)return Empty();
        var mask=new byte[pixelCount];
        // Every nonzero RGBA8 alpha contributes visible artwork. A global
        // fraction of the most opaque pixel silently removes translucent
        // regions whenever a drawing also contains an opaque detail; their
        // signed-distance fields then erase those regions during a morph.
        const float threshold=1f/255f;
        for(int index=0;index<pixelCount;index++)
        {
            int offset=index*4;
            float alpha=pixels[offset+3]/255f;
            mask[index]=(byte)(alpha>=threshold?1:0);
            if(alpha<threshold)continue;
            int pixelX=index%size.X,pixelY=index/size.X;
            minX=Math.Min(minX,pixelX);minY=Math.Min(minY,pixelY);maxX=Math.Max(maxX,pixelX);maxY=Math.Max(maxY,pixelY);
            var uv=(new Vector2(index%size.X,index/size.X)+Vector2.One*.5f)/(Vector2)size;
            mass+=alpha;
            centerXSum+=(double)uv.X*alpha;
            centerYSum+=(double)uv.Y*alpha;
        }
        var center=new Vector2((float)(centerXSum/mass),(float)(centerYSum/mass));

        // Preserve disconnected details as separate correspondence features.
        // Adjacent colors are compared directly rather than requiring an exact
        // quantization bin: a tiny color change across a bin boundary should
        // not split one feature into unrelated pieces. The seed bound also
        // prevents a long gradient from merging every color into one region.
        // Preserve substantially more small internal details while keeping
        // correspondence assignment's cubic refinement bounded.
        var topFeatures=new PriorityQueue<Settings,(double Mass,int Tie)>();
        var visited=new byte[pixelCount];
        var queue=new int[pixelCount];
        // Keep faint visible details as possible landmarks. The bounded heap
        // limits the number retained for matching, including for noisy art.
        double minimumFeatureMass=1.0/255.0;
        for(int start=0;start<pixelCount;start++)
        {
            if(pixels[start*4+3]==0||visited[start]!=0)continue;
            int seedOffset=start*4;
            int colorId=((pixels[seedOffset]>>5)*64+(pixels[seedOffset+1]>>5)*8+(pixels[seedOffset+2]>>5));
            int head=0,tail=0;
            queue[tail++]=start;
            visited[start]=1;
            double featureMass=0;
            double pointXSum=0,pointYSum=0,redSum=0,greenSum=0,blueSum=0;
            while(head<tail)
            {
                int current=queue[head++],x=current%size.X,y=current/size.X,offset=current*4;
                float alpha=pixels[offset+3]/255f;
                featureMass+=alpha;
                pointXSum+=(x+.5)*alpha;
                pointYSum+=(y+.5)*alpha;
                redSum+=pixels[offset]*(double)alpha;
                greenSum+=pixels[offset+1]*(double)alpha;
                blueSum+=pixels[offset+2]*(double)alpha;
                for(int dy=-1;dy<=1;dy++)
                for(int dx=-1;dx<=1;dx++)
                {
                    if(dx==0&&dy==0)continue;
                    int nx=x+dx,ny=y+dy;
                    if((uint)nx>=(uint)size.X||(uint)ny>=(uint)size.Y)continue;
                    int next=ny*size.X+nx;
                    if(visited[next]!=0||pixels[next*4+3]==0)continue;
                    int candidateOffset=next*4;
                    int localR=pixels[candidateOffset]-pixels[offset];
                    int localG=pixels[candidateOffset+1]-pixels[offset+1];
                    int localB=pixels[candidateOffset+2]-pixels[offset+2];
                    int seedR=pixels[candidateOffset]-pixels[seedOffset];
                    int seedG=pixels[candidateOffset+1]-pixels[seedOffset+1];
                    int seedB=pixels[candidateOffset+2]-pixels[seedOffset+2];
                    if(localR*localR+localG*localG+localB*localB>24*24 ||
                       seedR*seedR+seedG*seedG+seedB*seedB>48*48)continue;
                    visited[next]=1;
                    queue[tail++]=next;
                }
            }
            if(featureMass<minimumFeatureMass)continue;
            Vector2 centroid=new((float)(pointXSum/featureMass),(float)(pointYSum/featureMass));
            // Most tiny regions will not fit in the bounded feature set.
            // Reject them before searching for a representative pixel or
            // allocating an engine dictionary, which matters for noisy art
            // with many thousands of disconnected colors.
            int centerX=(int)Math.Round(centroid.X);
            int centerY=(int)Math.Round(centroid.Y);
            int tie=unchecked(centerX*73856093^centerY*19349663^(int)colorId*83492791);
            var priority=(featureMass,tie);
            if(topFeatures.Count>=MaximumFeatureCount&&topFeatures.TryPeek(out _,out var smallest)&&priority.CompareTo(smallest)<=0)
                continue;
            // The weighted centroid of a crescent, ring, or outline can lie
            // in transparent space. Choose the region pixel nearest that
            // centroid so a correspondence landmark remains on its detail.
            Vector2 representative=centroid;
            float nearest=float.PositiveInfinity;
            for(int index=0;index<tail;index++)
            {
                int pixel=queue[index];
                var point=new Vector2(pixel%size.X+.5f,pixel/size.X+.5f);
                float distance=point.DistanceSquaredTo(centroid);
                if(distance>=nearest)continue;
                nearest=distance;representative=point;
            }
            var feature=new Settings
            {
                ["point"]=representative/(Vector2)size,
                ["color"]=new Vector3((float)(redSum/(255.0*featureMass)),
                    (float)(greenSum/(255.0*featureMass)),(float)(blueSum/(255.0*featureMass))),
                ["mass"]=featureMass/visibleMass
            };
            if(topFeatures.Count<MaximumFeatureCount)topFeatures.Enqueue(feature,priority);
            else {topFeatures.Dequeue().Dispose();topFeatures.Enqueue(feature,priority);}
        }
        var features=topFeatures.UnorderedItems.Select(entry=>entry.Element)
            .OrderByDescending(feature=>feature["mass"].AsDouble())
            .ThenBy(feature=>feature["point"].AsVector2().X)
            .ThenBy(feature=>feature["point"].AsVector2().Y).ToArray();
        var palette=new GArray();
        foreach(var feature in features)palette.Add(feature);
        using var bitmap = new Bitmap();
        // The mask includes pixels exactly at the threshold, while Godot's
        // bitmap API uses a strict greater-than comparison. Include the same
        // boundary pixels in both representations so faint artwork does not
        // produce a contour that disagrees with its topology and bounds.
        bitmap.CreateFromImageAlpha(data, MathF.BitDecrement(threshold));
        var polygons = bitmap.OpaqueToPolygons(new Rect2I(Vector2I.Zero, size), 1.25f);
        var contour = Array.Empty<Vector2>();
        var contours = new GArray();
        double area = 0;
        foreach (var polygon in polygons)
        {
            if (polygon.Length < 3) continue;
            var normalized = new Vector2[polygon.Length];
            for (int index = 0; index < polygon.Length; index++)
            {
                normalized[index] = (polygon[index] / (Vector2)size).Clamp(Vector2.Zero, Vector2.One);
            }
            contours.Add(normalized);
            double candidate = Math.Abs(signed_area(polygon));
            if (candidate > area) { area = candidate; contour = normalized; }
        }
        if (signed_area(contour) < 0) Array.Reverse(contour);
        Array.Clear(visited, 0, visited.Length);
        var topology = RegionsWithBuffers(mask, size, visited, queue);
        var bounds = maxX >= minX && maxY >= minY
            ? new Rect2(new Vector2((float)minX/size.X,(float)minY/size.Y),
                new Vector2((float)(maxX+1-minX)/size.X,(float)(maxY+1-minY)/size.Y))
            : new Rect2(center,Vector2.Zero);
        return new Settings
        {
            ["empty"] = false, ["valid"] = contour.Length >= 3, ["contour"] = contour,
            ["contours"] = contours, ["bounds"] = bounds, ["center"] = center,
            ["palette"] = palette, ["mask"] = mask, ["size"] = size,
            ["regions"] = topology["regions"], ["holes"] = topology["holes"], ["region_data"] = topology["region_data"], ["hole_data"] = topology["hole_data"]
        };
    }
    public double signed_area(Vector2[] points)
    {
        if (points.Length < 3) return 0;
        // Subtract a local origin before multiplying and accumulate in double
        // precision. Computing each cross product in Vector2's float
        // precision loses the winding of small contours near a canvas edge.
        double originX = points[0].X, originY = points[0].Y, twiceArea = 0;
        for (int index = 1; index + 1 < points.Length; index++)
        {
            double ax = (double)points[index].X - originX, ay = (double)points[index].Y - originY;
            double bx = (double)points[index + 1].X - originX, by = (double)points[index + 1].Y - originY;
            twiceArea += ax * by - ay * bx;
        }
        return twiceArea * .5;
    }
    public Settings regions(byte[] mask,Vector2I size)
    {
        if(size.X<=0||size.Y<=0||(long)size.X*size.Y!=mask.Length||mask.Length>4_194_304)throw new ArgumentException("Morph topology mask dimensions do not match its samples.");return RegionsWithBuffers(mask,size,new byte[mask.Length],new int[mask.Length]);
    }
    // Descriptors are deliberately bounded; the exact region/hole counts still
    // cover the entire mask even for noisy art with thousands of islands.
    internal const int MaximumTopologyRegions = 16;
    private static Settings RegionsWithBuffers(byte[] mask,Vector2I size,byte[] visited,int[] queue)
    {
        int regions=0,holes=0;
        using var descriptors=new GArray();using var holeDescriptors=new GArray();
        for(int start=0;start<mask.Length;start++)
        {
            if(visited[start]!=0)continue;
            bool ink=mask[start]!=0,border=false;
            queue[0]=start;int tail=1,cursor=0;visited[start]=1;
            int minX=size.X,minY=size.Y,maxX=-1,maxY=-1;
            long sumX=0,sumY=0;
            while(cursor<tail)
            {
                int index=queue[cursor++],x=index%size.X,y=index/size.X;
                border|=x==0||y==0||x==size.X-1||y==size.Y-1;
                if(ink?regions<MaximumTopologyRegions:!border&&holes<MaximumTopologyRegions)
                {
                    minX=Math.Min(minX,x);minY=Math.Min(minY,y);
                    maxX=Math.Max(maxX,x);maxY=Math.Max(maxY,y);
                    sumX+=x;sumY+=y;
                }
                void Visit(int next)
                {
                    if(next>=0&&visited[next]==0&&(mask[next]!=0)==ink)
                    {visited[next]=1;queue[tail++]=next;}
                }
                Visit(x>0?index-1:-1);Visit(x<size.X-1?index+1:-1);
                Visit(y>0?index-size.X:-1);Visit(y<size.Y-1?index+size.X:-1);
                // Use complementary connectivity for ink and background.
                // Otherwise diagonally touching ink can create a false hole.
                if(ink)
                {
                    Visit(x>0&&y>0?index-size.X-1:-1);Visit(x<size.X-1&&y>0?index-size.X+1:-1);
                    Visit(x>0&&y<size.Y-1?index+size.X-1:-1);Visit(x<size.X-1&&y<size.Y-1?index+size.X+1:-1);
                }
            }
            if(!ink&&border)continue;
            int count=ink?++regions:++holes;
            var destination=ink?descriptors:holeDescriptors;
            if(count<=MaximumTopologyRegions)
            {
                using var descriptor=new Settings
                {
                    ["center"]=new Vector2((float)((sumX/(double)tail+.5)/size.X),
                        (float)((sumY/(double)tail+.5)/size.Y)),
                    ["bounds"]=new Rect2(new Vector2(minX/(float)size.X,minY/(float)size.Y),
                        new Vector2((maxX+1-minX)/(float)size.X,(maxY+1-minY)/(float)size.Y)),
                    ["area"]=tail/(double)mask.Length
                };
                destination.Add(descriptor);
            }
            else if(count==MaximumTopologyRegions+1)destination.Clear();
        }
        return new Settings {["regions"]=regions,["holes"]=holes,["region_data"]=descriptors,["hole_data"]=holeDescriptors};
    }
    public Vector2[] resample(Vector2[] points,int count)
    {
        if(count<3||points.Length<3||Array.Exists(points,point=>!point.IsFinite()))return Array.Empty<Vector2>();
        var result=new Vector2[count];var lengths=new double[points.Length+1];double total=0;
        for(int index=0;index<points.Length;index++)
        {
            double segment=points[index].DistanceTo(points[(index+1)%points.Length]);
            if(!double.IsFinite(segment))return Array.Empty<Vector2>();
            total+=segment;lengths[index+1]=total;
        }
        if(!double.IsFinite(total)||total<=1e-12)return Array.Empty<Vector2>();
        int edge=0;
        for(int index=0;index<count;index++)
        {
            double distance=total*index/count;
            while(edge+1<points.Length&&lengths[edge+1]<=distance)edge++;
            double segmentLength=lengths[edge+1]-lengths[edge];
            if(segmentLength<=1e-12)
            {
                // Skip repeated contour vertices without allowing a zero
                // denominator to pull samples toward the wrong endpoint.
                int next=edge;
                while(next+1<points.Length&&lengths[next+1]-lengths[next]<=1e-12)next++;
                edge=Math.Min(next,points.Length-1);
                segmentLength=lengths[edge+1]-lengths[edge];
                if(segmentLength<=1e-12)return Array.Empty<Vector2>();
            }
            float weight=(float)Math.Clamp((distance-lengths[edge])/segmentLength,0,1);
            result[index]=points[edge].Lerp(points[(edge+1)%points.Length],weight);
            if(!result[index].IsFinite())return Array.Empty<Vector2>();
        }
        return result;
    }
    public Settings match(Settings first,Settings last,int count,string alignment)
    {
        if(count<3)throw new ArgumentException("Morph correspondence requires at least three samples.");
        var firstBounds=first["bounds"].AsRect2();var lastBounds=last["bounds"].AsRect2();
        if(alignment=="Bounds"&&(!firstBounds.Size.IsFinite()||!lastBounds.Size.IsFinite()||
            firstBounds.Size.X<=0||firstBounds.Size.Y<=0||lastBounds.Size.X<=0||lastBounds.Size.Y<=0))
            throw new ArgumentException("Morph correspondence requires nonempty finite bounds.");
        var contourA=first["contour"].AsVector2Array();var contourB=last["contour"].AsVector2Array();
        // Resample in the same coordinate system used for matching. Sampling
        // first in image space distributes points differently when equivalent
        // drawings have different aspect ratios, even after normalization.
        var a=alignment=="Bounds"?resample(contourA.Select(point=>(point-firstBounds.Position)/firstBounds.Size).ToArray(),count):resample(contourA,count);
        var b=alignment=="Bounds"?resample(contourB.Select(point=>(point-lastBounds.Position)/lastBounds.Size).ToArray(),count):resample(contourB,count);
        if(a.Length!=count||b.Length!=count)throw new ArgumentException("Morph correspondence requires two valid contours.");
        var source=new Vector2[count];var target=new Vector2[count];var curvatureA=new float[count];var curvatureB=new float[count];
        for(int i=0;i<count;i++)
        {
            source[i]=alignment=="Bounds"?firstBounds.Position+a[i]*firstBounds.Size:a[i];
            target[i]=alignment=="Bounds"?lastBounds.Position+b[i]*lastBounds.Size:b[i];
            if(!a[i].IsFinite()||!b[i].IsFinite())throw new ArgumentException("Morph correspondence requires finite contours.");
        }
        for(int i=0;i<count;i++)
        {
            int previous=(i+count-2)%count,next=(i+2)%count;
            curvatureA[i]=(a[previous]-a[i]).Normalized().Dot((a[next]-a[i]).Normalized());
            curvatureB[i]=(b[previous]-b[i]).Normalized().Dot((b[next]-b[i]).Normalized());
        }
        Vector2 centerA=Vector2.Zero;foreach(Vector2 point in a)centerA+=point/count;
        Vector2 centerB=Vector2.Zero;foreach(Vector2 point in b)centerB+=point/count;
        double best=double.PositiveInfinity;int phase=0;bool reversed=false;
        // Contour extraction can return opposite winding for two drawings of
        // the same shape. Search both directions so a clockwise/counterclockwise
        // mismatch does not twist the entire morph while still allowing cyclic
        // start-point alignment.
        bool sameWinding=signed_area(a)*signed_area(b)>0;
        for(int direction=0;direction<2;direction++)
        for(int shift=0;shift<count;shift++)
        {
            bool candidateReversed=direction==1;double covariance=0,cross=0,targetEnergy=0;
            // A correspondence with opposite winding necessarily folds the
            // interior. Reverse only when the original contours disagree.
            if(candidateReversed==sameWinding)continue;
            for(int i=0;i<count;i++)
            {
                int next=candidateReversed?(shift-i+count)%count:(i+shift)%count;
                // Find the least-squares rotation and scale for this cyclic
                // candidate. This fit is only used to decide correspondence;
                // the returned target samples stay in their authored pose so
                // their real translation, rotation, and scale still animate.
                Vector2 sourceOffset=a[i]-centerA,targetOffset=b[next]-centerB;
                covariance+=targetOffset.Dot(sourceOffset);cross+=targetOffset.X*sourceOffset.Y-targetOffset.Y*sourceOffset.X;
                targetEnergy+=targetOffset.LengthSquared();
            }
            double angle=Math.Atan2(cross,covariance),cosine=Math.Cos(angle),sine=Math.Sin(angle);
            double scale=targetEnergy>1e-12?Math.Sqrt(covariance*covariance+cross*cross)/targetEnergy:1;
            if(!double.IsFinite(scale)||scale<1e-8)scale=1;
            double score=0;
            for(int sample=0;sample<count;sample++)
            {
                int pairedIndex=candidateReversed?(shift-sample+count)%count:(sample+shift)%count;
                Vector2 centered=b[pairedIndex]-centerB;
                Vector2 fitted=new((float)((centered.X*cosine-centered.Y*sine)*scale+centerA.X),
                    (float)((centered.X*sine+centered.Y*cosine)*scale+centerA.Y));
                score+=a[sample].DistanceSquaredTo(fitted)+.06*Math.Abs(curvatureA[sample]-curvatureB[pairedIndex]);
            }
            // Near-symmetric contours have many equally plausible cyclic
            // matches. Prefer the one needing less rotation so an ellipse
            // doesn't unexpectedly turn a quarter turn while changing shape.
            score+=count*.002*(1-cosine);
            if(double.IsFinite(score)&&score<best){best=score;phase=shift;reversed=candidateReversed;}
        }
        // Integer shifts can only align vertices whose start offsets happen
        // to be multiples of the resampling step. Refine the best cyclic
        // candidate against the original closed contour at fractional phase.
        // Scratch storage is reused for every trial.
        var path=alignment=="Bounds"?contourB.Select(point=>(point-lastBounds.Position)/lastBounds.Size).ToArray():contourB;
        var cumulative=new double[path.Length+1];
        for(int i=0;i<path.Length;i++)cumulative[i+1]=cumulative[i]+path[i].DistanceTo(path[(i+1)%path.Length]);
        double perimeter=cumulative[^1];
        var trial=new Vector2[count];var pairedNormalized=new Vector2[count];
        void Sample(double offset)
        {
            for(int i=0;i<count;i++)
            {
                double distance=(offset+(reversed?-i:i))/count;
                distance=(distance-Math.Floor(distance))*perimeter;
                int edge=Array.BinarySearch(cumulative,distance);
                if(edge<0)edge=~edge-1;
                edge=Math.Clamp(edge,0,path.Length-1);
                while(edge+1<path.Length&&cumulative[edge+1]<=distance)edge++;
                double length=cumulative[edge+1]-cumulative[edge];
                trial[i]=path[edge].Lerp(path[(edge+1)%path.Length],length>0?(float)Math.Clamp((distance-cumulative[edge])/length,0,1):0);
            }
        }
        double Evaluate(double offset)
        {
            Sample(offset);
            Vector2 center=Vector2.Zero;foreach(var p in trial)center+=p/count;
            double dot=0,cross=0,energy=0;
            for(int i=0;i<count;i++)
            {
                var p=a[i]-centerA;var q=trial[i]-center;
                dot+=q.Dot(p);cross+=(double)q.X*p.Y-(double)q.Y*p.X;energy+=q.LengthSquared();
            }
            double angle=Math.Atan2(cross,dot),cos=Math.Cos(angle),sin=Math.Sin(angle);
            double scale=energy>1e-12?Math.Sqrt(dot*dot+cross*cross)/energy:1;
            if(!double.IsFinite(scale)||scale<1e-8)scale=1;
            double score=0;
            for(int i=0;i<count;i++)
            {
                var q=trial[i]-center;
                var fitted=new Vector2((float)((q.X*cos-q.Y*sin)*scale+centerA.X),(float)((q.X*sin+q.Y*cos)*scale+centerA.Y));
                var curve=(trial[(i+count-2)%count]-trial[i]).Normalized().Dot((trial[(i+2)%count]-trial[i]).Normalized());
                score+=a[i].DistanceSquaredTo(fitted)+.06*Math.Abs(curvatureA[i]-curve);
            }
            return score;
        }
        double refinedPhase=phase,refinedCost=Evaluate(phase);
        Array.Copy(trial,pairedNormalized,count);
        // The coarse search establishes the winding and nearby minimum;
        // bounded ternary refinement only optimizes sub-sample alignment.
        double left=phase-1,right=phase+1;
        for(int iteration=0;iteration<24;iteration++)
        {
            double x=left+(right-left)/3,y=right-(right-left)/3;
            double sx=Evaluate(x);
            if(sx<refinedCost){refinedCost=sx;refinedPhase=x;Array.Copy(trial,pairedNormalized,count);}
            double sy=Evaluate(y);
            if(sy<refinedCost){refinedCost=sy;refinedPhase=y;Array.Copy(trial,pairedNormalized,count);}
            if(sx<sy)right=y;else left=x;
        }
        var paired=new Vector2[count];
        for(int i=0;i<count;i++)paired[i]=alignment=="Bounds"?lastBounds.Position+pairedNormalized[i]*lastBounds.Size:pairedNormalized[i];
        return new Settings {["a"]=source,["b"]=paired,["cost"]=refinedCost/count,["phase"]=phase,["phase_fraction"]=refinedPhase,["reversed"]=reversed};
    }
    internal static int[] MinimumCostAssignment(double[,] costs)
    {
        int rows=costs.GetLength(0),columns=costs.GetLength(1);
        if(rows==0||columns<rows)return Array.Empty<int>();
        var rowPotential=new double[rows+1];var columnPotential=new double[columns+1];
        var matchedRow=new int[columns+1];var previousColumn=new int[columns+1];
        // Reuse the augmenting-path scratch storage for every row. Allocating
        // two arrays per feature creates hundreds of short-lived objects per
        // correspondence solve, which is avoidable because the work is
        // strictly sequential.
        var minimum=new double[columns+1];var visited=new bool[columns+1];
        for(int row=1;row<=rows;row++)
        {
            matchedRow[0]=row;int currentColumn=0;
            Array.Fill(minimum,double.PositiveInfinity);Array.Clear(visited,0,visited.Length);
            do
            {
                visited[currentColumn]=true;int currentRow=matchedRow[currentColumn];
                double adjustment=double.PositiveInfinity;int nextColumn=0;
                for(int column=1;column<=columns;column++)
                {
                    if(visited[column])continue;
                    double reduced=costs[currentRow-1,column-1]-rowPotential[currentRow]-columnPotential[column];
                    if(reduced<minimum[column]){minimum[column]=reduced;previousColumn[column]=currentColumn;}
                    if(minimum[column]<adjustment){adjustment=minimum[column];nextColumn=column;}
                }
                if(!double.IsFinite(adjustment))return Array.Empty<int>();
                for(int column=0;column<=columns;column++)
                    if(visited[column]){rowPotential[matchedRow[column]]+=adjustment;columnPotential[column]-=adjustment;}
                    else minimum[column]-=adjustment;
                currentColumn=nextColumn;
            }while(matchedRow[currentColumn]!=0);
            do
            {
                int prior=previousColumn[currentColumn];matchedRow[currentColumn]=matchedRow[prior];currentColumn=prior;
            }while(currentColumn!=0);
        }
        var assignment=new int[rows];Array.Fill(assignment,-1);
        for(int column=1;column<=columns;column++)if(matchedRow[column]>0)assignment[matchedRow[column]-1]=column-1;
        return assignment;
    }
    private static (Vector2 Center,float Scale) FeatureCoordinates(Settings analysis,Rect2 bounds)
    {
        Vector2 center=analysis.TryGetValue("center",out var centerValue)?centerValue.AsVector2():bounds.GetCenter();
        if(!center.IsFinite())center=bounds.GetCenter();
        var contour=analysis.TryGetValue("contour",out var contourValue)?contourValue.AsVector2Array():Array.Empty<Vector2>();
        double radiusSquared=0;int count=0;
        foreach(Vector2 point in contour)
        {
            if(!point.IsFinite())continue;
            double distance=point.DistanceSquaredTo(center);
            if(!double.IsFinite(distance))continue;
            radiusSquared+=distance;count++;
        }
        float scale=count>0?(float)Math.Sqrt(radiusSquared/count):bounds.Size.Length()*.5f;
        if(!float.IsFinite(scale)||scale<1e-12f)scale=Math.Max(1e-12f,bounds.Size.Length()*.5f);
        return (center,scale);
    }
    // Compare feature colors perceptually rather than measuring RGB distance.
    // A small channel change can cross a quantization boundary and dominate
    // feature matching even when the colors look nearly identical. OKLab
    // keeps this inexpensive while giving the assignment a more stable color
    // signal for multicolored artwork and recolored states.
    private static Vector3 ToOklab(Vector3 srgb)
    {
        static double Linear(double value)
        {
            value = Math.Clamp(value, 0, 1);
            return value <= .04045 ? value / 12.92 : Math.Pow((value + .055) / 1.055, 2.4);
        }
        double r = Linear(srgb.X), g = Linear(srgb.Y), b = Linear(srgb.Z);
        double l = Math.Cbrt(.4122214708 * r + .5363325363 * g + .0514459929 * b);
        double m = Math.Cbrt(.2119034982 * r + .6806995451 * g + .1073969566 * b);
        double s = Math.Cbrt(.0883024619 * r + .2817188376 * g + .6299787005 * b);
        return new Vector3(
            (float)(.2104542553 * l + .7936177850 * m - .0040720468 * s),
            (float)(1.9779984951 * l - 2.4285922050 * m + .4505937099 * s),
            (float)(.0259040371 * l + .7827717662 * m - .8086757660 * s));
    }
    public Godot.Collections.Array<Settings> landmarks(Settings first,Settings last) => Landmarks(first,last,null,null);
    internal Godot.Collections.Array<Settings> landmarks_aligned(Settings first,Settings last,Vector2[] contourA,Vector2[] contourB)
        => Landmarks(first,last,contourA,contourB);
    private Godot.Collections.Array<Settings> Landmarks(Settings first,Settings last,Vector2[]? contourA,Vector2[]? contourB)
    {
        var result=new Godot.Collections.Array<Settings>();var source=first["palette"].AsGodotArray();var target=last["palette"].AsGodotArray();
        var boundsA=first["bounds"].AsRect2();var boundsB=last["bounds"].AsRect2();
        var spaceA=FeatureCoordinates(first,boundsA);var spaceB=FeatureCoordinates(last,boundsB);
        int sourceCount=Math.Min(MaximumFeatureCount,source.Count),targetCount=Math.Min(MaximumFeatureCount,target.Count);
        const double Invalid=1e6,Unmatched=.05;
        var costs=new double[sourceCount,targetCount+sourceCount];
        var admissible=new bool[sourceCount,targetCount];
        var localA=new Vector2[sourceCount];
        var localB=new Vector2[targetCount];
        double cosine=1,sine=0;
        if(contourA!=null&&contourB!=null&&contourA.Length==contourB.Length&&contourA.Length>=3)
        {
            // The contour matcher already establishes corresponding points.
            // Use their best-fit rotation to compare feature positions in a
            // common frame, so similarly colored details do not swap merely
            // because the drawing was rotated between its states.
            double ax=0,ay=0,bx=0,by=0;int count=0;
            for(int i=0;i<contourA.Length;i++)if(contourA[i].IsFinite()&&contourB[i].IsFinite())
            {ax+=contourA[i].X;ay+=contourA[i].Y;bx+=contourB[i].X;by+=contourB[i].Y;count++;}
            if(count>=3)
            {
                ax/=count;ay/=count;bx/=count;by/=count;double dot=0,cross=0;
                for(int i=0;i<contourA.Length;i++)if(contourA[i].IsFinite()&&contourB[i].IsFinite())
                {
                    double x=contourA[i].X-ax,y=contourA[i].Y-ay,u=contourB[i].X-bx,v=contourB[i].Y-by;
                    dot+=u*x+v*y;cross+=u*y-v*x;
                }
                double magnitude=Math.Sqrt(dot*dot+cross*cross);
                if(double.IsFinite(magnitude)&&magnitude>1e-12){cosine=dot/magnitude;sine=cross/magnitude;}
            }
        }
        var targetColors=new Vector3[targetCount];
        var targetMasses=new double[targetCount];
        var validTargets=new bool[targetCount];
        for(int j=0;j<targetCount;j++)
        {
            var feature=target[j].AsGodotDictionary();
            var point=feature["point"].AsVector2();
            var color=feature["color"].AsVector3();
            double mass=feature["mass"].AsDouble();
            if(!point.IsFinite()||!color.IsFinite()||!double.IsFinite(mass)||mass<=0)continue;
            var local=(point-spaceB.Center)/spaceB.Scale;
            localB[j]=new Vector2((float)(local.X*cosine-local.Y*sine),(float)(local.X*sine+local.Y*cosine));
            targetColors[j]=ToOklab(color);targetMasses[j]=mass;validTargets[j]=true;
        }
        for(int i=0;i<sourceCount;i++)
        {
            var a=source[i].AsGodotDictionary();var aPoint=a["point"].AsVector2();var aColor=a["color"].AsVector3();double aMass=a["mass"].AsDouble();
            for(int dummy=0;dummy<sourceCount;dummy++)costs[i,targetCount+dummy]=Unmatched;
            if(!aPoint.IsFinite()||!aColor.IsFinite()||!double.IsFinite(aMass)||aMass<=0)continue;
            localA[i]=(aPoint-spaceA.Center)/spaceA.Scale;
            Vector3 perceptualColor=ToOklab(aColor);
            for(int j=0;j<targetCount;j++)
            {
                if(!validTargets[j])continue;
                double color=perceptualColor.DistanceSquaredTo(targetColors[j]),ratio=Math.Min(aMass,targetMasses[j])/Math.Max(aMass,targetMasses[j]);
                if(ratio<.025)continue;
                double spatial=localA[i].IsFinite()&&localB[j].IsFinite()?Math.Min(2,localA[i].DistanceSquaredTo(localB[j])):0;
                // A detail may be recolored between states. Preserve the
                // color-first match where possible, but allow a differently
                // colored region to match when its relative location and
                // coverage give strong independent evidence of identity.
                bool recolored=color>.025;
                if(recolored&&(ratio<.35||spatial>.25))continue;
                double cost=recolored
                    ? .018+.008*Math.Min(1,color)+.02*spatial+.006*(1-ratio)
                    : color+.004*spatial+.002*(1-ratio);
                if(!double.IsFinite(cost))continue;
                costs[i,j]=cost;admissible[i,j]=true;
            }
        }
        for(int i=0;i<sourceCount;i++)for(int j=0;j<targetCount;j++)if(!admissible[i,j])costs[i,j]=Invalid;
        // Keep the original feature costs so each spatial-refinement pass is
        // evaluated from the same baseline instead of compounding its prior
        // pass. At the bounded 128-feature limit this matrix is small, and the
        // snapshot is required for deterministic one-to-one reassignment.
        var baseCosts=(double[,])costs.Clone();
        var assignment=MinimumCostAssignment(costs);
        // Refine the one-to-one match against the spatial relationships among
        // already paired features. Pairwise distances are invariant to global
        // rotation and scale, so same-colored details stay associated with
        // their neighbors when the component changes size or orientation.
        for(int pass=0;pass<2;pass++)
        {
            Array.Copy(baseCosts,costs,baseCosts.Length);
            for(int i=0;i<sourceCount;i++)
            for(int j=0;j<targetCount;j++)
            {
                if(!admissible[i,j]||!localA[i].IsFinite()||!localB[j].IsFinite())continue;
                double relation=0;int related=0;
                for(int other=0;other<sourceCount;other++)
                {
                    if(other==i||assignment[other]<0||assignment[other]>=targetCount)continue;
                    int paired=assignment[other];
                    if(!admissible[other,paired]||!localA[other].IsFinite()||!localB[paired].IsFinite())continue;
                    double sourceDistance=localA[i].DistanceTo(localA[other]);
                    double targetDistance=localB[j].DistanceTo(localB[paired]);
                    if(!double.IsFinite(sourceDistance)||!double.IsFinite(targetDistance))continue;
                    relation+=Math.Min(2,Math.Abs(sourceDistance-targetDistance));
                    related++;
                }
                if(related>0)costs[i,j]+=.012*relation/related;
            }
            var refined=MinimumCostAssignment(costs);
            if(refined.SequenceEqual(assignment))break;
            assignment=refined;
        }
        for(int i=0;i<assignment.Length;i++)if(assignment[i]>=0&&assignment[i]<targetCount&&admissible[i,assignment[i]])
        {var a=source[i].AsGodotDictionary();result.Add(new Settings {["a"]=a["point"],["b"]=target[assignment[i]].AsGodotDictionary()["point"],["color"]=a["color"]});}
        return result;
    }
}

