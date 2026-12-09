using Godot;
using System;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;

public partial class TransformationMorphOperations : RefCounted
{
    // Morph analysis stays below artwork resolution for interactive use. Keep
    // enough samples to retain small disconnected details, while High quality
    // uses a finer implicit mesh where extra vertices improve feature motion.
    internal const int StandardAnalysisLimit = 256;
    internal const int HighAnalysisLimit = 320;
    private static int ImplicitTopologyGridSize(int analysisLimit, bool highQuality) => highQuality
        ? Math.Clamp((int)Math.Round(analysisLimit * .5), 128, 160)
        : Math.Clamp((int)Math.Round(analysisLimit * .375), 96, 120);
    public double axis_map(double value,double loA,double hiA,double loB,double hiB)
    {
        if(!double.IsFinite(value)||!double.IsFinite(loA)||!double.IsFinite(hiA)||
            !double.IsFinite(loB)||!double.IsFinite(hiB)||loA<-.000001||hiA>1.000001||loA>hiA||loB<-.000001||hiB>1.000001||loB>hiB)
            return value;
        loA=Math.Clamp(loA,0,1);hiA=Math.Clamp(hiA,0,1);
        loB=Math.Clamp(loB,0,1);hiB=Math.Clamp(hiB,0,1);
        // Map each interval by its actual length. A fixed minimum denominator
        // compresses small artwork and makes topology morphs miss their target.
        if(value<loA)return loA>0?value/loA*loB:0;
        if(value>hiA)return hiA<1?hiB+(value-hiA)/(1-hiA)*(1-hiB):1;
        return hiA>loA?loB+(hiB-loB)*(value-loA)/(hiA-loA):loB;
    }
    public Vector2 mapped(Vector2 point,Vector2[] first,Vector2[] last)
    {
        if(!point.IsFinite())return point;
        double nearest=double.PositiveInfinity;
        for(int index=0;index<Math.Min(first.Length,last.Length);index++)
        {
            if(!first[index].IsFinite()||!last[index].IsFinite())continue;
            double dx=(double)point.X-first[index].X,dy=(double)point.Y-first[index].Y;
            double gap=dx*dx+dy*dy;
            if(!double.IsFinite(gap))continue;
            if(gap==0)return last[index];
            nearest=Math.Min(nearest,gap);
        }
        if(!double.IsFinite(nearest))return point;
        double sumX=0,sumY=0,total=0;
        for(int index=0;index<Math.Min(first.Length,last.Length);index++)
        {
            if(!first[index].IsFinite()||!last[index].IsFinite())continue;
            double dx=(double)point.X-first[index].X,dy=(double)point.Y-first[index].Y;
            double gap=dx*dx+dy*dy;
            if(!double.IsFinite(gap)||gap<=0)continue;
            // Normalize inverse-distance weights by the nearest guide. This
            // avoids both an arbitrary snapping radius and overflow for tiny
            // drawings, while preserving the same relative interpolation.
            double ratio=nearest/gap,weight=ratio*ratio;
            sumX+=(last[index].X-first[index].X)*weight;
            sumY+=(last[index].Y-first[index].Y)*weight;
            total+=weight;
        }
        if(total<=0)return point;
        var result=new Vector2((float)(point.X+sumX/total),(float)(point.Y+sumY/total));
        return result.IsFinite()?result:point;
    }
    public Settings identity()=>new() {["valid"]=false,["empty_a"]=false,["empty_b"]=false,["reason"]="Crossfade",["uv_a"]=new[]{Vector2.Zero,Vector2.Right,Vector2.One,Vector2.Down},["uv_b"]=new[]{Vector2.Zero,Vector2.Right,Vector2.One,Vector2.Down},["indices"]=new[]{0,1,2,0,2,3}};
    private static (Vector2[] First,Vector2[] Last,int AutomaticCount,int RegionCount) TopologyGuides(
        MorphAnalysisOperations analysis,Settings first,Settings last,Settings settings,
        Vector2[] manualA,Vector2[] manualB,Rect2 boundsA,Rect2 boundsB,bool alignBounds)
    {
        var from=new List<Vector2>(manualA);var to=new List<Vector2>(manualB);
        string strategy=settings.TryGetValue("strategy",out var rawStrategy)?rawStrategy.AsString():"Auto Morph";
        float strength=settings.TryGetValue("preservation",out var rawStrength)?rawStrength.AsSingle():.8f;
        if(strategy!="Auto Morph"||!float.IsFinite(strength)||strength<=0)return(from.ToArray(),to.ToArray(),0,0);
        strength=Math.Clamp(strength,0,1);
        using var mapper=new TransformationMorphOperations();
        Vector2 Baseline(Vector2 p)=>alignBounds?new Vector2(
            (float)mapper.axis_map(p.X,boundsA.Position.X,boundsA.End.X,boundsB.Position.X,boundsB.End.X),
            (float)mapper.axis_map(p.Y,boundsA.Position.Y,boundsA.End.Y,boundsB.Position.Y,boundsB.End.Y)):p;
        int automatic=0,regionCount=0;
        bool AddGuide(Vector2 a,Vector2 b,float separation)
        {
            if(automatic>=24||from.Count>=MorphDeformationOperations.MaximumCorrectionPairs||
                !a.IsFinite()||!b.IsFinite()||a.X<0||a.X>1||a.Y<0||a.Y>1||b.X<0||b.X>1||b.Y<0||b.Y>1)return false;
            for(int i=0;i<from.Count;i++)
                if(from[i].DistanceSquaredTo(a)<separation||to[i].DistanceSquaredTo(b)<separation)return false;
            from.Add(a);to.Add(b);automatic++;return true;
        }
        // A single largest contour is not a reliable coordinate frame for
        // multiple islands: its identity can change between states. Match
        // each occupied region globally before considering color landmarks.
        int countA=first.GetValueOrDefault("regions",0).AsInt32();
        int countB=last.GetValueOrDefault("regions",0).AsInt32();
        void MatchRegions(string key,int sourceCount,int targetCount)
        {
            if(sourceCount<=0||targetCount<=0||sourceCount>MorphAnalysisOperations.MaximumTopologyRegions||
                targetCount>MorphAnalysisOperations.MaximumTopologyRegions||
                !first.TryGetValue(key,out var rawA)||!last.TryGetValue(key,out var rawB))return;
            using var regionsA=rawA.AsGodotArray();using var regionsB=rawB.AsGodotArray();
            if(regionsA.Count!=sourceCount||regionsB.Count!=targetCount)return;
            var centersA=new Vector2[sourceCount];var centersB=new Vector2[targetCount];
            var boxesA=new Rect2[sourceCount];var boxesB=new Rect2[targetCount];
            var areasA=new double[sourceCount];var areasB=new double[targetCount];
            void Read(GArray regions,Vector2[] centers,Rect2[] boxes,double[] areas,Rect2 bounds)
            {
                for(int i=0;i<centers.Length;i++)
                {
                    using var item=regions[i].AsGodotDictionary();
                    centers[i]=item["center"].AsVector2();boxes[i]=item["bounds"].AsRect2();
                    areas[i]=item["area"].AsDouble()/Math.Max(1e-12,(double)bounds.Size.X*bounds.Size.Y);
                }
            }
            Read(regionsA,centersA,boxesA,areasA,boundsA);Read(regionsB,centersB,boxesB,areasB,boundsB);
            // One dummy column per source permits an unmatched island or hole.
            // A count change must not force a newly split lobe to steal a
            // persistent region's correspondence.
            bool changed=sourceCount!=targetCount;
            double unmatched=changed?.065:.25;
            var costs=new double[sourceCount,targetCount+sourceCount];
            for(int i=0;i<sourceCount;i++)
            {
                for(int j=0;j<targetCount;j++)
                {
                    double areaDifference=Math.Abs(Math.Log(Math.Max(1e-12,areasA[i]))-Math.Log(Math.Max(1e-12,areasB[j])));
                    costs[i,j]=Baseline(centersA[i]).DistanceSquaredTo(centersB[j])+.025*Math.Min(areaDifference,4);
                    if(changed&&areaDifference>Math.Log(2.5))costs[i,j]+=unmatched;
                }
                for(int j=targetCount;j<costs.GetLength(1);j++)costs[i,j]=unmatched;
            }
            var assignment=MorphAnalysisOperations.MinimumCostAssignment(costs);
            for(int i=0;i<assignment.Length;i++)
            {
                int j=assignment[i];
                if(j<0||j>=targetCount||costs[i,j]>=unmatched)continue;
                if(AddGuide(centersA[i],centersB[j],.000025f))regionCount++;
            }
            Vector2[] directions={Vector2.Left,Vector2.Right,Vector2.Up,Vector2.Down};
            foreach(var direction in directions)
                for(int i=0;i<assignment.Length&&automatic<24;i++)
                {
                    int j=assignment[i];
                    if(j<0||j>=targetCount||costs[i,j]>=unmatched)continue;
                    var p=boxesA[i].GetCenter()+direction*boxesA[i].Size*.5f;
                    var q=boxesB[j].GetCenter()+direction*boxesB[j].Size*.5f;
                    if(AddGuide(p,q,.000025f))regionCount++;
                }
        }
        // In a pure one-to-many split (or the reverse) leave the competing
        // lobes to the implicit distance field instead of forcing one match.
        // Other count changes may still have independently moving islands.
        if(countA>1&&countB>1)MatchRegions("region_data",countA,countB);
        int holesA=first.GetValueOrDefault("holes",0).AsInt32();
        int holesB=last.GetValueOrDefault("holes",0).AsInt32();
        if(holesA>0&&holesB>0)
        {
            // Keep the outer silhouette anchored to its bounds while moving
            // enclosed transparent regions; otherwise a hole can pull the
            // entire visible drawing along with it.
            if(countA==1&&countB==1&&alignBounds)
            {
                foreach(var direction in new[]{Vector2.Left,Vector2.Right,Vector2.Up,Vector2.Down})
                {
                    var p=boundsA.GetCenter()+direction*boundsA.Size*.5f;
                    AddGuide(p,Baseline(p),.000025f);
                }
            }
            MatchRegions("hole_data",holesA,holesB);
        }
        Godot.Collections.Array<Settings>? orientedMatches=null;
        if(countA==1&&countB==1&&first.GetValueOrDefault("valid",false).AsBool()&&last.GetValueOrDefault("valid",false).AsBool())
        {
            // A reliable largest-contour match gives the interior matcher a
            // rotation estimate even when holes or disconnected regions send
            // the shape through the implicit topology path. If the contours
            // differ too much, keep the conservative unaligned comparison.
            try
            {
                using var contour=analysis.match(first,last,64,"Bounds");
                double cost=contour.GetValueOrDefault("cost",double.PositiveInfinity).AsDouble();
                if(double.IsFinite(cost)&&cost<.05)
                    orientedMatches=analysis.landmarks_aligned(first,last,contour["a"].AsVector2Array(),contour["b"].AsVector2Array());
            }
            catch(ArgumentException){ }
        }
        var matches=orientedMatches??analysis.landmarks(first,last);
        foreach(var match in matches)
        {
            if(automatic>=24||from.Count>=MorphDeformationOperations.MaximumCorrectionPairs)break;
            Vector2 a=match["a"].AsVector2(),b=match["b"].AsVector2();
            if(!a.IsFinite()||!b.IsFinite()||a.X<0||a.X>1||a.Y<0||a.Y>1||b.X<0||b.X>1||b.Y<0||b.Y>1)continue;
            // Authored and region guides take priority over nearby palette
            // features; preserve appearance only where the mapping can agree.
            AddGuide(a,Baseline(a).Lerp(b,strength),.0025f);
        }
        return(from.ToArray(),to.ToArray(),automatic,regionCount);
    }
    // Evaluate the current triangular grid at a normalized guide point. A
    // second pass must correct the *already manually warped* mapping rather
    // than adding the entire original displacement again.
    private static Vector2 SampleGrid(Vector2 point,Vector2[] mapped,int grid)
    {
        float x=Math.Clamp(point.X*grid,0,grid),y=Math.Clamp(point.Y*grid,0,grid);
        int ix=Math.Min((int)x,grid-1),iy=Math.Min((int)y,grid-1);
        float u=x-ix,v=y-iy;
        int i=iy*(grid+1)+ix;
        var a=mapped[i];var b=mapped[i+1];var c=mapped[i+grid+2];var d=mapped[i+grid+1];
        return u>=v?a*(1-u)+b*(u-v)+c*v:a*(1-v)+c*u+d*(v-u);
    }

