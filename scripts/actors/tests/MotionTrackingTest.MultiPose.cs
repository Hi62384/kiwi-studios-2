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
        // Split tracking into two separate, persisted sessions, as happens
        // when a user tracks beyond the bounded decode window.
        using var resumedDocument = new MotionTrackingDocument();
        var initial = FootageMultiPose.Associate(new[]{At(0,Clothes(.2f,dark),Clothes(.8f,light)),
            At(.1,Clothes(.23f,dark),Clothes(.77f,light)),At(.2)},6,default);
        MotionTrackingWorkspace.StorePeople(resumedDocument,initial,"resume",Array.Empty<double>());
        using var reopened = resumedDocument.Snapshot();
        var restored = MotionTrackingWorkspace.RestorePeopleSeeds(reopened,"resume",Array.Empty<double>(),2.4,30);
        Check(restored is { Count:2 } && restored[0].LastTime == .1 &&
            restored[0].LowerAppearance == dark && restored[0].Velocity.Length() > 0,
            "A saved tracking snapshot retains bounded appearance and velocity at the last observed frame");
        if (restored is { Count:2 })
        {
            var resumed = FootageMultiPose.Associate(new[]{At(.05,Clothes(.1f,dark)),At(2.5,Clothes(.78f,dark),Clothes(.22f,light))},6,default,restored);
            Check(resumed.Count==2 && resumed.All(s=>s.Joints[0].Count==1 && !s.Joints[0][0].Lost) &&
                Math.Abs(resumed[0].Joints[0][0].Point.X-.78f)<.001f && resumed[0].Velocity==Vector2.Zero,
                "Resumed long-gap reacquisition retains identities, rejects earlier frames and resets stale velocity");
        }
        var firstGroup = reopened.tracks[0];
        var points = firstGroup["points"].AsVector2Array();
        if (points.Length>1)
        {
            points[1] += new Vector2(.01f,0);
            firstGroup["points"] = points;
        }
        var corrected = MotionTrackingWorkspace.RestorePeopleSeeds(reopened,"resume",Array.Empty<double>(),2.4,30);
        Check(corrected is { Count:2 } && corrected[0].LowerAppearance==null &&
            corrected[0].Velocity==Vector2.Zero && corrected[1].LowerAppearance==light,
            "An edited anchor invalidates only that subject's appearance checkpoint");
        var reverse=FootageMultiPose.Associate(new[]{At(2.5,Clothes(.78f,dark),Clothes(.22f,light)),
            At(2.4,Clothes(.75f,dark),Clothes(.25f,light)),At(2.3),At(2.8),
            At(.1,Clothes(.2f,dark),Clothes(.8f,light))},6,default,direction:-1);
        Check(reverse.Count==2&&reverse.All(s=>s.Joints[0].Count==4&&!s.Joints[0][3].Lost&&s.Velocity==Vector2.Zero)&&
            Math.Abs(reverse[0].Joints[0][3].Point.X-.2f)<.001f,
            "Backward multi-person tracking recovers distant subjects, discards out-of-order frames and resets stale velocity");
        using var reversedDocument=new MotionTrackingDocument();
        MotionTrackingWorkspace.StorePeople(reversedDocument,reverse,"reverse",Array.Empty<double>(),-1);
        var reversedRows=MotionTrackingWorkspace.ReadSamples(reversedDocument.tracks[0]);
        var backwards=MotionTrackingWorkspace.RestorePeopleSeeds(reversedDocument,"reverse",Array.Empty<double>(),.05,30,-1);
        Check(reversedRows.Select(s=>s.Time).SequenceEqual(new[]{.1,2.3,2.4,2.5})&&
            backwards is {Count:2}&&backwards[0].LowerAppearance==dark&&backwards[0].LastTime==.1&&
            MotionTrackingWorkspace.RestorePeopleSeeds(reversedDocument,"reverse",new[]{.08},.05,30,-1)==null,
            "Backward observations save in timestamp order, restore appearance at the earlier endpoint and never seed across a cut");
        var window=MotionTrackingWorkspace.LandmarkWindow(2,10,30,8,240,new[]{1d,3d},-1);
        Check(window.Cut&&window.From==1&&window.To>2&&window.To<3,
            "Backward landmark range stops at the previous shot boundary");
        var unknown = FootageMultiPose.Associate(new[]{At(0,Person(.4f,red)),At(.1),At(2.5,Person(.4f,red))},6,default);
        Check(unknown.Count==2 && unknown[0].Joints[0][2].Lost,
            "An identical position without independent appearance evidence does not establish identity after a long gap");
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
        var undo=workspace.FindChildren("*","Button",true,false).OfType<Button>().Single(b=>b.Text=="Undo");
        if(samples.Count>1)
        {
            string session=first["body_session"].AsString(), id=first["id"].AsString();
            workspace.document.cursor=samples[^1].Time;
            await workspace.TrackPeopleAsync(model,2,.35f,session,-1);
            var updated=workspace.document.tracks.First(t=>t["id"].AsString()==id);
            Check(updated.ContainsKey("body_association_reverse")&&updated.ContainsKey("body_association")&&
                MotionTrackingWorkspace.ReadSamples(updated).Select(s=>s.Time).SequenceEqual(samples.Select(s=>s.Time)),
                "Backward MultiPose inference updates existing IDs and retains both continuation endpoints");
            undo.EmitSignal(Button.SignalName.Pressed);
        }
        undo.EmitSignal(Button.SignalName.Pressed);
        Check(workspace.document.tracks.Count==before,"One undo removes the entire multi-person inference operation");
    }
}
