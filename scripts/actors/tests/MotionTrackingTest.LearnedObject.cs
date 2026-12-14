using Godot;
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

public partial class MotionTrackingTest
{
    private async Task CheckLearnedObject()
    {
        const int cells = 16 * 16;
        var scores = new float[cells]; var sizes = new float[cells * 2]; var offsets = new float[cells * 2];
        int first = 8 * 16 + 4, second = 8 * 16 + 12;
        scores[first] = .91f; sizes[first] = sizes[cells + first] = .20f;
        offsets[first] = .5f;
        var crop = new Rect2(0,0,200,200); var frameSize = new Vector2I(200,200);
        var anchor = new Rect2(60,60,40,40);
        var decoded = FootageLearnedObject.Decode(scores,sizes,offsets,crop,frameSize,anchor,.3f,true);
        Check(decoded.Length==1 && decoded[0].Bounds.GetCenter().DistanceTo(new Vector2(56.25f,100))<.001f,
            "ViTTrack score, size and offset maps decode into source-pixel bounds");
        scores[second] = .89f; sizes[second] = sizes[cells + second] = .20f;
        decoded = FootageLearnedObject.Decode(scores,sizes,offsets,crop,frameSize,anchor,.3f,true);
        Check(FootageLearnedObject.Select(decoded,.08f,out bool ambiguous)==null && ambiguous,
            "Learned object recovery rejects two distinct high-score candidates");
        scores[second] = float.NaN; sizes[first] = -1;
        Check(FootageLearnedObject.Decode(scores,sizes,offsets,crop,frameSize,anchor,.3f,true).Length==0,
            "Malformed learned object geometry and nonfinite scores cannot produce a measured match");

        // Independent correspondences must corroborate the detector box.
        var geometryAnchor=new Rect2(20,20,100,80);
        var points=new[]{new Vector2(30,30),new Vector2(65,30),new Vector2(110,30),
            new Vector2(30,60),new Vector2(110,60),new Vector2(30,90),new Vector2(65,90),new Vector2(110,90)};
        var transforms=new[]{
            (FootageObjectMotion.Model.Similarity,new[]{.96d,-.22,16,.22,.96,9,0,0,1}),
            (FootageObjectMotion.Model.Affine,new[]{1.08d,.13,6,-.08,.92,15,0,0,1}),
            (FootageObjectMotion.Model.Perspective,new[]{1d,.08,9,.06,1,8,.0009,-.0007,1})};
        foreach(var (kind,matrix) in transforms)
        {
            var pairs=points.Select(p=>new FootagePlanarSolver.PointPair(p,FootagePlanarSolver.Map(matrix,p))).ToArray();
            var expected=FootagePlanarSolver.ProjectRegion(geometryAnchor,matrix);
            var box=FootageLearnedGeometry.Bounds(expected);
            var result=FootageLearnedGeometry.FitMeasured(pairs,geometryAnchor,box,kind,points.Length);
            var actual=result.HasValue?FootagePlanarSolver.ProjectRegion(geometryAnchor,result.Value.Matrix):Array.Empty<Vector2>();
            Check(actual.Length==4&&actual.Zip(expected,(a,b)=>a.DistanceTo(b)).All(error=>error<.1f),
                $"Learned location plus independent features recovers measured {kind} geometry");
            Check(FootageLearnedGeometry.FitMeasured(pairs,geometryAnchor,new Rect2(300,300,100,80),kind,points.Length)==null&&
                FootageLearnedGeometry.FitMeasured(pairs.Take(2).ToArray(),geometryAnchor,box,kind,points.Length)==null,
                $"Learned {kind} geometry rejects a conflicting location and insufficient measurements");
        }
        var protectedTimes=MotionTrackingWorkspace.ObjectCorrectionFrames(new[]{0d,.1,.4,.45},new[]{.22},Array.Empty<double>());
        Check(protectedTimes.SetEquals(new[]{.1})&&MotionTrackingWorkspace.ObjectCorrectionFrames(
            new[]{0d,.1,.4,.45},new[]{.22},new[]{.2}).Count==0,
            "Object tracking preserves subframe corrections using VFR presentation midpoints without crossing cuts");

        string? model = System.Environment.GetEnvironmentVariable("KIWI_TEST_VITTRACK_MODEL");
        string? footage = System.Environment.GetEnvironmentVariable("KIWI_TEST_VITTRACK_FOOTAGE");
        string? annotations = System.Environment.GetEnvironmentVariable("KIWI_TEST_VITTRACK_GROUND_TRUTH");
        if (string.IsNullOrWhiteSpace(model) || string.IsNullOrWhiteSpace(footage) || string.IsNullOrWhiteSpace(annotations))
        { GD.Print("SKIP real learned object fixture (model/footage/annotations not set)"); return; }
        var boxes = File.ReadLines(annotations).Where(line => !string.IsNullOrWhiteSpace(line)).Take(32)
            .Select(line => line.Split(',').Select(s => float.Parse(s,CultureInfo.InvariantCulture)).ToArray())
            .Select(v => new Rect2(v[0],v[1],v[2],v[3])).ToArray();
        using var info = ActorVideo.info(footage);
        var size = new Vector2I(info.GetValueOrDefault("width",0).AsInt32(),info.GetValueOrDefault("height",0).AsInt32());
        double fps = info.GetValueOrDefault("fps",25d).AsDouble();
        var frames = await FootageTrackingDecode.ReadRgb(ActorVideo.executable("ffmpeg"),footage,size.X,size.Y,
            0, boxes.Length/Math.Max(1,fps),default,lowResource:true);
        Check(frames.Count>=16 && frames.Sum(f=>(long)f.Pixels.Length)<=FootageTrackingDecode.MemoryBudget &&
            frames.Zip(frames.Skip(1),(a,b)=>a.Seconds<b.Seconds).All(ok=>ok),
            "Annotated real footage is decoded at original timestamps inside the RGB memory budget");
        if (frames.Count<16) return;
        if (frames.Count>boxes.Length) frames.RemoveRange(boxes.Length,frames.Count-boxes.Length);
        var region = new Rect2(boxes[0].Position/(Vector2)size,boxes[0].Size/(Vector2)size);
        var tracked = FootageLearnedObject.Track(model,frames,0,1,region,size,FootageObjectMotion.Model.Scale,.72,true,default,Array.Empty<double>());
        var ious = tracked.Skip(1).Select((sample,i)=>
        {
            if(sample.Fit is not { } fit)return 0f;
            var corners=FootagePlanarSolver.ProjectRegion(boxes[0],fit.Matrix);
            if(corners.Length!=4)return 0f;
            var bounds=new Rect2(corners[0],Vector2.Zero);
            foreach(var corner in corners) bounds=bounds.Expand(corner);
            return FootageLearnedObject.IntersectionOverUnion(bounds,boxes[i+1]);
        }).ToArray();
        int good=ious.Count(iou=>iou>=.45f);
        Check(tracked.Length==frames.Count && tracked.All(s=>s.Method==FootageLearnedObject.Method) &&
            good>=Math.Max(8,(int)(ious.Length*.60f)) && ious.Average()>=.40,
            $"Pretrained ViTTrack follows real annotated image regions ({good}/{ious.Length} IoU ≥ .45, mean {ious.Average():F3})");
        // Actual pretrained location evidence combined with real feature
        // geometry, not merely a synthetic tensor or detector box.
        var hybrid=FootageLearnedObject.Track(model,frames.Take(6).ToArray(),0,1,region,size,
            FootageObjectMotion.Model.Similarity,.72,true,default,Array.Empty<double>());
        var measured=hybrid.Skip(1).Where(s=>s.Fit is {Inliers:>=3}).ToArray();
        Check(hybrid.All(s=>s.Method==FootageLearnedObject.GeometryMethod)&&measured.Length>=2&&
            measured.All(s=>FootagePlanarSolver.ProjectRegion(boxes[0],s.Fit!.Value.Matrix).Length==4),
            "Pretrained object location and cycle-checked features produce measured similarity transforms on real footage");
        // A decoded black interval is a controlled occlusion stress test.
        // The fixed template must not turn it into a successful observation.
        var blank = new FootageTrackingDecode.TimedPixels(frames[1].Seconds,new byte[frames[0].Pixels.Length]);
        var gap = new[]{frames[0],blank,frames[2],frames[3],frames[4]};
        var recovered=FootageLearnedObject.Track(model,gap,0,1,region,size,FootageObjectMotion.Model.Scale,.72,true,default,Array.Empty<double>());
        Check(recovered.Length==gap.Length && !recovered[1].Fit.HasValue && recovered.Skip(2).Any(s=>s.Fit.HasValue),
            "Pretrained ViTTrack marks an occluded real-footage frame lost and resumes from the original template");
        var cut=FootageLearnedObject.Track(model,frames.Take(5).ToArray(),0,1,region,size,FootageObjectMotion.Model.Scale,.72,true,default,new[]{frames[2].Seconds});
        Check(cut.Length==2,"Learned object tracking never propagates through a shot cut");
    }
}
