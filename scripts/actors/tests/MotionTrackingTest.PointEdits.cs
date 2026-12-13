using Godot;
using System;
using System.Linq;
using Settings=Godot.Collections.Dictionary;
using Sample=MotionTrackingWorkspace.Sample;

public partial class MotionTrackingTest
{
    private void CheckPointEdits()
    {
        using var track=new Settings{["id"]="point-edit",["times"]=new[]{0d,.1,.2,.3},
            ["points"]=new[]{new Vector2(.2f,.2f),new Vector2(.25f,.3f),new Vector2(.3f,.4f),new Vector2(.5f,.5f)},
            ["quality"]=new[]{.95f,.91f,0f,.98f},["flags"]=new[]{0,0,2,0},["fb_error"]=new[]{.1f,.2f,-1f,.3f}};
        var original=MotionTrackingWorkspace.ReadSamples(track).ToArray();
        MotionTrackingWorkspace.ApplyPointOverride(track,new Sample(.105,new Vector2(.4f,.45f),1,true,false),.02);
        MotionTrackingWorkspace.ApplyPointOverride(track,new Sample(.108,new Vector2(.41f,.45f),1,true,false),.02);
        Check(MotionTrackingWorkspace.ReadSamples(track).Count==4 &&
            MotionTrackingWorkspace.RestorePointOverride(track,.108,.01) &&
            MotionTrackingWorkspace.ReadSamples(track).SequenceEqual(original),
            "Repeated subframe corrections restore the original measured timestamp, position, quality and residual");
        Check(MotionTrackingWorkspace.InterpolateLostGap(track,.2,.01,new[]{.25})==0 &&
            MotionTrackingWorkspace.InterpolateLostGap(track,.2,.01,Array.Empty<double>())==1,
            "Gap interpolation requires observed endpoints within a single shot");
        var estimated=MotionTrackingWorkspace.ReadSamples(track)[2];
        Check(estimated.Estimated && !estimated.Lost && !estimated.Observed &&
            estimated.Point.DistanceTo(new Vector2(.375f,.4f))<.0001f,
            "Interpolated gap is visible but never presented as an image measurement");
        using var document=new MotionTrackingDocument{feature_region=new Rect2(.1f,.1f,.8f,.8f),
            camera_exclusion_regions=new Godot.Collections.Array<Rect2>{new Rect2(.15f,.15f,.15f,.15f)}};
        document.tracks.Add(track);
        var camera=MotionTrackingWorkspace.ReadCameraSamples(document,track);
        Check(camera[0].Lost && camera[2].Lost && camera[3].Observed &&
            !MotionTrackingWorkspace.FeatureAllowed(new Vector2(.2f,.2f),document.feature_region,document.camera_exclusion_regions.ToArray()) &&
            !MotionTrackingWorkspace.FeatureAllowed(new Vector2(.99f,.99f),document.feature_region,document.camera_exclusion_regions.ToArray()) &&
            MotionTrackingWorkspace.FeatureAllowed(new Vector2(.5f,.5f),document.feature_region,document.camera_exclusion_regions.ToArray()),
            "Normalized region masks exclude camera observations and automatic features without deleting point data");
        using var snapshot=document.Snapshot();
        Check(snapshot.feature_region==document.feature_region && snapshot.camera_exclusion_regions.SequenceEqual(document.camera_exclusion_regions),
            "Tracking region constraints survive document snapshots");
        Check(MotionTrackingWorkspace.RestorePointOverride(track,.2,.01) &&
            MotionTrackingWorkspace.ReadSamples(track).SequenceEqual(original),"Clearing interpolation restores the original lost observation");
        var seed=new Sample(0,Feature/new Vector2(Width,Height),1,true,false);
        var lost=seed with{Time=.1,Lost=true,Quality=0};
        var frames=new[]{Frame(0,0),Frame(2,1),Frame(4,2)}.Select((image,i)=>new FootageTrackingDecode.TimedFrame(i*.1,image)).ToArray();
        var result=MotionTrackingWorkspace.TrackFrames(frames,0,1,seed,new[]{lost},new Vector2(Width,Height),12,18,.68,true,default);
        Check(result.Count==3 && result[1]==lost && !result[2].Lost,
            "Retracking preserves an authored lost frame without using that frame as a trusted feature template");
    }
}
