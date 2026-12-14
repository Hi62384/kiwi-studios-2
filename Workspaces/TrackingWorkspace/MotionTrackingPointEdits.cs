using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

public partial class MotionTrackingWorkspace
{
    private readonly SpinBox _featureLimit = new() { MinValue = 1, MaxValue = 64, Step = 1, Value = 18 };
    private int _featureDrawMode;
    private static bool TrackLocked(Settings track) => track.GetValueOrDefault("locked", false).AsBool();
    private static int SampleFlags(Sample sample) => (sample.Manual ? 1 : 0) | (sample.Lost ? 2 : 0) |
        (sample.Uncertain ? 4 : 0) | (sample.Estimated ? 8 : 0);

    private void InvalidateCameraSolve()
    {
        document.camera_samples.Clear();
        document.camera_original_samples.Clear();
        document.camera_original_points.Clear();
        document.metric_scale_known = false;
        document.calibration_report = new Settings();
        document.reconstructed_points.Clear();
    }

    private void CommitPointEdit(MotionTrackingDocument before, Settings track)
    {
        if (IsStaticTrack(track)) { Commit(before); return; }
        if (!IsLandmarkTrack(track))
        {
            document.planar_samples.Clear();
            document.planar_original_samples.Clear();
        }
        Commit(before, true);
    }

    // Overrides are sparse: retain only the original observations replaced
    // by a user edit, not an entire second copy of the track.
    internal static void ApplyPointOverride(Settings track, Sample authored, double tolerance)
    {
        if (!authored.Manual || !authored.Point.IsFinite() || !double.IsFinite(authored.Time)) return;
        var samples = ReadSamples(track).OrderBy(row => row.Time).ToList();
        int at = Nearest(samples, authored.Time, tolerance);
        double previousTime = at >= 0 ? samples[at].Time : authored.Time;
        var originals = track.GetValueOrDefault("point_originals", new Godot.Collections.Array<Settings>()).AsGodotArray<Settings>();
        var original = originals.FirstOrDefault(row => Math.Abs(row["time"].AsDouble()-previousTime) < .000001);
        if (original == null)
        {
            original = new Settings { ["time"] = authored.Time, ["has_original"] = at >= 0 };
            if (at >= 0)
            {
                var sample = samples[at];
                original["original_time"] = sample.Time; original["point"] = sample.Point;
                original["quality"] = sample.Quality; original["flags"] = SampleFlags(sample);
                original["fb_error"] = sample.ForwardBackwardError;
            }
            originals.Add(original);
        }
        else original["time"] = authored.Time;
        track["point_originals"] = originals;
        if (at >= 0) samples.RemoveAt(at);
        samples.RemoveAll(row => Math.Abs(row.Time-authored.Time)<.000001);
        samples.Add(authored);
        Store(track, samples);
    }

    internal static bool RestorePointOverride(Settings track, double time, double tolerance)
    {
        var samples = ReadSamples(track).OrderBy(row=>row.Time).ToList();
        int at = Nearest(samples,time,tolerance);
        if (at < 0 || !samples[at].Manual) return false;
        var originals = track.GetValueOrDefault("point_originals", new Godot.Collections.Array<Settings>()).AsGodotArray<Settings>();
        double stamp = samples[at].Time;
        var original = originals.FirstOrDefault(row=>Math.Abs(row["time"].AsDouble()-stamp)<.000001);
        samples.RemoveAt(at);
        if(original != null)
        {
            if(original.GetValueOrDefault("has_original",false).AsBool())
            {
                int flags=original["flags"].AsInt32();
                double originalTime=original["original_time"].AsDouble();
                samples.RemoveAll(row=>Math.Abs(row.Time-originalTime)<.000001);
                samples.Add(new Sample(originalTime,original["point"].AsVector2(),original["quality"].AsSingle(),
                    (flags&1)!=0,(flags&2)!=0,(flags&4)!=0,(flags&8)!=0,original.GetValueOrDefault("fb_error",-1f).AsSingle()));
            }
            originals.Remove(original);
        }
        track["point_originals"]=originals;
        Store(track,samples);
        return true;
    }

