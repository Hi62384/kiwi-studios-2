using Godot;
using System;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

public partial class MotionTrackingWorkspace
{
    internal static Settings? FindExpressionTrack(MotionTrackingDocument project,string group) =>
        string.IsNullOrEmpty(group)?null:project.tracks.FirstOrDefault(track=>track.ContainsKey("face_expressions")&&
            track.GetValueOrDefault("face_group","").AsString()==group);

    private void OpenExpressionCurves()
    {
        if(_work!=null)return;
        string group=Current()?.GetValueOrDefault("face_group","").AsString()??"";
        var project=document;var anchor=FindExpressionTrack(project,group);
        if(anchor==null){_status.Text="Select a face with captured expression channels first.";return;}
        string anchorId=anchor.GetValueOrDefault("id","").AsString();
        var samples=anchor["face_expressions"].AsGodotArray<Settings>();
        if(samples.Count==0){_status.Text="No expression observations.";return;}
        var dialog=new ConfirmationDialog{Title="Facial expression curves",OkButtonText="Save smoothing"};
        AddChild(dialog);
        var rows=new VBoxContainer{CustomMinimumSize=new Vector2(440,0)};dialog.AddChild(rows);
        var channel=new OptionButton();foreach(string name in FootageFaceExpressions.Names)channel.AddItem(name);
        channel.Select(25);Setting(rows,"Channel",channel);
        var scrub=new HSlider{MinValue=0,MaxValue=samples.Count-1,Step=1,Value=Math.Max(0,FaceExpressionCurves.Nearest(samples,project.cursor))};
        Setting(rows,"Observation",scrub);
        var radius=new SpinBox{MinValue=1,MaxValue=12,Step=1,Value=FaceExpressionCurves.Radius(anchor)};
        var strength=new SpinBox{MinValue=0,MaxValue=1,Step=.05,Value=FaceExpressionCurves.Strength(anchor)};
        Setting(rows,"Smoothing neighbors",radius);Setting(rows,"Strength",strength);
        var result=new Label{AutowrapMode=TextServer.AutowrapMode.WordSmart};rows.AddChild(result);
        var graph=new ExpressionCurvePreview{CustomMinimumSize=new Vector2(440,112)};rows.AddChild(graph);
        var hint=new Label{Text="The teal curve is filtered; gray is the original. Gaps and shot cuts are retained. Baking uses a separate actor animation track.",
            AutowrapMode=TextServer.AutowrapMode.WordSmart};rows.AddChild(hint);
        var bake=new Button{Text="Map to character shape keys…"};rows.AddChild(bake);
        bool editable=!TrackLocked(anchor);
        radius.Editable=strength.Editable=editable;dialog.GetOkButton().Disabled=!editable;
        double fps=FrameRate();
        void RefreshCurve()
        {
            int at=Math.Clamp((int)scrub.Value,0,samples.Count-1),id=Math.Max(0,channel.Selected);
            var raw=FaceExpressionCurves.Raw(samples[at]);
            var filtered=FaceExpressionCurves.Filter(samples,at,(int)radius.Value,(float)strength.Value,fps,project.shot_cuts);
            result.Text=$"{FaceExpressionCurves.Time(samples[at]):F4} s · "+
                (raw==null||filtered==null?"Lost / no measurement":$"Original {raw[id]:F3} · Filtered {filtered[id]:F3}");
            int first=Math.Max(0,at-60),last=Math.Min(samples.Count-1,at+60);
            graph.Points=Enumerable.Range(first,last-first+1).Select(i=>
            {
                var a=FaceExpressionCurves.Raw(samples[i]);
                var b=FaceExpressionCurves.Filter(samples,i,(int)radius.Value,(float)strength.Value,fps,project.shot_cuts);
                return (FaceExpressionCurves.Time(samples[i]),a==null?float.NaN:a[id],b==null?float.NaN:b[id]);
            }).ToArray();
            graph.Cursor=FaceExpressionCurves.Time(samples[at]);graph.MaxGap=2.5*FaceExpressionCurves.Interval(fps);
            graph.Cuts=project.shot_cuts;graph.QueueRedraw();
        }
        channel.ItemSelected+=_=>RefreshCurve();scrub.ValueChanged+=_=>RefreshCurve();
        radius.ValueChanged+=_=>RefreshCurve();strength.ValueChanged+=_=>RefreshCurve();
        bool Save()
        {
            if(document!=project||_work!=null||FindExpressionTrack(project,group) is not { } current||
                current.GetValueOrDefault("id","").AsString()!=anchorId)return false;
            if(editable&&!TrackLocked(current)&&
                (FaceExpressionCurves.Radius(current)!=(int)radius.Value||Math.Abs(FaceExpressionCurves.Strength(current)-strength.Value)>1e-6))
            {
                var before=project.Snapshot();
                current["face_expression_radius"]=(int)radius.Value;current["face_expression_strength"]=strength.Value;
                Commit(before,true);
            }
            return true;
        }
        dialog.Confirmed+=()=>{Save();dialog.QueueFree();};
        bake.Pressed+=()=>{if(Save()){dialog.QueueFree();EmitSignal(SignalName.use_track_in_scene,project,"::expressions::"+group);}else dialog.QueueFree();};
        dialog.Canceled+=dialog.QueueFree;dialog.CloseRequested+=dialog.QueueFree;
        RefreshCurve();dialog.PopupCentered();
    }
}

internal partial class ExpressionCurvePreview : Control
{
    internal (double Time,float Raw,float Filtered)[] Points=Array.Empty<(double,float,float)>();
    internal double Cursor,MaxGap;
    internal double[] Cuts=Array.Empty<double>();
    public override void _Draw()
    {
        DrawRect(new Rect2(Vector2.Zero,Size),new Color("14202b"));
        if(Points.Length<1)return;
        double first=Points[0].Time,span=Math.Max(1e-6,Points[^1].Time-first);
        Vector2 Map(double t,float v)=>new((float)((t-first)/span)*Size.X,(1-Math.Clamp(v,0,1))*Size.Y);
        for(int i=1;i<Points.Length;i++)
        {
            var a=Points[i-1];var b=Points[i];
            if(!FootageShotCuts.SameShot(Cuts,a.Time,b.Time)||b.Time-a.Time>MaxGap)continue;
            if(float.IsFinite(a.Raw)&&float.IsFinite(b.Raw))DrawLine(Map(a.Time,a.Raw),Map(b.Time,b.Raw),new Color("81909e"),1,true);
            if(float.IsFinite(a.Filtered)&&float.IsFinite(b.Filtered))DrawLine(Map(a.Time,a.Filtered),Map(b.Time,b.Filtered),new Color("53dfcd"),2,true);
        }
        float x=Map(Cursor,0).X;
        DrawLine(new Vector2(x,0),new Vector2(x,Size.Y),new Color("f2c97a"),1);
    }
}
