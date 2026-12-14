using Godot;
using System;
using System.Linq;
using Settings=Godot.Collections.Dictionary;

public partial class MotionTrackingTest
{
    private void CheckExpressionCurves()
    {
        using var anchor=new Settings{["id"]="face-anchor",["face_group"]="face",["face_expression_radius"]=3,["face_expression_strength"]=1f};
        float[] Scores(float value)=>Enumerable.Repeat(value,52).ToArray();
        var raw=new[]{new FootageFaceExpressions.Observation(0,.9f,Scores(.1f)),
            new FootageFaceExpressions.Observation(.1,.9f,Scores(.9f)),new FootageFaceExpressions.Observation(.2,.9f,Scores(.1f)),
            new FootageFaceExpressions.Observation(.3,0,null),new FootageFaceExpressions.Observation(.4,.9f,Scores(.8f)),
            new FootageFaceExpressions.Observation(.5,.9f,Scores(.2f)),new FootageFaceExpressions.Observation(.6,.9f,Scores(.9f))};
        MotionTrackingWorkspace.MergeFaceExpressions(anchor,0,.6,raw);
        var rows=anchor["face_expressions"].AsGodotArray<Settings>();
        var cuts=new[]{.55};
        Check(FaceExpressionCurves.Filter(rows,1,3,1,10,cuts)![25]<.9f&&
            FaceExpressionCurves.Raw(rows[1])![25]==.9f&&FaceExpressionCurves.Filter(rows,3,3,1,10,cuts)==null&&
            FaceExpressionCurves.Filter(rows,6,3,1,10,cuts)![25]==.9f,
            "Expression smoothing preserves original coefficients and stops at lost intervals and shot cuts");
        double? Map(double t)=>2+t*2;
        using var baked=FaceExpressionCurves.Bake(anchor,25,"Jaw",10,cuts,Map,1,4,.15,1,0,.001);
        Check(baked!=null&&baked.path.SequenceEqual(new[]{"model_shape_weights","Jaw"})&&
            Math.Abs(baked.sample(1.5).AsDouble()-.15)<1e-5&&Math.Abs(baked.sample(2.6).AsDouble()-.15)<1e-5&&
            Math.Abs(baked.sample(2.8).AsDouble()-FaceExpressionCurves.Filter(rows,4,3,1,10,cuts)![25])<1e-5,
            "Facial shape baking respects clip time mapping and restores the default through missing observations");
        using var actor=new ActorData{values=new Settings{["model_shape_weights"]=new Settings{["Jaw"]=.15,["Other"]=.37}}};
        if(baked!=null)actor.animation_tracks.Add(baked);
        using var sampled=ActorAnimation.sampled_values(actor,2.8);
        var weights=sampled["model_shape_weights"].AsGodotDictionary();
        Check(baked!=null&&Math.Abs(weights["Jaw"].AsDouble()-baked.sample(2.8).AsDouble())<1e-5&&
            Math.Abs(weights["Other"].AsDouble()-.37)<1e-5,"Baked coefficients drive the actual model shape-key property without changing unrelated weights");
        using var linear=new Settings{["face_expression_strength"]=0f};
        MotionTrackingWorkspace.MergeFaceExpressions(linear,0,1,Enumerable.Range(0,11)
            .Select(i=>new FootageFaceExpressions.Observation(i*.1,.95f,Scores(i/10f))).ToArray());
        using var reduced=FaceExpressionCurves.Bake(linear,25,"Jaw",10,Array.Empty<double>(),t=>t,0,1.2,0,1,0,.01);
        Check(reduced!=null&&reduced.keys.Count<=3&&Enumerable.Range(0,11).All(i=>Math.Abs(reduced.sample(i*.1).AsDouble()-i/10d)<=.01001),
            "Linear key reduction preserves facial coefficient error at every original observation");
        using var gap=new Settings();
        MotionTrackingWorkspace.MergeFaceExpressions(gap,0,1.1,new[]{
            new FootageFaceExpressions.Observation(0,.9f,Scores(.8f)),new FootageFaceExpressions.Observation(1,.9f,Scores(.2f)),
            new FootageFaceExpressions.Observation(1.1,.9f,Scores(.3f))});
        using var gapBaked=FaceExpressionCurves.Bake(gap,25,"Jaw",10,new[]{1.1},t=>t,0,2,.4,1,0,0,
            fallbackMap:t=>t,sourceEnd:1.15);
        Check(gapBaked!=null&&Math.Abs(gapBaked.sample(.6).AsDouble()-.4)<1e-6&&
            Math.Abs(gapBaked.sample(1.099).AsDouble()-.2)<1e-5&&
            Math.Abs(gapBaked.sample(1.15).AsDouble()-.4)<1e-6,
            "Expression baking restores defaults through implicit gaps and trimmed tails and steps across a cut without a fictitious frame");
        using var timeline=new ActorTimeline();
        using var target=new ActorData{id="tracked-character",display_name="Character",
            values=new Settings{["model_shape_weights"]=new Settings{["Jaw"]=.15,["Other"]=.37}}};
        var existing=new ActorAnimationTrack{path=new[]{"model_shape_weights","Other"},label="Authored"};
        existing.keys.Add(new ActorKeyframe{id="original",time=.2,value=.37});
        target.animation_tracks.Add(existing);timeline.actors.Add(target);
        timeline.clips.Add(new ActorClip{id="target-clip",actor_id=target.id,start_time=2,duration=3,source_offset=.5,playback_speed=2});
        var mapped=SceneTabsOperations.BakeTrackedExpressionChannels(timeline,target,anchor,cuts,10,t=>2+t,
            t=>t>=0&&t<.65,.65,new[]{(25,"Jaw"),(9,"Other")},1,0,.01);
        Check(mapped.Added==1&&mapped.Protected==1&&target.animation_tracks.Count==2&&
            target.animation_track(new[]{"model_shape_weights","Other"})?.keys[0].id=="original"&&
            Math.Abs(target.animation_track(new[]{"model_shape_weights","Jaw"})!.sample(.5+2*.3).AsDouble()-.15)<1e-5,
            "Scene handoff applies retimed expression keys while protecting a preexisting animation channel");
        timeline.history.Undo();
        Check(target.animation_tracks.Count==1&&target.animation_tracks[0].keys[0].id=="original",
            "Undo removes only the expression bake");
        timeline.history.Redo();
        Check(target.animation_tracks.Count==2&&target.animation_track(new[]{"model_shape_weights","Jaw"})!=null,
            "Redo restores the baked expression curve in one transaction");
        using var doc=new MotionTrackingDocument();
        anchor["title"]="Face";anchor["face_joint"]=4;anchor["times"]=Array.Empty<double>();anchor["points"]=Array.Empty<Vector2>();doc.tracks.Add(anchor);
        using var body=new Settings{["id"]="nose-id",["title"]="Nose",["body_group"]="body",["body_joint"]=0,["times"]=Array.Empty<double>(),["points"]=Array.Empty<Vector2>()};
        doc.tracks.Add(body);doc.source_frame_rate=10;doc.shot_cuts=cuts;
        using var json=System.Text.Json.JsonDocument.Parse(MotionTrackingWorkspace.ExportTrackingJson(doc));
        var face=json.RootElement.GetProperty("face_expressions")[0];
        var skeleton=json.RootElement.GetProperty("body_skeletons")[0];
        Check(face.GetProperty("samples")[1].GetProperty("coefficients")[25].GetSingle()==.9f&&
            face.GetProperty("samples")[1].GetProperty("smoothed_coefficients")[25].GetSingle()<.9f&&
            skeleton.GetProperty("topology").GetString()=="COCO_17"&&skeleton.GetProperty("joints")[0].GetProperty("track_id").GetString()=="nose-id"&&
            skeleton.GetProperty("joints")[1].GetProperty("track_id").ValueKind==System.Text.Json.JsonValueKind.Null,
            "Tracking export preserves raw/filtered expressions and a stable-ID 2D skeleton mapping without fabricating missing joints");
    }
}