    private static float ApplyGuidedTopology(List<Vector2> first,List<Vector2> last,List<int> indices,
        Vector2[] pinsA,Vector2[] pinsB,int grid,double radius,Vector2[]? protectedPins=null)
    {
        using var validator=new MorphDeformationOperations();
        var original=last.ToArray();
        var basePoints=first.ToArray();
        var triangles=indices.ToArray();
        using(var quality=validator.validate(basePoints,original,triangles))
        {
            // Bounds touching a canvas edge can collapse an outside interval.
            // Start from a safe grid and still attempt the actual guides.
            if(!quality.GetValueOrDefault("valid",false).AsBool())
            {
                for(int i=0;i<last.Count;i++)last[i]=original[i]=first[i];
            }
        }
        if(pinsA.Length!=pinsB.Length||Array.Exists(pinsA,p=>!p.IsFinite())||Array.Exists(pinsB,p=>!p.IsFinite()))
            return 0;
        if(pinsA.Length==0)return 1;
        var residuals=new Vector2[pinsA.Length];
        for(int i=0;i<pinsA.Length;i++)residuals[i]=pinsB[i]-SampleGrid(pinsA[i],original,grid);
        var candidate=(Vector2[])original.Clone();
        double identityWeight=1/Math.Pow(radius,4);
        for(int i=0;i<candidate.Length;i++)
        {
            var correction=Vector2.Zero;double total=0;
            for(int j=0;j<pinsA.Length;j++)
            {
                double distance=first[i].DistanceSquaredTo(pinsA[j]);
                double weight=1/Math.Max(1e-8,distance*distance);
                correction+=residuals[j]*(float)weight;total+=weight;
            }
            float edge=Math.Min(Math.Min(first[i].X,1-first[i].X),Math.Min(first[i].Y,1-first[i].Y));
            float fade=Mathf.SmoothStep(0,.12f,Math.Max(0,edge));
            if(protectedPins is { Length: > 0 })
            {
                float nearest=float.PositiveInfinity;
                foreach(var pin in protectedPins)nearest=Math.Min(nearest,first[i].DistanceSquaredTo(pin));
                fade*=Mathf.SmoothStep(0,Math.Max(.01f,(float)radius*.25f),Mathf.Sqrt(nearest));
            }
            if(total>0)candidate[i]=(candidate[i]+correction/(float)(total+identityWeight)*fade).Clamp(Vector2.Zero,Vector2.One);
        }
        var trial=new Vector2[candidate.Length];
        bool Valid(float amount)
        {
            for(int i=0;i<trial.Length;i++)trial[i]=original[i].Lerp(candidate[i],amount);
            using var quality=validator.validate(basePoints,trial,triangles);
            return quality.GetValueOrDefault("valid",false).AsBool();
        }
        float influence=1;
        if(!Valid(1))
        {
            float low=0,high=1;
            for(int attempt=0;attempt<8;attempt++)
            {
                float middle=(low+high)*.5f;
                if(Valid(middle))low=middle;else high=middle;
            }
            influence=low;
        }
        for(int i=0;i<candidate.Length;i++)last[i]=original[i].Lerp(candidate[i],influence);
        return influence;
    }
    public Image bounded(Image image,int limit)
        => bounded(image, limit, out _);