    internal static int InterpolateLostGap(Settings track, double time, double tolerance, double[] cuts)
    {
        var samples = ReadSamples(track).OrderBy(row=>row.Time).ToArray();
        int at = Nearest(samples,time,tolerance);
        if(at<0 || !samples[at].Lost) return 0;
        int a=at,b=at;
        while(a>0 && samples[a].Lost) a--;
        while(b+1<samples.Length && samples[b].Lost) b++;
        if(!samples[a].Observed || !samples[b].Observed || b<=a+1 ||
            !FootageShotCuts.SameShot(cuts,samples[a].Time,samples[b].Time)) return 0;
        double span=samples[b].Time-samples[a].Time;
        if(span<=0) return 0;
        for(int i=a+1;i<b;i++)
        {
            var point=samples[a].Point.Lerp(samples[b].Point,(float)((samples[i].Time-samples[a].Time)/span));
            ApplyPointOverride(track,new Sample(samples[i].Time,point,0,true,false,Estimated:true),.000001);
        }
        return b-a-1;
    }

    internal static void MergeTrackingResult(Settings track, List<Sample> existing, List<Sample> tracked, double[] frameTimes, double[] cuts)
    {
        if(tracked.Count==0)return;
        var anchors=ManualFrameAnchors(frameTimes,existing.Where(row=>row.Manual).ToArray(),cuts);
        var protectedTimes=anchors.Keys.Select(index=>frameTimes[index]).ToHashSet();
        double lower=tracked.Min(row=>row.Time), upper=tracked.Max(row=>row.Time);
        existing.RemoveAll(row=>!row.Manual && row.Time>=lower-.00001 && row.Time<=upper+.00001);
        var manualTimes=existing.Where(row=>row.Manual).Select(row=>row.Time).ToArray();
        foreach(var row in tracked)
            if(!protectedTimes.Contains(row.Time) && !manualTimes.Any(time=>Math.Abs(time-row.Time)<.00001))
                existing.Add(row);
        Store(track,existing);
    }

    private void OpenPointTools()
    {
        if(_work!=null || Current() is not { } track) return;
        var project=document;
        string id=track["id"].AsString();
        var dialog=new ConfirmationDialog { Title="Edit point track", OkButtonText="Apply" };
        AddChild(dialog);
        var rows=new VBoxContainer{CustomMinimumSize=new Vector2(360,0)}; dialog.AddChild(rows);
        var title=new LineEdit{Text=track.GetValueOrDefault("title","Point").AsString()}; Setting(rows,"Name",title);
        var group=new LineEdit{Text=track.GetValueOrDefault("track_group","").AsString(),PlaceholderText="Optional group"}; Setting(rows,"Group",group);
        var locked=new CheckButton{Text="Lock measurements",ButtonPressed=TrackLocked(track)};rows.AddChild(locked);
        var hidden=new CheckButton{Text="Hide unselected markers",ButtonPressed=track.GetValueOrDefault("hidden",false).AsBool()};rows.AddChild(hidden);
        var action=new OptionButton();
        foreach(string label in new[]{"Metadata only","Mark current observation lost","Clear current correction / restore original","Interpolate bounded lost gap","Split point at playhead"})
            action.AddItem(label);
        Setting(rows,"Operation",action);
        var hint=new Label{Text="Gap interpolation uses existing lost timestamps and observed endpoints in one shot. Estimates are excluded from camera and planar solves.",AutowrapMode=TextServer.AutowrapMode.WordSmart};rows.AddChild(hint);
        dialog.Confirmed+=()=>
        {
            if(document!=project || _work!=null || project.tracks.FirstOrDefault(t=>t["id"].AsString()==id) is not { } current)
            {dialog.QueueFree();return;}
            var before=project.Snapshot();
            if(title.Text.Trim().Length>0)current["title"]=title.Text.Trim();
            current["track_group"]=group.Text.Trim();current["locked"]=locked.ButtonPressed;current["hidden"]=hidden.ButtonPressed;
            bool changed=false;
            if(!locked.ButtonPressed)
            {
                var samples=ReadSamples(current).OrderBy(s=>s.Time).ToList();
                int at=Nearest(samples,project.cursor,.55/FrameRate());
                switch(action.Selected)
                {
                    case 1:
                        if(at>=0){ApplyPointOverride(current,samples[at] with {Manual=true,Lost=true,Uncertain=false,Estimated=false,Quality=0,ForwardBackwardError=-1},.000001);changed=true;}
                        break;
                    case 2: changed=RestorePointOverride(current,project.cursor,.55/FrameRate());break;
                    case 3: changed=InterpolateLostGap(current,project.cursor,.55/FrameRate(),project.shot_cuts)>0;break;
                    case 4:
                        if(!IsLandmarkTrack(current)&&FeatureTrackCount(project)<64)
                        {
                            var left=samples.Where(s=>s.Time<project.cursor).ToList();
                            var right=samples.Where(s=>s.Time>=project.cursor).ToList();
                            if(left.Count>0&&right.Count>0)
                            {
                                var split=current.Duplicate(true);
                                split["id"]=ActorData.new_id();split["title"]=current["title"].AsString()+" · continuation";
                                var original=current.GetValueOrDefault("point_originals",new Godot.Collections.Array<Settings>()).AsGodotArray<Settings>();
                                current["point_originals"]=new Godot.Collections.Array<Settings>(original.Where(row=>row["time"].AsDouble()<project.cursor));
                                split["point_originals"]=new Godot.Collections.Array<Settings>(original.Where(row=>row["time"].AsDouble()>=project.cursor));
                                Store(current,left);Store(split,right);project.tracks.Add(split);project.selected_track=split["id"].AsString();changed=true;
                            }
                        }
                        break;
                }
            }
            if(changed)CommitPointEdit(before,current);else Commit(before,true);
            _status.Text=action.Selected==0?"Track properties saved.":changed?"Point edit applied.":"No applicable observation or track interval at this time.";
            dialog.QueueFree();
        };
        dialog.Canceled+=dialog.QueueFree;dialog.CloseRequested+=dialog.QueueFree;dialog.PopupCentered();
    }

