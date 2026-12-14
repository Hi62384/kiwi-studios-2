using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Model = FootageObjectMotion.Model;
using Pair = FootagePlanarSolver.PointPair;
using Result = FootagePlanarSolver.Result;

// ViTTrack provides identity/location evidence, not a homography. Fit the
// requested transform using independently cycle-checked image patches at
// original-template coordinates. Retain only one luma reference plus the
// current frame; no additional decoded sequence or per-frame feature cache.
internal sealed class FootageLearnedGeometry
{
    private readonly FootageLumaFrame _reference;
    private readonly Rect2 _anchor;
    private readonly Vector2I _size;
    private readonly Vector2[] _features;
    private readonly Model _model;
    private readonly int _radius;
    internal int FeatureCount => _features.Length;
    private static int Required(Model model) => model switch
    { Model.Similarity => 3, Model.Affine => 4, Model.Perspective => 6, _ => int.MaxValue };

    internal FootageLearnedGeometry(byte[] rgb,Vector2I size,Rect2 anchor,Model model,CancellationToken token)
    {
        _size=size;_anchor=anchor;_model=model;
        _reference=Luma(rgb,size,token);
        _radius=Math.Clamp((int)(Math.Min(anchor.Size.X,anchor.Size.Y)/9),3,7);
        var inside=anchor.Grow(-_radius-1);
        if(!inside.HasArea())throw new InvalidDataException("Choose a larger object region for measured rotation or perspective.");
        var bounds=new Rect2I((Vector2I)inside.Position,(Vector2I)inside.Size);
        _features=FootagePointTracker.Detect(_reference,16,bounds,token,p=>
            p.X>=_radius+1&&p.Y>=_radius+1&&p.X<size.X-_radius-2&&p.Y<size.Y-_radius-2);
        if(_features.Length<Required(model))
            throw new InvalidDataException("The object needs more distributed visible features for the selected motion model.");
    }

    private static FootageLumaFrame Luma(byte[] rgb,Vector2I size,CancellationToken token)
    {
        if(size.X<=0||size.Y<=0||rgb.LongLength!=(long)size.X*size.Y*3)
            throw new InvalidDataException("Malformed RGB geometry frame.");
        var pixels=new byte[size.X*size.Y];
        for(int y=0;y<size.Y;y++)
        {
            if((y&31)==0)token.ThrowIfCancellationRequested();
            for(int x=0;x<size.X;x++)
            {
                int i=y*size.X+x,p=i*3;
                pixels[i]=(byte)((77*rgb[p]+150*rgb[p+1]+29*rgb[p+2]+128)>>8);
            }
        }
        return new FootageLumaFrame(size.X,size.Y,pixels);
    }

    internal static Rect2 Bounds(Vector2[] corners)
    {
        if(corners.Length!=4)return default;
        var bounds=new Rect2(corners[0],Vector2.Zero);
        foreach(var corner in corners)bounds=bounds.Expand(corner);
        return bounds;
    }

    internal static Result? FitMeasured(Pair[] pairs,Rect2 anchor,Rect2 learned,Model model,int featureCount)
    {
        int required=Math.Max(Required(model),(featureCount+3)/4);
        if(pairs.Length<required||!anchor.HasArea()||!learned.HasArea())return null;
        if(FootageObjectMotion.Solve(pairs,model,2.5) is not { } fit||fit.Inliers<required)return null;
        var inliers=pairs.Where(p=>FootagePlanarSolver.Map(fit.Matrix,p.Reference).DistanceSquaredTo(p.Observed)<=6.25f).ToArray();
        if(inliers.Length<required)return null;
        // Reject fits extrapolated from a tiny corner or a line. This is
        // especially important when an occlusion covers most of a plane.
        var lo=inliers[0].Reference;var hi=lo;
        foreach(var p in inliers){lo=lo.Min(p.Reference);hi=hi.Max(p.Reference);}
        if(hi.X-lo.X<anchor.Size.X*.27f||hi.Y-lo.Y<anchor.Size.Y*.27f)return null;
        int quadrants=0;
        foreach(var p in inliers)
        {
            var d=p.Reference-anchor.GetCenter();
            quadrants|=1<<((d.X>=0?1:0)+(d.Y>=0?2:0));
        }
        if(System.Numerics.BitOperations.PopCount((uint)quadrants)<3)return null;
        var projected=FootagePlanarSolver.ProjectRegion(anchor,fit.Matrix);
        if(projected.Length!=4||(projected[1]-projected[0]).Cross(projected[3]-projected[0])<=0)return null;
        var bounds=Bounds(projected);
        if(FootageLearnedObject.IntersectionOverUnion(bounds,learned)<.28f||
            bounds.GetCenter().DistanceTo(learned.GetCenter())>Math.Max(4,learned.Size.Length()*.32f))return null;
        return fit;
    }

    internal Result? Estimate(byte[] rgb,Rect2 learned,double[] prior,double confidence,CancellationToken token)
    {
        var current=Luma(rgb,_size,token);
        var oldCorners=FootagePlanarSolver.ProjectRegion(_anchor,prior);
        if(oldCorners.Length!=4||!learned.HasArea())return null;
        var oldBounds=Bounds(oldCorners);
        if(!oldBounds.HasArea())return null;
        var resize=(learned.Size/oldBounds.Size).Clamp(new Vector2(.5f,.5f),new Vector2(2,2));
        var oldEdge=oldCorners[1]-oldCorners[0];
        float angle=oldEdge.Angle();
        float scale=Math.Clamp(oldEdge.Length()/_anchor.Size.X*MathF.Sqrt(resize.X*resize.Y),.5f,2f);
        int reach=Math.Clamp((int)Math.Ceiling(learned.Size.Length()*.13f),5,17);
        double threshold=Math.Clamp(confidence-.07,.63,.90);
        var pairs=new List<Pair>(_features.Length);
        var missed=new List<(Vector2 Point,Vector2 Prediction)>();
        foreach(var point in _features)
        {
            token.ThrowIfCancellationRequested();
            var predicted=learned.GetCenter()+(FootagePlanarSolver.Map(prior,point)-oldBounds.GetCenter())*resize;
            if(!predicted.IsFinite())continue;
            var hit=FootagePointTracker.Track(_reference,current,point,predicted,_radius,reach,threshold,token,
                priorScale:scale,priorAngle:angle);
            if(hit.Found&&learned.Grow(reach).HasPoint(hit.Position))pairs.Add(new Pair(point,hit.Position));
            else missed.Add((point,predicted));
        }
        if(FitMeasured(pairs.ToArray(),_anchor,learned,_model,FeatureCount) is { } measured)return measured;
        // Sparse, bounded geometry hypotheses on failed features only.
        foreach(var (point,predicted) in missed.Take(8))
        {
            token.ThrowIfCancellationRequested();
            var hit=FootagePointTracker.Track(_reference,current,point,predicted,_radius,reach,threshold,token,
                adaptRotation:true,priorScale:scale,priorAngle:angle);
            if(hit.Found&&learned.Grow(reach).HasPoint(hit.Position))pairs.Add(new Pair(point,hit.Position));
        }
        return FitMeasured(pairs.ToArray(),_anchor,learned,_model,FeatureCount);
    }
}
