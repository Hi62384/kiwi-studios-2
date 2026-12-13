using Godot;
using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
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
        var dark=new Vector3(.08f,.08f,.08f);var light=new Vector3(.85f,.85f,.85f);
        FootageMultiPose.Detection Clothes(float x,Vector3 lower)=>Person(x,red) with { LowerColor=lower };
        var distant=FootageMultiPose.Associate(new[]{At(0,Clothes(.2f,dark),Clothes(.8f,light)),At(.1),
            At(2.5,Clothes(.78f,dark),Clothes(.22f,light))},6,default);
        Check(distant.Count==2&&!distant[0].Joints[0][2].Lost&&!distant[1].Joints[0][2].Lost&&
            Math.Abs(distant[0].Joints[0][2].Point.X-.78f)<.001f,
            "Independent clothing regions permit conservative distant reacquisition after a long absence");
        var duplicates=FootageMultiPose.Associate(new[]{At(0,Clothes(.2f,dark),Clothes(.8f,dark)),At(.1),
            At(2.5,Clothes(.5f,dark))},6,default);
        Check(duplicates.Count==2&&duplicates.All(s=>s.Joints[0][2].Lost&&s.Joints[0][2].Uncertain),
            "Long-range appearance recovery refuses an ambiguous duplicate identity");
        using var project=new MotionTrackingDocument();
        MotionTrackingWorkspace.StorePeople(project,ambiguous,"test",Array.Empty<double>());
        Check(project.tracks.Count==34&&project.tracks.Select(t=>t["body_group"].AsString()).Distinct().Count()==2&&
            project.tracks.All(t=>t["exclude_camera"].AsBool()&&(t["flags"].AsInt32Array()[1]&6)==6),
            "Independent editable body groups preserve identity uncertainty and are excluded from camera solving");
        using var follow=new MotionTrackingDocument();
        MotionTrackingWorkspace.StorePeople(follow,tracks,"follow",Array.Empty<double>());
        string group=follow.tracks[0]["body_group"].AsString();
        var crops=MotionTrackingWorkspace.FaceRegionsFromBody(follow,group,new[]{0d,.1,.2,.3},.025,new Vector2(640,480));
        Check(crops[0].HasValue&&crops[1].HasValue&&!crops[2].HasValue&&crops[3].HasValue&&
            crops[3]!.Value.GetCenter().X>crops[0]!.Value.GetCenter().X,
            "Automatic face crops follow a selected body group and preserve an occluded interval");
    }
    private async Task VerifyMultiPoseModel(MotionTrackingWorkspace workspace, string model)
    {
        int before=workspace.document.tracks.Count;
        await workspace.TrackPeopleAsync(model,2,.35f);
        var groups=workspace.document.tracks.Where(t=>t.ContainsKey("body_session")).GroupBy(t=>t["body_group"].AsString()).ToArray();
        Check(groups.Length==2&&groups.All(g=>g.Count()==17&&g.All(t=>t["exclude_camera"].AsBool())),
            "MultiPose ONNX inference on decoded footage creates two independent editable subjects");
        if(groups.Length!=2)return;
        var first=groups[0].First(t=>t["body_joint"].AsInt32()==0);
        var samples=MotionTrackingWorkspace.ReadSamples(first);
        Check(samples.Count>1&&samples.All(s=>!s.Lost)&&samples[1].Time>samples[0].Time,
            "MultiPose inference retains source presentation times and continuous observations");
        using var json=System.Text.Json.JsonDocument.Parse(MotionTrackingWorkspace.ExportTrackingJson(workspace.document));
        Check(json.RootElement.GetProperty("point_tracks").EnumerateArray().Count(p=>p.GetProperty("body_session").GetString()!.Length>0)==34,
            "MultiPose JSON preserves session and subject metadata");
        workspace.FindChildren("*","Button",true,false).OfType<Button>().Single(b=>b.Text=="Undo").EmitSignal(Button.SignalName.Pressed);
        Check(workspace.document.tracks.Count==before,"One undo removes the entire multi-person inference operation");
    }
}
