using Godot;
using System;
using System.Linq;
using System.Collections.Generic;
using Sample = MotionTrackingWorkspace.Sample;
public partial class MotionTrackingTest
{
    private void CheckMultiPose()
    {
        FootageMultiPose.Detection Person(float x,Vector3 color)=>new(new Rect2(x-.08f,.2f,.16f,.5f),
            Enumerable.Range(0,17).Select(i=>new Sample(0,new Vector2(x+(i%2)*.025f,.23f+i*.022f),.95f,false,false)).ToArray(),.95f,color);
        var red=new Vector3(.8f,.1f,.1f);var blue=new Vector3(.1f,.1f,.8f);
        FootageMultiPose.Frame At(double t,params FootageMultiPose.Detection[] p)=>new(t,p);
        var tracks=FootageMultiPose.Associate(new[]{At(0,Person(.25f,red),Person(.75f,blue)),At(.1,Person(.72f,blue),Person(.28f,red)),
            At(.2,Person(.7f,blue)),At(.3,Person(.34f,red),Person(.68f,blue))},6,default);
        Check(tracks.Count==2&&tracks[0].Joints[0][2].Lost&&!tracks[0].Joints[0][3].Lost&&Math.Abs(tracks[0].Joints[0][3].Point.X-.34f)<.001f,
            "Multi-person association retains identities across reordered detections and occlusion");
        var ambiguous=FootageMultiPose.Associate(new[]{At(0,Person(.4f,red),Person(.6f,red)),At(.1,Person(.5f,red))},6,default);
        Check(ambiguous.Count==2&&ambiguous.All(s=>s.Joints[0][1].Lost&&s.Joints[0][1].Uncertain),
            "Ambiguous overlapping people are lost rather than silently switched or duplicated");
        using var project=new MotionTrackingDocument();
        MotionTrackingWorkspace.StorePeople(project,ambiguous,"test",Array.Empty<double>());
        Check(project.tracks.Count==34&&project.tracks.Select(t=>t["body_group"].AsString()).Distinct().Count()==2&&
            project.tracks.All(t=>t["exclude_camera"].AsBool()&&(t["flags"].AsInt32Array()[1]&6)==6),
            "Independent editable body groups preserve identity uncertainty and are excluded from camera solving");
    }
}