    internal Image bounded(Image image,int limit,out Vector2[] sampleCoordinates)
    {
        if (image == null || image.IsEmpty() || limit < 1 || limit>2048) throw new ArgumentException("Morph analysis needs a nonempty image and a size limit between 1 and 2048.");
        int sourceWidth = image.GetWidth(), sourceHeight = image.GetHeight();
        if((long)sourceWidth*sourceHeight*4>int.MaxValue)throw new ArgumentException("Source image is too large for morph analysis.");
        if (Math.Max(sourceWidth, sourceHeight) <= limit)
        {
            sampleCoordinates = new Vector2[checked(sourceWidth * sourceHeight)];
            for (int y = 0; y < sourceHeight; y++)
                for (int x = 0; x < sourceWidth; x++)
                    sampleCoordinates[y * sourceWidth + x] = new Vector2((x + .5f) / sourceWidth, (y + .5f) / sourceHeight);
            return image;
        }
        double scale = (double)limit / Math.Max(sourceWidth, sourceHeight);
        int width = Math.Max(1, (int)Math.Round(sourceWidth * scale, MidpointRounding.AwayFromZero));
        int height = Math.Max(1, (int)Math.Round(sourceHeight * scale, MidpointRounding.AwayFromZero));
        sampleCoordinates = new Vector2[checked(width * height)];
        byte[] source;
        if (image.GetFormat() == Image.Format.Rgba8) source = image.GetData();
        else
        {
            using var converted = (Image)image.Duplicate();
            converted.Convert(Image.Format.Rgba8);
            source = converted.GetData();
        }
        if(source.LongLength<(long)sourceWidth*sourceHeight*4)
            throw new ArgumentException("Morph source image has incomplete pixel data.");
        var output = new byte[checked(width * height * 4)];
        // Bilinear resizing can erase a one-pixel opaque stroke when it lands
        // between analysis samples. Keep the maximum alpha in each footprint
        // so small islands remain visible to topology analysis, while averaging
        // covered RGB samples for stable multicolor/texture feature matching.
        // The strongest-alpha source coordinate still anchors details back to
        // the original full-resolution artwork during rendering.
        for (int y = 0; y < height; y++)
        {
            int y0 = Math.Clamp((int)((long)y * sourceHeight / height), 0, sourceHeight - 1);
            // Partition source pixels instead of sharing the boundary pixel
            // between neighboring bins. Overlapping max-alpha footprints can
            // close a narrow hole or join two independently moving islands.
            int y1 = Math.Clamp((int)((long)(y + 1) * sourceHeight / height), y0 + 1, sourceHeight);
            for (int x = 0; x < width; x++)
            {
                int x0 = Math.Clamp((int)((long)x * sourceWidth / width), 0, sourceWidth - 1);
                int x1 = Math.Clamp((int)((long)(x + 1) * sourceWidth / width), x0 + 1, sourceWidth);
                int best = -1;
                double centerX=((double)x+.5)*sourceWidth/width-.5,centerY=((double)y+.5)*sourceHeight/height-.5;
                double bestCenterDistance=double.PositiveInfinity;
                double weight = 0, red = 0, green = 0, blue = 0;
                for (int sy = y0; sy < y1; sy++)
                    for (int sx = x0; sx < x1; sx++)
                    {
                        int candidate = (sy * sourceWidth + sx) * 4;
                        double dx=sx-centerX,dy=sy-centerY,centerDistance=dx*dx+dy*dy;
                        if (best < 0 || source[candidate + 3] > source[best + 3] ||
                            source[candidate + 3] == source[best + 3] && centerDistance < bestCenterDistance)
                        {best=candidate;bestCenterDistance=centerDistance;}
                        double alpha=source[candidate+3];
                        if(alpha<=0)continue;
                        weight+=alpha;
                        red+=source[candidate]*alpha;green+=source[candidate+1]*alpha;blue+=source[candidate+2]*alpha;
                    }
                int target = (y * width + x) * 4;
                output[target] = (byte)Math.Clamp((int)Math.Round(weight>0?red/weight:source[best]),0,255);
                output[target+1] = (byte)Math.Clamp((int)Math.Round(weight>0?green/weight:source[best+1]),0,255);
                output[target+2] = (byte)Math.Clamp((int)Math.Round(weight>0?blue/weight:source[best+2]),0,255);
                output[target+3] = source[best+3];
                int sourcePixel = best / 4;
                sampleCoordinates[y * width + x] = new Vector2(
                    (sourcePixel % sourceWidth + .5f) / sourceWidth,
                    (sourcePixel / sourceWidth + .5f) / sourceHeight);
            }
        }
        return Image.CreateFromData(width, height, false, Image.Format.Rgba8, output);
    }
    public Settings silhouette(Image image){using var analysis=new MorphAnalysisOperations();return analysis.analyze(image);}
    internal static bool ValidField(Variant value)
    {
        if(value.VariantType!=Variant.Type.Object||!GodotObject.IsInstanceValid(value.AsGodotObject()))return false;
        Vector2I size=value.AsGodotObject() switch
        {
            Image image when !image.IsEmpty() => image.GetSize(),
            Texture2D texture => new Vector2I(texture.GetWidth(),texture.GetHeight()),
            _ => Vector2I.Zero
        };
        return size.X>0&&size.Y>0&&(long)size.X*size.Y<=4_194_304;
    }
    public Settings prepare(Image? imageA,Image? imageB,Vector2[] pinsA,Vector2[] pinsB,Settings settings,Settings basis)
    {
        if(pinsA.Length!=pinsB.Length||pinsA.Length>MorphDeformationOperations.MaximumCorrectionPairs)
        {
            var invalid=identity();invalid["reason"]=$"Invalid correction pair count; use at most {MorphDeformationOperations.MaximumCorrectionPairs} pairs.";return invalid;
        }
        foreach(var points in new[]{pinsA,pinsB})foreach(var point in points)
            if(!point.IsFinite()||point.X<0||point.Y<0||point.X>1||point.Y>1)
            {var invalid=identity();invalid["reason"]="Invalid correspondence coordinate.";return invalid;}
        for(int i=0;i<pinsA.Length;i++)for(int j=0;j<i;j++)
            if(pinsA[i].DistanceSquaredTo(pinsA[j])<MorphDeformationOperations.CorrectionPairSeparationSquared||
                pinsB[i].DistanceSquaredTo(pinsB[j])<MorphDeformationOperations.CorrectionPairSeparationSquared)
            {var invalid=identity();invalid["reason"]="Conflicting correction pairs: crossfade fallback. Remove duplicate markers.";return invalid;}
        if(basis.Count>0&&(!basis.ContainsKey("analysis_a")||!basis.ContainsKey("analysis_b")||!basis.ContainsKey("field_a")||!basis.ContainsKey("field_b")))
        {var invalid=identity();invalid["reason"]="Incomplete cached morph data: crossfade fallback.";return invalid;}
        if(basis.Count>0&&(basis["analysis_a"].VariantType!=Variant.Type.Dictionary||basis["analysis_b"].VariantType!=Variant.Type.Dictionary))
        {var invalid=identity();invalid["reason"]="Invalid cached morph analysis: crossfade fallback.";return invalid;}
        if(basis.Count>0&&(!ValidField(basis["field_a"])||!ValidField(basis["field_b"])))
        {var invalid=identity();invalid["reason"]="Missing cached morph fields: crossfade fallback.";return invalid;}
        var result=identity();if(basis.Count==0&&(imageA==null||imageB==null||imageA.IsEmpty()||imageB.IsEmpty())){result["reason"]="Missing source artwork: crossfade fallback.";return result;}int limit=settings.TryGetValue("quality",out var quality)&&quality.AsString()=="High"?HighAnalysisLimit:StandardAnalysisLimit;Vector2[] samplesA=Array.Empty<Vector2>(),samplesB=Array.Empty<Vector2>();Image? aImage=null,bImage=null;
        if(basis.Count==0)
        {
            bool suppliedA=settings.TryGetValue("sample_coordinates_a",out var coordinatesA)&&coordinatesA.VariantType==Variant.Type.PackedVector2Array;
            bool suppliedB=settings.TryGetValue("sample_coordinates_b",out var coordinatesB)&&coordinatesB.VariantType==Variant.Type.PackedVector2Array;
            if((settings.ContainsKey("sample_coordinates_a")&&!suppliedA)||(settings.ContainsKey("sample_coordinates_b")&&!suppliedB))
            {result["reason"]="Invalid source-pixel map type: crossfade fallback.";return result;}
            if(suppliedA!=suppliedB)
            {result["reason"]="Incomplete source-pixel maps: crossfade fallback.";return result;}
            if(suppliedA&&suppliedB)
            {
                aImage=imageA;bImage=imageB;samplesA=coordinatesA.AsVector2Array();samplesB=coordinatesB.AsVector2Array();
                bool ValidMap(Vector2[] samples,Image image)
                {
                    if(samples.Length!=(long)image.GetWidth()*image.GetHeight())return false;
                    foreach(var point in samples)if(!point.IsFinite()||point.X<0||point.Y<0||point.X>1||point.Y>1)return false;
                    return true;
                }
                if(!ValidMap(samplesA,aImage!)||!ValidMap(samplesB,bImage!))
                {result["reason"]="Invalid source-pixel map: crossfade fallback.";return result;}
            }
            else
            {
                aImage=bounded(imageA!,limit,out samplesA);
                try{bImage=bounded(imageB!,limit,out samplesB);}
                catch{if(aImage!=imageA)aImage.Dispose();throw;}
            }
        }
        try {ulong started=Time.GetTicksUsec();using var analysis=new MorphAnalysisOperations();var a=basis.Count>0?basis["analysis_a"].AsGodotDictionary():analysis.analyze(aImage!);var b=basis.Count>0?basis["analysis_b"].AsGodotDictionary():analysis.analyze(bImage!);if(basis.Count==0){a["sample_coordinates"]=samplesA;b["sample_coordinates"]=samplesB;}bool emptyA=a["empty"].AsBool(),emptyB=b["empty"].AsBool();result["empty_a"]=emptyA;result["empty_b"]=emptyB;result["method"]="Growth";result["topology"]=false;result["bounds_a"]=a.TryGetValue("bounds",out var boundsA)?boundsA:Variant.From(new Rect2(Vector2.Zero,Vector2.One));result["bounds_b"]=b.TryGetValue("bounds",out var boundsB)?boundsB:Variant.From(new Rect2(Vector2.Zero,Vector2.One));
            if(!emptyA&&!emptyB){bool validA=a["valid"].AsBool(),validB=b["valid"].AsBool();if(a["regions"].AsInt32()==1&&b["regions"].AsInt32()==1&&a["holes"].AsInt32()==0&&b["holes"].AsInt32()==0&&validA&&validB){using var deformation=new MorphDeformationOperations();var mesh=deformation.prepare(a,b,pinsA,pinsB,settings);if(mesh["valid"].AsBool())result.Merge(mesh,true);else result["reason"]=mesh["reason"];}
                if(!result["valid"].AsBool()){result["topology"]=true;result["method"]="Implicit topology";result["valid"]=true;if(result["reason"].AsString()=="Crossfade")result["reason"]="Signed-distance topology: splitting, merging or holes.";string alignment=settings.TryGetValue("alignment",out var value)?value.AsString():"Bounds";bool alignBounds=alignment=="Bounds"&&validA&&validB;var first=a["bounds"].AsRect2();var last=b["bounds"].AsRect2();var guides=TopologyGuides(analysis,a,b,settings,pinsA,pinsB,first,last,alignBounds);if(alignBounds||guides.First.Length>0){bool highQuality=settings.TryGetValue("quality",out var qualityValue)&&qualityValue.AsString()=="High";int grid=ImplicitTopologyGridSize(limit,highQuality);var uvA=new List<Vector2>((grid+1)*(grid+1));var uvB=new List<Vector2>((grid+1)*(grid+1));var indices=new List<int>(grid*grid*6);for(int y=0;y<=grid;y++)for(int x=0;x<=grid;x++){var uv=new Vector2(x,y)/grid;uvA.Add(uv);uvB.Add(alignBounds?new Vector2((float)axis_map(uv.X,first.Position.X,first.End.X,last.Position.X,last.End.X),(float)axis_map(uv.Y,first.Position.Y,first.End.Y,last.Position.Y,last.End.Y)):uv);}for(int y=0;y<grid;y++)for(int x=0;x<grid;x++){int index=y*(grid+1)+x;indices.Add(index);indices.Add(index+1);indices.Add(index+grid+2);indices.Add(index);indices.Add(index+grid+2);indices.Add(index+grid+1);}double guideRadius=settings.TryGetValue("guide_radius",out var radiusValue)?radiusValue.AsDouble():.25;if(!double.IsFinite(guideRadius))guideRadius=.25;guideRadius=Math.Clamp(guideRadius,.05,1);float guideInfluence=1,automaticInfluence=1;
                    if(pinsA.Length>0||guides.AutomaticCount==0)
                        guideInfluence=ApplyGuidedTopology(uvA,uvB,indices,pinsA,pinsB,grid,guideRadius);
                    if(guides.AutomaticCount>0)
                    {
                        var autoA=guides.First[pinsA.Length..];var autoB=guides.Last[pinsB.Length..];
                        automaticInfluence=ApplyGuidedTopology(uvA,uvB,indices,autoA,autoB,grid,guideRadius,pinsA);
                    }
                    result["guide_influence"]=pinsA.Length>0?guideInfluence:automaticInfluence;
                    result["region_guides"]=guides.RegionCount;
                    if(guides.RegionCount>0)result["reason"]=result["reason"].AsString()+$" · {guides.RegionCount} region anchors.";
                    if(guides.AutomaticCount>guides.RegionCount)result["reason"]=result["reason"].AsString()+$" · {guides.AutomaticCount-guides.RegionCount} matched feature guides.";
                    if(pinsA.Length>0&&guideInfluence<.995f)result["reason"]=result["reason"].AsString()+$" · Manual guide influence limited to {Mathf.RoundToInt(guideInfluence*100)}% to prevent folding or severe distortion.";
                    if(guides.AutomaticCount>0&&automaticInfluence<.995f)result["reason"]=result["reason"].AsString()+$" · Automatic guide influence limited to {Mathf.RoundToInt(automaticInfluence*100)}% to prevent folding or severe distortion.";result["uv_a"]=uvA.ToArray();result["uv_b"]=uvB.ToArray();result["indices"]=indices.ToArray();}}}else result["reason"]="Empty state: geometric growth / reveal.";
            using var field=new MorphDistanceFieldOperations();
            if(basis.Count>0){result["field_a"]=basis["field_a"];result["field_b"]=basis["field_b"];}
            else
            {
                Image fieldA=field.build(aImage!,a,b["palette"].AsGodotArray());
                try{result["field_b"]=field.build(bImage!,b,a["palette"].AsGodotArray());result["field_a"]=fieldA;}
                catch{fieldA.Dispose();throw;}
                a.Remove("sample_coordinates");b.Remove("sample_coordinates");
            }
            result["basis"]=new Settings {["analysis_a"]=a,["analysis_b"]=b,["field_a"]=result["field_a"],["field_b"]=result["field_b"]};foreach(string name in new[]{"regions","holes"}){result[name+"_a"]=a[name];result[name+"_b"]=b[name];}result["analysis_us"]=(long)(Time.GetTicksUsec()-started);return result;
        } finally {if(aImage!=imageA)aImage?.Dispose();if(bImage!=imageB)bImage?.Dispose();}
    }
}
