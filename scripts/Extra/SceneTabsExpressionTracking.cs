using Godot;
using System;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

public partial class SceneTabsOperations
{
    private static void OpenTrackedExpressionMapping(ActorTimelineEditor editor,Settings anchor,double[] cuts,double fps,
        Func<double,double> onTimeline,Func<double,bool> inside,double sourceEnd)
    {
        var model=editor.model;
        var targets=model.actors.Where(actor=>model.clip_for_actor_id(actor.id)!=null&&
            ActorInspectorOperations.model_shape_values(actor).Count>0).ToArray();
        if(targets.Length==0)
        {
            var warning=new AcceptDialog{Title="Facial expression mapping",DialogText="This scene has no model actors with shape keys. Add a compatible character model first."};
            editor.AddChild(warning);warning.Confirmed+=warning.QueueFree;warning.CloseRequested+=warning.QueueFree;warning.PopupCentered();return;
        }
        var dialog=new ConfirmationDialog{Title="Bake tracked expressions",OkButtonText="Bake animation"};
        editor.AddChild(dialog);
        var rows=new VBoxContainer{CustomMinimumSize=new Vector2(430,0)};dialog.AddChild(rows);
        var actorPicker=new OptionButton();foreach(var actor in targets)actorPicker.AddItem(actor.display_name);
        rows.AddChild(actorPicker);
        var source=new OptionButton();source.AddItem("All exact matching channels");
        foreach(string name in FootageFaceExpressions.Names.Skip(1))source.AddItem(name);
        rows.AddChild(source);
        var shape=new OptionButton();rows.AddChild(shape);
        var gain=new SpinBox{MinValue=0,MaxValue=3,Step=.05,Value=1,Prefix="Gain "};rows.AddChild(gain);
        var offset=new SpinBox{MinValue=-1,MaxValue=1,Step=.05,Value=0,Prefix="Offset "};rows.AddChild(offset);
        var tolerance=new SpinBox{MinValue=0,MaxValue=.1,Step=.001,Value=.01,Prefix="Maximum key error "};rows.AddChild(tolerance);
        var status=new Label{AutowrapMode=TextServer.AutowrapMode.WordSmart};rows.AddChild(status);
        string[] shapes=Array.Empty<string>();
        void Refresh()
        {
            if(actorPicker.Selected<0)return;
            var actor=targets[actorPicker.Selected];var weights=ActorInspectorOperations.model_shape_values(actor);
            shapes=weights.Keys.Select(k=>k.AsString()).Where(s=>s.Length>0).OrderBy(s=>s).ToArray();
            shape.Clear();foreach(string name in shapes)shape.AddItem(name);
            shape.Disabled=source.Selected==0;
            if(source.Selected>0)
            {
                int at=Array.IndexOf(shapes,FootageFaceExpressions.Names[source.Selected]);
                if(at>=0)shape.Select(at);
            }
            status.Text="The selected actor's existing animation channels are protected. Missing observations use its original default weight. Source data stays unchanged.";
        }
        actorPicker.ItemSelected+=_=>Refresh();source.ItemSelected+=_=>Refresh();Refresh();
        dialog.Confirmed+=()=>
        {
            if(!GodotObject.IsInstanceValid(editor)||editor.model!=model||actorPicker.Selected<0){dialog.QueueFree();return;}
            var actor=targets[actorPicker.Selected];
            if(model.actor_for_id(actor.id)!=actor||model.clip_for_actor_id(actor.id) is not { } clip||
                !double.IsFinite(clip.playback_speed)||clip.playback_speed<=0){dialog.QueueFree();return;}
            var weights=ActorInspectorOperations.model_shape_values(actor);
            var mappings=source.Selected==0?
                Enumerable.Range(1,FootageFaceExpressions.Names.Length-1).Select(i=>(Channel:i,Shape:FootageFaceExpressions.Names[i]))
                    .Where(m=>weights.ContainsKey(m.Shape)).ToArray():
                shape.Selected>=0&&shape.Selected<shapes.Length?new[]{(Channel:source.Selected,Shape:shapes[shape.Selected])}:
                    Array.Empty<(int Channel,string Shape)>();
            var (added,protectedCount)=BakeTrackedExpressionChannels(model,actor,anchor,cuts,fps,onTimeline,inside,
                sourceEnd,mappings,gain.Value,offset.Value,tolerance.Value);
            var message=new AcceptDialog{Title="Facial expression mapping",DialogText=$"Baked {added} shape-key curves. Protected {protectedCount} existing animated channels. "+
                (added==0?"Choose an overlapping clip and an unanimated compatible shape key.":"Use the scene timeline to edit or undo the new keys.")};
            editor.AddChild(message);message.Confirmed+=message.QueueFree;message.CloseRequested+=message.QueueFree;message.PopupCentered();
            dialog.QueueFree();
        };
        dialog.Canceled+=dialog.QueueFree;dialog.CloseRequested+=dialog.QueueFree;dialog.PopupCentered();
    }

    internal static (int Added,int Protected) BakeTrackedExpressionChannels(ActorTimeline model,ActorData actor,
        Settings anchor,double[] cuts,double fps,Func<double,double> onTimeline,Func<double,bool> inside,double sourceEnd,
        (int Channel,string Shape)[] mappings,double gain,double offset,double tolerance)
    {
        if(model.actor_for_id(actor.id)!=actor||model.clip_for_actor_id(actor.id) is not { } clip||
            !double.IsFinite(clip.playback_speed)||clip.playback_speed<=0)return(0,0);
        var weights=ActorInspectorOperations.model_shape_values(actor);
        var before=model.animation_snapshot(actor);var after=model.animation_snapshot(actor);
        int added=0,protectedCount=0;
        // One filtered array shared by every channel, rather than repeating
        // 52-channel filtering for each individual destination shape key.
        var prepared=FaceExpressionCurves.Prepare(anchor,fps,cuts);
        double? Map(double time)
        {
            if(!inside(time))return null;
            double t=onTimeline(time);
            return double.IsFinite(t)&&clip.contains_time(t)?clip.local_time(t):null;
        }
        double? FallbackMap(double time)
        {
            double t=onTimeline(time);
            return double.IsFinite(t)&&clip.contains_time(t)?clip.local_time(t):null;
        }
        foreach(var mapping in mappings)
        {
            string[] path={"model_shape_weights",mapping.Shape};
            if(after.Any(t=>t.path.SequenceEqual(path)&&t.keys.Count>0)){protectedCount++;continue;}
            if(!weights.TryGetValue(mapping.Shape,out var value))continue;
            var track=FaceExpressionCurves.Bake(anchor,mapping.Channel,mapping.Shape,fps,cuts,Map,
                clip.local_time(clip.start_time),clip.local_time(clip.start_time+clip.duration),
                value.AsDouble(),gain,offset,tolerance,prepared,FallbackMap,sourceEnd);
            if(track==null)continue;
            for(int i=after.Count-1;i>=0;i--)if(after[i].path.SequenceEqual(path))after.RemoveAt(i);
            after.Add(track);added++;
        }
        if(added>0)model.commit_animation_edit(actor,before,after,"Bake tracked facial expressions");
        return(added,protectedCount);
    }
}
