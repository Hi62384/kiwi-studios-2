using Godot;
using System;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;

public partial class MorphDeformationOperations : RefCounted
{
    internal const float CorrectionPairSeparationSquared = .00000025f;
    internal const int MaximumCorrectionPairs = 64;
    private static bool Unit(Vector2 point)=>point.IsFinite()&&point.X>=0&&point.X<=1&&point.Y>=0&&point.Y<=1;
    internal static double SegmentParameter(Vector2 point,Vector2 start,Vector2 end)
    {
        double dx=(double)end.X-start.X,dy=(double)end.Y-start.Y;
        double lengthSquared=dx*dx+dy*dy;
        if(lengthSquared<=0||!double.IsFinite(lengthSquared))return 0;
        return Math.Clamp((((double)point.X-start.X)*dx+((double)point.Y-start.Y)*dy)/lengthSquared,0,1);
    }
    private static void Pair(List<Vector2> first,List<Vector2> last,Vector2 p,Vector2 q,float separationSquared){for(int index=0;index<first.Count;index++)if(first[index].DistanceSquaredTo(p)<separationSquared||last[index].DistanceSquaredTo(q)<separationSquared)return;first.Add(p);last.Add(q);}
    public void append_pair(Godot.Collections.Array<Vector2> first,Godot.Collections.Array<Vector2> last,Vector2 p,Vector2 q){if(first.Count!=last.Count||!Unit(p)||!Unit(q)||first.Count>=MaximumCorrectionPairs)return;for(int index=0;index<first.Count;index++)if(first[index].DistanceSquaredTo(p)<CorrectionPairSeparationSquared||last[index].DistanceSquaredTo(q)<CorrectionPairSeparationSquared)return;first.Add(p);last.Add(q);}
    public Settings triangulate(Vector2[] first,Vector2[] last)
    {
        if(first.Length<3||first.Length!=last.Length||Array.Exists(first,p=>!p.IsFinite())||Array.Exists(last,p=>!p.IsFinite()))return new Settings();
        var middle=new Vector2[first.Length];for(int index=0;index<first.Length;index++)middle[index]=first[index].Lerp(last[index],.5f);var best=new Settings();double score=double.PositiveInfinity;
        foreach(var domain in new[]{middle,first,last})
        {
            void Consider(int[] indices)
            {
                if(indices.Length==0||indices.Length>6*first.Length||!CoversDomain(domain,indices))return;
                using var quality=validate(first,last,indices);double distortion=quality["distortion"].AsDouble();
                if(quality["valid"].AsBool()&&distortion<score){best=new Settings {["valid"]=true,["uv_a"]=first,["uv_b"]=last,["indices"]=indices,["distortion"]=distortion};score=distortion;}
            }
            Consider(Geometry2D.TriangulateDelaunay(domain));
            if(best.Count==0)Consider(TriangulateDouble(domain));
        }
        return best;
    }
    private static bool CoversDomain(Vector2[] points,int[] indices)
    {
        if(indices.Length%3!=0)return false;
        var used=new bool[points.Length];var edges=new Dictionary<(int,int),int>();double area=0;
        static double Cross(Vector2 a,Vector2 b,Vector2 c)=>((double)b.X-a.X)*((double)c.Y-a.Y)-((double)b.Y-a.Y)*((double)c.X-a.X);
        bool Edge(int a,int b)
        {
            var key=a<b?(a,b):(b,a);int count=edges.GetValueOrDefault(key)+1;edges[key]=count;return count<=2;
        }
        for(int i=0;i<indices.Length;i+=3)
        {
            int a=indices[i],b=indices[i+1],c=indices[i+2];
            if((uint)a>=(uint)points.Length||(uint)b>=(uint)points.Length||(uint)c>=(uint)points.Length)return false;
            if(a==b||b==c||c==a||!Edge(a,b)||!Edge(b,c)||!Edge(c,a))return false;
            used[a]=used[b]=used[c]=true;area+=Math.Abs(Cross(points[a],points[b],points[c]));
        }
        foreach(bool present in used)if(!present)return false;
        var boundary=new Dictionary<int,List<int>>();
        foreach(var entry in edges)if(entry.Value==1)
        {
            void Add(int a,int b){if(!boundary.TryGetValue(a,out var neighbors))boundary[a]=neighbors=new List<int>();neighbors.Add(b);}
            Add(entry.Key.Item1,entry.Key.Item2);Add(entry.Key.Item2,entry.Key.Item1);
        }
        if(boundary.Count<3)return false;
        foreach(var neighbors in boundary.Values)if(neighbors.Count!=2)return false;
        var visited=new HashSet<int>();var stack=new Stack<int>();
        foreach(int vertex in boundary.Keys){stack.Push(vertex);break;}
        while(stack.Count>0){int vertex=stack.Pop();if(!visited.Add(vertex))continue;foreach(int neighbor in boundary[vertex])stack.Push(neighbor);}
        if(visited.Count!=boundary.Count)return false;
        var order=new List<int>(points.Length);for(int i=0;i<points.Length;i++)order.Add(i);
        order.Sort((a,b)=>points[a].X!=points[b].X?points[a].X.CompareTo(points[b].X):points[a].Y.CompareTo(points[b].Y));
        var hull=new List<int>();
        void Append(int index){while(hull.Count>=2&&Cross(points[hull[^2]],points[hull[^1]],points[index])<=0)hull.RemoveAt(hull.Count-1);hull.Add(index);}
        foreach(int index in order)Append(index);
        int lower=hull.Count;
        for(int i=order.Count-2;i>=0;i--)
        {
            int index=order[i];while(hull.Count>lower&&Cross(points[hull[^2]],points[hull[^1]],points[index])<=0)hull.RemoveAt(hull.Count-1);hull.Add(index);
        }
        if(hull.Count<4)return false;
        double hullArea=0;for(int i=0;i<hull.Count-1;i++)hullArea+=(double)points[hull[i]].X*points[hull[i+1]].Y-(double)points[hull[i]].Y*points[hull[i+1]].X;
        hullArea=Math.Abs(hullArea);
        return double.IsFinite(area)&&double.IsFinite(hullArea)&&hullArea>0&&Math.Abs(area-hullArea)<=hullArea*1e-6;
    }
    // Godot's float triangulator can emit overlapping or degenerate
    // triangles when small details occupy a tiny part of the unit canvas.
    // A bounded double-precision incremental Delaunay fallback retains those
    // points without changing the artwork coordinates.
    private static int[] TriangulateDouble(Vector2[] input)
    {
        if(input.Length<3||input.Length>512)return Array.Empty<int>();
        var points=new (double X,double Y)[input.Length+3];
        double minX=double.PositiveInfinity,minY=double.PositiveInfinity,maxX=double.NegativeInfinity,maxY=double.NegativeInfinity;
        for(int i=0;i<input.Length;i++){points[i]=(input[i].X,input[i].Y);minX=Math.Min(minX,input[i].X);minY=Math.Min(minY,input[i].Y);maxX=Math.Max(maxX,input[i].X);maxY=Math.Max(maxY,input[i].Y);}
        double span=Math.Max(maxX-minX,maxY-minY);if(!double.IsFinite(span)||span<=0)return Array.Empty<int>();
        double cx=(minX+maxX)*.5,cy=(minY+maxY)*.5;
        int n=input.Length;points[n]=(cx-32*span,cy-16*span);points[n+1]=(cx+32*span,cy-16*span);points[n+2]=(cx,cy+32*span);
        static double Cross((double X,double Y) a,(double X,double Y) b,(double X,double Y) c)=>(b.X-a.X)*(c.Y-a.Y)-(b.Y-a.Y)*(c.X-a.X);
        var triangles=new List<(int A,int B,int C)>{(n,n+1,n+2)};
        for(int point=0;point<n;point++)
        {
            var boundary=new Dictionary<(int,int),(int A,int B,int Count)>();
            void Edge(int a,int b){var key=a<b?(a,b):(b,a);if(boundary.TryGetValue(key,out var old))boundary[key]=(old.A,old.B,old.Count+1);else boundary[key]=(a,b,1);}
            var p=points[point];
            for(int i=triangles.Count-1;i>=0;i--)
            {
                var triangle=triangles[i];var a=points[triangle.A];var b=points[triangle.B];var c=points[triangle.C];
                double ax=a.X-p.X,ay=a.Y-p.Y,bx=b.X-p.X,by=b.Y-p.Y,dx=c.X-p.X,dy=c.Y-p.Y;
                double determinant=(ax*ax+ay*ay)*(bx*dy-by*dx)-(bx*bx+by*by)*(ax*dy-ay*dx)+(dx*dx+dy*dy)*(ax*by-ay*bx);
                double orientation=Cross(a,b,c);
                if(orientation==0||determinant*orientation<=0)continue;
                Edge(triangle.A,triangle.B);Edge(triangle.B,triangle.C);Edge(triangle.C,triangle.A);triangles.RemoveAt(i);
            }
            foreach(var edge in boundary.Values)if(edge.Count==1)
            {
                double orientation=Cross(points[edge.A],points[edge.B],p);
                if(orientation>0)triangles.Add((edge.A,edge.B,point));
                else if(orientation<0)triangles.Add((edge.B,edge.A,point));
            }
        }
        var result=new List<int>();
        foreach(var triangle in triangles)if(triangle.A<n&&triangle.B<n&&triangle.C<n){result.Add(triangle.A);result.Add(triangle.B);result.Add(triangle.C);}
        return result.ToArray();
    }
    public Settings validate(Vector2[] first,Vector2[] last,int[] indices)
    {
        if(first.Length!=last.Length||first.Length<3||indices.Length==0||indices.Length%3!=0||
            Array.Exists(first,p=>!p.IsFinite())||Array.Exists(last,p=>!p.IsFinite())||
            Array.Exists(indices,index=>index<0||index>=first.Length))
            return new Settings { ["valid"]=false,["distortion"]=double.PositiveInfinity,["reason"]="Invalid correspondence geometry" };
        double distortion=0;
        Settings Invalid()=>new() {["valid"]=false,["distortion"]=double.PositiveInfinity};
        for(int index=0;index<indices.Length;index+=3)
        {
            int p=indices[index],q=indices[index+1],r=indices[index+2];
            if(p==q||q==r||r==p)return new Settings { ["valid"]=false,["distortion"]=double.PositiveInfinity,["reason"]="Repeated triangle index" };
            var e=first[q]-first[p];var f=first[r]-first[p];
            var de=last[q]-last[p]-e;var df=last[r]-last[p]-f;
            if(!e.IsFinite()||!f.IsFinite()||!de.IsFinite()||!df.IsFinite())return Invalid();
            static double Cross(Vector2 a,Vector2 b)=>(double)a.X*b.Y-(double)a.Y*b.X;
            double c0=Cross(e,f),c1=Cross(de,f)+Cross(e,df),c2=Cross(de,df);
            double end=c0+c1+c2,middle=c0+c1*.5+c2*.25;
            Settings Failure(string reason){var failed=Invalid();failed["reason"]=reason;failed["a"]=new GArray {first[p],first[q],first[r]};failed["b"]=new GArray {last[p],last[q],last[r]};return failed;}
            var edgeB=last[q]-last[p];var edgeC=last[r]-last[p];
            static double Length(Vector2 value)=>Math.Sqrt((double)value.X*value.X+(double)value.Y*value.Y);
            double scale=Math.Max(Length(e)*Length(f),Length(edgeB)*Length(edgeC));
            double tolerance=Math.Max(scale*1e-8,1e-15);
            if(!double.IsFinite(middle)||Math.Abs(middle)<=tolerance)return Failure("middle degenerate");
            double sign=middle>0?1:-1,minimum=Math.Min(c0*sign,end*sign);
            if(c2!=0){double time=-c1/(2*c2);if(time>0&&time<1)minimum=Math.Min(minimum,(c0+c1*time+c2*time*time)*sign);}
            if(!double.IsFinite(minimum)||minimum<=tolerance)return Failure("inverted or collapsed");
            // Subtract logarithms instead of dividing areas first; the ratio
            // can overflow even when each endpoint area is finite.
            double localDistortion=Math.Abs(Math.Log(Math.Abs(end))-Math.Log(Math.Abs(c0)));
            // Area alone misses a long, thin shear whose determinant remains
            // near one. The squared Frobenius norm divided by determinant is
            // the sum of the transform's condition number and its inverse.
            double m00=((double)edgeB.X*f.Y-(double)edgeC.X*e.Y)/c0;
            double m01=(-(double)edgeB.X*f.X+(double)edgeC.X*e.X)/c0;
            double m10=((double)edgeB.Y*f.Y-(double)edgeC.Y*e.Y)/c0;
            double m11=(-(double)edgeB.Y*f.X+(double)edgeC.Y*e.X)/c0;
            double conditionMeasure=(m00*m00+m01*m01+m10*m10+m11*m11)/Math.Abs(end/c0);
            void CheckCondition(double t)
            {
                double a=1+(m00-1)*t,b=m01*t,c=m10*t,d=1+(m11-1)*t;
                double determinant=Math.Abs(a*d-b*c);
                double condition=determinant>0?(a*a+b*b+c*c+d*d)/determinant:double.PositiveInfinity;
                conditionMeasure=Math.Max(conditionMeasure,condition);
            }
            for(int sample=1;sample<4;sample++)
                CheckCondition(sample*.25);
            // For the linear interpolation I+t(M-I), both the squared norm
            // and determinant are quadratic. Their ratio has at most one
            // nonzero stationary point, which may lie between the samples.
            double traceDelta=m00+m11-2;
            double normQuadratic=(m00-1)*(m00-1)+m01*m01+m10*m10+(m11-1)*(m11-1);
            double determinantQuadratic=(m00-1)*(m11-1)-m01*m10;
            double derivativeQuadratic=normQuadratic*traceDelta-2*traceDelta*determinantQuadratic;
            double derivativeLinear=2*(normQuadratic-2*determinantQuadratic);
            if(derivativeQuadratic!=0)
            {
                double stationary=-derivativeLinear/derivativeQuadratic;
                if(double.IsFinite(stationary)&&stationary>0&&stationary<1)CheckCondition(stationary);
            }
            // A valid orientation alone does not make a useful mapping: a
            // single triangle expanding thousands of times can smear a small
            // detail across the artwork. Let the caller choose the stable
            // implicit fallback or guided correspondence for this case.
            if(!double.IsFinite(localDistortion)||localDistortion>Math.Log(1024.0)||
                !double.IsFinite(conditionMeasure)||conditionMeasure>1024.0)
                return Failure("excessive local distortion");
            distortion+=localDistortion;
        }
        return new Settings {["valid"]=true,["distortion"]=distortion/Math.Max(1,indices.Length/3)};
    }
    // Once a safe base cage exists, refine it locally rather than discarding
    // every interior feature when the full automatic landmark set conflicts.
    // Each insertion subdivides one triangle and validates its interpolation.
    private Settings RefineFeatures(Settings mesh,Godot.Collections.Array<Settings> landmarks,float strength,float separation)
    {
        var accepted=new GArray();
        mesh["landmarks"]=accepted;
        if(strength<=0||landmarks.Count==0)return mesh;
        var source=new List<Vector2>(mesh["uv_a"].AsVector2Array());
        var target=new List<Vector2>(mesh["uv_b"].AsVector2Array());
        var indices=new List<int>(mesh["indices"].AsInt32Array());
        var localA=new Vector2[4];var localB=new Vector2[4];
        int[] localIndices={0,1,3,1,2,3,2,0,3};
        foreach(var feature in landmarks)
        {
            if(accepted.Count>=24)break;
            var point=feature["a"].AsVector2();var desired=feature["b"].AsVector2();
            if(!Unit(point)||!Unit(desired)||source.Exists(p=>p.DistanceSquaredTo(point)<separation*separation))continue;
            int triangle=-1;Vector3 weights=Vector3.Zero;
            for(int j=0;j<indices.Count;j+=3)
            {
                var p=source[indices[j]];var q=source[indices[j+1]];var r=source[indices[j+2]];
                double d=(double)(q.X-p.X)*(r.Y-p.Y)-(double)(q.Y-p.Y)*(r.X-p.X);
                if(Math.Abs(d)<1e-15)continue;
                double v=((double)(point.X-p.X)*(r.Y-p.Y)-(double)(point.Y-p.Y)*(r.X-p.X))/d;
                double w=((double)(q.X-p.X)*(point.Y-p.Y)-(double)(q.Y-p.Y)*(point.X-p.X))/d;
                double u=1-v-w;
                if(Math.Min(u,Math.Min(v,w))<=.001)continue;
                triangle=j;weights=new Vector3((float)u,(float)v,(float)w);break;
            }
            if(triangle<0)continue;
            int a=indices[triangle],b=indices[triangle+1],c=indices[triangle+2];
            var baseline=target[a]*weights.X+target[b]*weights.Y+target[c]*weights.Z;
            localA[0]=source[a];localA[1]=source[b];localA[2]=source[c];localA[3]=point;
            localB[0]=target[a];localB[1]=target[b];localB[2]=target[c];
            bool Valid(float amount)
            {
                localB[3]=baseline.Lerp(desired,amount);
                using var check=validate(localA,localB,localIndices);
                return check["valid"].AsBool();
            }
            float influence=strength;
            if(!Valid(influence))
            {
                float low=0,high=influence;
                if(!Valid(0))continue;
                for(int i=0;i<8;i++){float middle=(low+high)*.5f;if(Valid(middle))low=middle;else high=middle;}
                influence=low;
            }
            if(influence<.01f)continue;
            var mapped=baseline.Lerp(desired,influence);
            if(!Unit(mapped)||target.Exists(p=>p.DistanceSquaredTo(mapped)<separation*separation))continue;
            int added=source.Count;source.Add(point);target.Add(mapped);
            indices[triangle]=a;indices[triangle+1]=b;indices[triangle+2]=added;
            indices.Add(b);indices.Add(c);indices.Add(added);
            indices.Add(c);indices.Add(a);indices.Add(added);
            accepted.Add(new Settings {["a"]=point,["b"]=mapped,["color"]=feature["color"],["influence"]=influence});
        }
        if(accepted.Count>0)
        {
            var a=source.ToArray();var b=target.ToArray();var triangles=indices.ToArray();
            using var quality=validate(a,b,triangles);
            if(quality["valid"].AsBool())
            {mesh["uv_a"]=a;mesh["uv_b"]=b;mesh["indices"]=triangles;mesh["distortion"]=quality["distortion"];}
            else accepted.Clear();
        }
        return mesh;
    }
    public Settings prepare(Settings first,Settings last,Vector2[] pinsA,Vector2[] pinsB,Settings settings)
    {
        if(pinsA.Length!=pinsB.Length||pinsA.Length>MaximumCorrectionPairs||Array.Exists(pinsA,p=>!Unit(p))||Array.Exists(pinsB,p=>!Unit(p)))
            return new Settings { ["valid"]=false,["reason"]=$"Guide points must be paired, within the artwork bounds, and limited to {MaximumCorrectionPairs} pairs." };
        for(int i=0;i<pinsA.Length;i++)for(int j=0;j<i;j++)
        {
            bool sameA=pinsA[i].DistanceSquaredTo(pinsA[j])<CorrectionPairSeparationSquared;
            bool sameB=pinsB[i].DistanceSquaredTo(pinsB[j])<CorrectionPairSeparationSquared;
            if(sameA||sameB)return new Settings { ["valid"]=false,["reason"]="Correction anchors are too close on one drawing; move or delete one pair." };
        }
        using var analysis=new MorphAnalysisOperations();string Text(string key,string fallback)=>settings.TryGetValue(key,out var value)?value.AsString():fallback;
        // A denser contour mesh keeps small notches and closely spaced landmarks
        // from disappearing in High quality mode. Keep Fast mode bounded for
        // interactive preview and avoid tying sample density to source pixels,
        // which could make a single large artwork stall correspondence setup.
        // Keep correspondence sensitive to smaller contour details in High
        // mode. This only increases the bounded contour sample set; image
        // analysis resolution and the fast interactive path remain unchanged.
        int contourSamples=Text("quality","Fast")=="High"?160:64;
        var matched=analysis.match(first,last,contourSamples,Text("alignment","Bounds"));var sampledA=matched["a"].AsVector2Array();var sampledB=matched["b"].AsVector2Array();var landmarks=analysis.landmarks_aligned(first,last,sampledA,sampledB);float strength=settings.TryGetValue("preservation",out var preservation)?preservation.AsSingle():.8f;if(!float.IsFinite(strength))strength=.8f;strength=Math.Clamp(strength,0,1);if(Text("strategy","")=="Shape Morph")strength*=.25f;else if(Text("strategy","")=="Guided Morph"&&pinsA.Length>0)strength*=.5f;var boundsA=first["bounds"].AsRect2();var boundsB=last["bounds"].AsRect2();
        float featureScale=Math.Min(Math.Max(boundsA.Size.X,boundsA.Size.Y),Math.Max(boundsB.Size.X,boundsB.Size.Y));
        float separation=Math.Clamp(featureScale*.001f,1e-9f,.0005f);
        float separationSquared=separation*separation;
        void AddPair(List<Vector2> source,List<Vector2> target,Vector2 a,Vector2 b)=>Pair(source,target,a,b,separationSquared);
        bool highQuality=Text("quality","Fast")=="High";
        // Preserve sharp details without making triangulation scale with every
        // point in a noisy bitmap outline. Rank corners by their turning angle
        // and local size, then map only the strongest candidates to the paired
        // resampled contour. A lower minimum in High mode retains small notches.
        void AddCorners(List<Vector2> source,List<Vector2> target,int side)
        {
            var outline=(side==0?first:last)["contour"].AsVector2Array();
            var sampled=side==0?sampledA:sampledB;
            var paired=side==0?sampledB:sampledA;
            if(outline.Length<3||sampled.Length<2||paired.Length!=sampled.Length)return;
            int limit=highQuality?80:32;
            float minimumSegment=(highQuality?.002f:.006f)*Math.Max(1e-9f,side==0?Math.Max(boundsA.Size.X,boundsA.Size.Y):Math.Max(boundsB.Size.X,boundsB.Size.Y));
            var candidates=new PriorityQueue<int,float>();
            for(int index=0;index<outline.Length;index++)
            {
                var p=outline[index];var previous=outline[(index+outline.Length-1)%outline.Length];var next=outline[(index+1)%outline.Length];
                var before=p-previous;var after=next-p;
                float length=Math.Min(before.Length(),after.Length());
                if(!p.IsFinite()||!float.IsFinite(length)||length<minimumSegment)continue;
                float dot=before.Normalized().Dot(after.Normalized());
                if(!float.IsFinite(dot)||dot>.6f)continue;
                float score=length*(1-Mathf.Clamp(dot,-1,1));
                if(candidates.Count<limit)candidates.Enqueue(index,score);
                else if(candidates.TryPeek(out _,out float weakest)&&score>weakest){candidates.Dequeue();candidates.Enqueue(index,score);}
            }
            var ordered=new List<(int Index,float Score)>();
            while(candidates.TryDequeue(out int index,out float score))ordered.Add((index,score));
            ordered.Sort((a,b)=>b.Score.CompareTo(a.Score));
            foreach(var candidate in ordered)
            {
                var p=outline[candidate.Index];float best=float.PositiveInfinity;var q=Vector2.Zero;
                for(int j=0;j<sampled.Length;j++)
                {
                    int after=(j+1)%sampled.Length;
                    float time=(float)SegmentParameter(p,sampled[j],sampled[after]);
                    var near=sampled[j].Lerp(sampled[after],time);
                    float gap=p.DistanceSquaredTo(near);
                    if(gap>=best)continue;
                    best=gap;
                    q=paired[j].Lerp(paired[after],time);
                }
                if(side==0)AddPair(source,target,p,q);else AddPair(source,target,q,p);
            }
        }
        // Prefer all detail, then omit automatic interior landmarks, then
        // omit optional corners. Authored guide pairs are kept in every pass.
        // Extra detail can otherwise force an implicit fallback even when the
        // sampled contours alone admit a stable deformation mesh.
        // Pixelated or nearly straight contour runs can produce skinny
        // triangles that invert even when the overall shapes are compatible.
        // Retry with fewer points before falling back to implicit topology.
        int[] resolutions=contourSamples>32?new[]{contourSamples,32,16}:
            contourSamples>16?new[]{contourSamples,16}:new[]{contourSamples};
        foreach(int resolution in resolutions)
        {
            if(resolution!=contourSamples)
            {
                matched=analysis.match(first,last,resolution,Text("alignment","Bounds"));
                sampledA=matched["a"].AsVector2Array();sampledB=matched["b"].AsVector2Array();
                landmarks=analysis.landmarks_aligned(first,last,sampledA,sampledB);
            }
            for(int attempt=0;attempt<3;attempt++)
            {
                var source=new List<Vector2>();var target=new List<Vector2>();
                for(int index=0;index<pinsA.Length;index++)AddPair(source,target,pinsA[index],pinsB[index]);
                for(int index=0;index<sampledA.Length;index++)AddPair(source,target,sampledA[index],sampledB[index]);
                if(attempt<2){AddCorners(source,target,0);AddCorners(source,target,1);}
                if(attempt==0)foreach(var feature in landmarks){var point=feature["a"].AsVector2();var normalized=(point-boundsA.Position)/boundsA.Size.Max(Vector2.One*1e-12f);var basis=boundsB.Position+normalized*boundsB.Size;AddPair(source,target,point,basis.Lerp(feature["b"].AsVector2(),strength));}
                foreach(var point in new[]{Vector2.Zero,Vector2.Right,Vector2.One,Vector2.Down})AddPair(source,target,point,point);
                var result=triangulate(source.ToArray(),target.ToArray());
                if(result.Count>0){result["method"]=pinsA.Length>0?"Guided mesh":"Contour + feature mesh";if(attempt==0)result["landmarks"]=Variant.From(landmarks);else RefineFeatures(result,landmarks,strength,separation);result["contour_a"]=sampledA;result["contour_b"]=sampledB;return result;}
            }
        }
        return new Settings {["valid"]=false,["reason"]="Correspondence would invert, collapse, or severely distort triangles; using stable implicit topology."};
    }
}