    internal static bool FeatureAllowed(Vector2 point, Rect2 region, Rect2[] excluded)
    {
        if(!point.IsFinite() || region.HasArea() && !region.HasPoint(point))return false;
        foreach(var rect in excluded)if(rect.HasArea() && rect.HasPoint(point))return false;
        return true;
    }

    internal static List<Sample> ReadCameraSamples(MotionTrackingDocument project, Settings track)
    {
        var exclusions=project.camera_exclusion_regions.ToArray();
        return ReadSamples(track).Select(sample=>!sample.Observed || !FeatureAllowed(sample.Point,default,exclusions)
            ? sample with {Lost=true}:sample).ToList();
    }

    private void OpenFeatureRegions()
    {
        if(_work!=null||_video.Count==0)return;
        var dialog=new ConfirmationDialog{Title="Feature regions",OkButtonText="Select operation"};
        AddChild(dialog);
        var rows=new VBoxContainer{CustomMinimumSize=new Vector2(340,0)};dialog.AddChild(rows);
        var action=new OptionButton();foreach(string item in new[]{"Draw feature detection region","Draw camera exclusion rectangle","Clear detection region","Clear camera exclusions"})action.AddItem(item);
        rows.AddChild(action);
        rows.AddChild(new Label{Text=$"Camera exclusions: {document.camera_exclusion_regions.Count}/32. Rectangles are in normalized source coordinates and limit automatic feature discovery and planar solving, or exclude moving points from camera solves.",AutowrapMode=TextServer.AutowrapMode.WordSmart});
        var project=document;
        dialog.Confirmed+=()=>
        {
            if(document==project&&_work==null)
            {
                if(action.Selected<2)
                {
                    _featureDrawMode=action.Selected+1;_canvas.CancelRegion();_canvas.DrawObjectRegion=true;
                    _playing=false;_play.Text="Play";_status.Text="Drag a rectangle on the footage.";
                }
                else
                {
                    var before=project.Snapshot();
                    if(action.Selected==2)project.feature_region=default;
                    else{project.camera_exclusion_regions=new();InvalidateCameraSolve();}
                    Commit(before,true);
                }
            }
            dialog.QueueFree();
        };
        dialog.Canceled+=dialog.QueueFree;dialog.CloseRequested+=dialog.QueueFree;dialog.PopupCentered();
    }

    private void FinishFeatureRegion(Rect2 rect)
    {
        int mode=_featureDrawMode;_featureDrawMode=0;
        if(_work!=null||!rect.HasArea()||!rect.Position.IsFinite()||!rect.Size.IsFinite())return;
        if(mode==2 && document.camera_exclusion_regions.Count>=32){_status.Text="Clear a region before adding more camera exclusions.";return;}
        var before=document.Snapshot();
        if(mode==1)document.feature_region=rect;
        else if(mode==2)
        {
            document.camera_exclusion_regions.Add(rect);
            InvalidateCameraSolve();
        }
        Commit(before,true);
        _status.Text=mode==1?"Feature / planar region saved.":"Camera exclusion saved. Solve the camera again to use the new mask.";
    }
}
