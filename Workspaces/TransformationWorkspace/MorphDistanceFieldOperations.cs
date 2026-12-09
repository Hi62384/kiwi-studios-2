using Godot;
using System;
using System.Linq;
using System.Runtime.InteropServices;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;

public partial class MorphDistanceFieldOperations : RefCounted
{
    private const int MaximumFieldPixels=4_194_304;
    /// <summary>
    /// Builds a signed, normalized distance field and nearest-ink coordinates.
    /// The nearest coordinates are used to carry source colors through the
    /// topology-changing morph shader.
    /// </summary>
    public Image build(Image image,Settings analysis,GArray otherPalette)
    {
        if(otherPalette.Count>MorphAnalysisOperations.MaximumFeatureCount)
            throw new ArgumentException($"Morph palette exceeds the {MorphAnalysisOperations.MaximumFeatureCount}-feature limit.");
        var size=image.GetSize();if(size.X<=0||size.Y<=0)throw new ArgumentException("Morph distance fields need a nonempty image.");long pixels=(long)size.X*size.Y;if(pixels>MaximumFieldPixels)throw new ArgumentException("Morph distance field exceeds the analysis size limit.");int count=(int)pixels;if(analysis.TryGetValue("mask",out var rawMask)&&rawMask.VariantType!=Variant.Type.PackedByteArray)throw new ArgumentException("Invalid morph analysis mask type.");if(analysis.TryGetValue("sample_coordinates",out var rawCoordinates)&&rawCoordinates.VariantType!=Variant.Type.PackedVector2Array)throw new ArgumentException("Invalid morph source-coordinate map type.");var mask=analysis.TryGetValue("mask",out var raw)?raw.AsByteArray():Array.Empty<byte>();bool empty=mask.Length==0;if(!empty&&mask.Length!=count)throw new ArgumentException("Morph analysis mask does not match the image dimensions.");var sampleCoordinates=analysis.TryGetValue("sample_coordinates",out var coordinateData)?coordinateData.AsVector2Array():Array.Empty<Vector2>();if(sampleCoordinates.Length!=0&&sampleCoordinates.Length!=count)throw new ArgumentException("Morph source-coordinate map does not match the analysis image.");foreach(var coordinate in sampleCoordinates)if(!coordinate.IsFinite()||coordinate.X<0||coordinate.Y<0||coordinate.X>1||coordinate.Y>1)throw new ArgumentException("Invalid morph source coordinate.");var colors=new Vector3[otherPalette.Count];for(int index=0;index<colors.Length;index++){if(otherPalette[index].VariantType!=Variant.Type.Dictionary)throw new ArgumentException("Invalid morph palette entry.");using var entry=otherPalette[index].AsGodotDictionary();if(!entry.TryGetValue("color",out var color)||color.VariantType!=Variant.Type.Vector3||!color.AsVector3().IsFinite())throw new ArgumentException("Invalid morph palette color.");colors[index]=color.AsVector3();}colors=colors.Distinct().ToArray();
        // Avoid one managed-to-engine call per occupied pixel on the common
        // RGBA8 path; preserve the image's native precision for other formats.
        byte[]? rgba=colors.Length>0&&image.GetFormat()==Image.Format.Rgba8?image.GetData():null;
        if(rgba!=null&&rgba.LongLength<(long)count*4)throw new ArgumentException("Morph field image has incomplete pixel data.");
        const int ColorLevels=64,ColorPlane=ColorLevels*ColorLevels;
        var noveltyLookup=colors.Length==0?Array.Empty<float>():new float[ColorPlane*ColorLevels];
        if(colors.Length>0)Array.Fill(noveltyLookup,-1f);
        float Novelty(Vector3 rgb)
        {
            int red=Math.Clamp(Mathf.FloorToInt(Mathf.Clamp(rgb.X,0,1)*255f/4f),0,ColorLevels-1);
            int green=Math.Clamp(Mathf.FloorToInt(Mathf.Clamp(rgb.Y,0,1)*255f/4f),0,ColorLevels-1);
            int blue=Math.Clamp(Mathf.FloorToInt(Mathf.Clamp(rgb.Z,0,1)*255f/4f),0,ColorLevels-1);
            int index=red*ColorPlane+green*ColorLevels+blue;
            float cached=noveltyLookup[index];
            if(cached>=0)return cached;
            // Evaluate only colors present in occupied artwork. The previous
            // eager table evaluated all 262,144 bins even for a one-color
            // drawing, multiplying that work by every palette feature.
            var quantized=new Vector3(Math.Min(255,red*4+2),Math.Min(255,green*4+2),Math.Min(255,blue*4+2))/255f;
            float gap=float.PositiveInfinity;
            foreach(var feature in colors)gap=Math.Min(gap,quantized.DistanceSquaredTo(feature));
            return noveltyLookup[index]=Mathf.SmoothStep(.015f,.08f,gap);
        }
        // Each transform starts from the pixels that belong to one side of
        // the silhouette. Distances are center-to-center, so the interface
        // between opposite pixels lies half a pixel before the opposite seed.
        // The previous implementation seeded the occupied
        // transform with off-image sentinels and measured occupied pixels to
        // the image border, which made distance fields depend on canvas size
        // instead of the actual shape.
        bool anyOccupied=false,anyBackground=false;
        var nearestSeeds=new int[count];Array.Fill(nearestSeeds,-1);
        for(int index=0;index<count;index++){bool occupied=!empty&&mask[index]!=0;anyOccupied|=occupied;anyBackground|=!occupied;if(occupied)nearestSeeds[index]=index;}
        var horizontalX=new int[count];var horizontalCost=new float[count];if(anyOccupied)Propagate(nearestSeeds,size,horizontalX,horizontalCost);
        // Distance magnitudes, UVs and novelty are normalized to [0,1] (the
        // exterior distance is signed). Half-float precision is ample for
        // these shader inputs and halves retained cache memory when both
        // sides of a morph are prepared.
        var bytes=new byte[checked(count*4*2)];var values=MemoryMarshal.Cast<byte,Half>(bytes.AsSpan());float extent=Math.Max(size.X,size.Y);
        for(int index=0;index<count;index++)
        {
            var point=new Vector2(index%size.X,index/size.X);bool occupied=!empty&&mask[index]!=0;int seedIndex=nearestSeeds[index];bool hasInside=(uint)seedIndex<(uint)count;var insideSeed=hasInside?new Vector2(seedIndex%size.X,seedIndex/size.X):point;float insideMagnitude=hasInside?Math.Max(0,Math.Min(extent,point.DistanceTo(insideSeed))-.5f):extent;var nearest=((insideSeed+Vector2.One*.5f)/(Vector2)size).Clamp(Vector2.Zero,Vector2.One);
            if(sampleCoordinates.Length==count){Vector2 sourceUv=sampleCoordinates[hasInside?seedIndex:index];if(sourceUv.IsFinite())nearest=sourceUv.Clamp(Vector2.Zero,Vector2.One);}
            float novelty=0;if(occupied&&colors.Length>0){Vector3 rgb;if(rgba!=null){int p=index*4;rgb=new Vector3(rgba[p],rgba[p+1],rgba[p+2])/255f;}else{var color=image.GetPixel(index%size.X,index/size.X);rgb=new Vector3(color.R,color.G,color.B);}novelty=Novelty(rgb);}
            values[index*4]=(Half)(occupied?0:-insideMagnitude/extent);values[index*4+1]=(Half)nearest.X;values[index*4+2]=(Half)nearest.Y;values[index*4+3]=(Half)novelty;nearestSeeds[index]=!occupied?index:-1;
        }
        if(anyOccupied&&anyBackground)Propagate(nearestSeeds,size,horizontalX,horizontalCost);
        for(int index=0;index<count;index++)
        {
            if(empty||mask[index]==0)continue;var point=new Vector2(index%size.X,index/size.X);int boundaryIndex=nearestSeeds[index];bool hasBoundary=(uint)boundaryIndex<(uint)count;var boundary=hasBoundary?new Vector2(boundaryIndex%size.X,boundaryIndex/size.X):point;float magnitude=hasBoundary?Math.Max(0,Math.Min(extent,point.DistanceTo(boundary))-.5f):extent;
            // Crop edges count as a boundary only when no in-image empty pixel is nearer.
            float exterior=Math.Min(Math.Min(point.X+.5f,size.X-point.X-.5f),Math.Min(point.Y+.5f,size.Y-point.Y-.5f));values[index*4]=(Half)(Math.Min(magnitude,exterior)/extent);
        }
        return Image.CreateFromData(size.X,size.Y,false,Image.Format.Rgbah,bytes);
    }
    /// <summary>
    /// Replaces each sample with the exact nearest in-bounds feature seed.
    /// Seed pixels contain their own integer coordinates; other values are
    /// treated as empty samples.
    /// </summary>
    public Vector2[] propagate(Vector2[] field,Vector2I size){Propagate(field,size);return field;}
    private static void Propagate(int[] field,Vector2I size,int[] horizontalX,float[] horizontalCost)
    {
        int width=size.X,height=size.Y;long count=(long)width*height;
        if(width<=0||height<=0||count!=field.Length||count>MaximumFieldPixels||horizontalX.Length!=field.Length||horizontalCost.Length!=field.Length)
            throw new ArgumentException("Distance field dimensions do not match its samples.");
        Array.Fill(horizontalX,-1);Array.Fill(horizontalCost,float.PositiveInfinity);
        for(int y=0;y<height;y++)
        {
            int left=-1;
            for(int x=0;x<width;x++)
            {
                int index=y*width+x;if(field[index]>=0)left=x;
                if(left>=0){horizontalX[index]=left;horizontalCost[index]=(x-left)*(float)(x-left);}
            }
            int right=-1;
            for(int x=width-1;x>=0;x--)
            {
                int index=y*width+x;if(field[index]>=0)right=x;
                if(right<0)continue;int current=horizontalX[index];
                if(current<0||Math.Abs(right-x)<Math.Abs(current-x))
                {horizontalX[index]=right;horizontalCost[index]=(right-x)*(float)(right-x);}
            }
        }
        int[] sites=new int[height];double[] boundaries=new double[height+1];
        for(int x=0;x<width;x++)
        {
            int envelope=-1;
            for(int y=0;y<height;y++)
            {
                int index=y*width+x;double cost=horizontalCost[index];if(!double.IsFinite(cost))continue;double boundary=double.NegativeInfinity;
                while(envelope>=0)
                {
                    int previous=sites[envelope];boundary=((cost+(double)y*y)-(horizontalCost[previous*width+x]+(double)previous*previous))/(2.0*(y-previous));
                    if(boundary>boundaries[envelope])break;envelope--;
                }
                envelope++;sites[envelope]=y;boundaries[envelope]=envelope==0?double.NegativeInfinity:boundary;boundaries[envelope+1]=double.PositiveInfinity;
            }
            if(envelope<0){for(int y=0;y<height;y++)field[y*width+x]=-1;continue;}
            int active=0;
            for(int y=0;y<height;y++)
            {
                while(active<envelope&&boundaries[active+1]<y)active++;
                int sourceY=sites[active],sourceX=horizontalX[sourceY*width+x];field[y*width+x]=sourceX>=0?sourceY*width+sourceX:-1;
            }
        }
    }
    private static void Propagate(Vector2[] field,Vector2I size,int[]? horizontalX=null,float[]? horizontalCost=null)
    {
        // Exact separable Euclidean distance transform. First find the nearest
        // horizontal seed in each row, then build the lower envelope of
        // parabolas vertically for every column. This preserves the actual
        // nearest feature coordinate rather than accumulating scan-order
        // artifacts from approximate neighbor propagation.
        int width=size.X,height=size.Y;
        long count=(long)width*height;
        if(width<=0||height<=0||count!=field.Length||count>MaximumFieldPixels)
            throw new ArgumentException("Distance field dimensions do not match its samples.");
        horizontalX??=new int[field.Length];
        horizontalCost??=new float[field.Length];
        if(horizontalX.Length!=field.Length||horizontalCost.Length!=field.Length)
            throw new ArgumentException("Distance field scratch buffers do not match its samples.");
        Array.Fill(horizontalX,-1);
        Array.Fill(horizontalCost,float.PositiveInfinity);
        for(int y=0;y<height;y++)
        {
            int left=-1;
            for(int x=0;x<width;x++)
            {
                int index=y*width+x;
                if(field[index]==new Vector2(x,y))left=x;
                if(left>=0){horizontalX[index]=left;horizontalCost[index]=(x-left)*(float)(x-left);}
            }
            int right=-1;
            for(int x=width-1;x>=0;x--)
            {
                int index=y*width+x;
                if(field[index]==new Vector2(x,y))right=x;
                if(right<0)continue;
                int current=horizontalX[index];
                if(current<0||Math.Abs(right-x)<Math.Abs(current-x))
                {horizontalX[index]=right;horizontalCost[index]=(right-x)*(float)(right-x);}
            }
        }

        int[] sites=new int[height];
        double[] boundaries=new double[height+1];
        for(int x=0;x<width;x++)
        {
            int envelope=-1;
            for(int y=0;y<height;y++)
            {
                int index=y*width+x;
                double cost=horizontalCost[index];
                if(!double.IsFinite(cost))continue;
                double boundary=double.NegativeInfinity;
                while(envelope>=0)
                {
                    int previous=sites[envelope];
                    boundary=((cost+(double)y*y)-(horizontalCost[previous*width+x]+(double)previous*previous))/(2.0*(y-previous));
                    if(boundary>boundaries[envelope])break;
                    envelope--;
                }
                envelope++;
                sites[envelope]=y;
                boundaries[envelope]=envelope==0?double.NegativeInfinity:boundary;
                boundaries[envelope+1]=double.PositiveInfinity;
            }
            if(envelope<0)
            {
                for(int y=0;y<height;y++)field[y*width+x]=new Vector2(-1,-1);
                continue;
            }
            int active=0;
            for(int y=0;y<height;y++)
            {
                while(active<envelope&&boundaries[active+1]<y)active++;
                int sourceY=sites[active];
                int sourceIndex=sourceY*width+x;
                int sourceX=horizontalX[sourceIndex];
                field[y*width+x]=sourceX>=0?new Vector2(sourceX,sourceY):new Vector2(-1,-1);
            }
        }
    }

    private static bool IsSeed(Vector2 point,int width,int height) =>
        point.IsFinite()&&point.X>=0&&point.Y>=0&&point.X<width&&point.Y<height;
}
