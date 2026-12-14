using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

public partial class MotionTrackingWorkspace
{

    private static bool IsLandmarkTrack(Settings track) => track.ContainsKey("body_group") || track.ContainsKey("face_group");
    private static int FeatureTrackCount(MotionTrackingDocument project) => project.tracks.Count(track => !IsLandmarkTrack(track));
    private static int LandmarkTrackCount(MotionTrackingDocument project) => project.tracks.Count(IsLandmarkTrack);
    private void OpenMultiPose()
    {
        if (_work != null || _video.Count == 0) return;
        var project = document;
        var dialog = new ConfirmationDialog { Title = "Automatic people tracking", OkButtonText = "Track from playhead" };
        AddChild(dialog);
        var rows = new VBoxContainer { CustomMinimumSize = new Vector2(390,0) }; dialog.AddChild(rows);
        string model = TrackingLocalModels.Resolve("people");
        var choose = new Button { Text = model.Length > 0 ? model.GetFile() : "Choose local MoveNet MultiPose ONNX…" }; rows.AddChild(choose);
        dialog.GetOkButton().Disabled = model.Length == 0;
        choose.Pressed += () =>
        {
            var picker = new FileDialog { Title = "Choose a MultiPose ONNX model", FileMode = FileDialog.FileModeEnum.OpenFile,
                Access = FileDialog.AccessEnum.Filesystem, Filters = new[] { "*.onnx ; ONNX model" } };
            dialog.AddChild(picker);
            picker.FileSelected += path => { model = path; choose.Text = path.GetFile(); dialog.GetOkButton().Disabled = false; picker.QueueFree(); };
            picker.Canceled += picker.QueueFree; picker.CloseRequested += picker.QueueFree; picker.PopupCenteredRatio(.65f);
        };
        var max = new SpinBox { MinValue=1,MaxValue=6,Step=1,Value=4 }; Setting(rows,"Maximum people",max);
        var confidence = new SpinBox { MinValue=.1,MaxValue=.95,Step=.01,Value=.35 }; Setting(rows,"Minimum confidence",confidence);
        var sessions = new OptionButton(); sessions.AddItem("New people session"); sessions.SetItemMetadata(0,"");
        foreach (string id in project.tracks.Select(t=>t.GetValueOrDefault("body_session","").AsString()).Where(s=>s.Length>0).Distinct())
        { int n=sessions.ItemCount; sessions.AddItem("Continue "+id[..Math.Min(8,id.Length)]); sessions.SetItemMetadata(n,id); }
        rows.AddChild(sessions);
        var direction = LandmarkDirectionControl(rows);
        rows.AddChild(new Label { Text="Uses local model inference. Ambiguous identities are marked lost rather than switched." , AutowrapMode=TextServer.AutowrapMode.WordSmart });
        dialog.Confirmed += () => { if(document==project&&_work==null&&model.Length>0) { TrackingLocalModels.Remember("people",model); _=TrackPeopleAsync(model,(int)max.Value,(float)confidence.Value,sessions.GetItemMetadata(sessions.Selected).AsString(), direction.Selected == 1 ? -1 : 1); } dialog.QueueFree(); };
        dialog.Canceled += dialog.QueueFree; dialog.CloseRequested += dialog.QueueFree; dialog.PopupCentered();
    }

    internal async Task TrackPeopleAsync(string model,int maximum,float confidence,string session="",int direction=1)
    {
        if(_work!=null||_video.Count==0||direction is not (-1 or 1))return;
        var project=document; var cuts=(double[])project.shot_cuts.Clone(); double cursor=project.cursor;
        double fps=FrameRate();
        var dimensions=DecodeDimensions(); float scale=Math.Min(1,640f/Math.Max(dimensions.X,dimensions.Y));
        int w=Math.Max(11,(int)Math.Round(dimensions.X*scale)),h=Math.Max(11,(int)Math.Round(dimensions.Y*scale));
        int limit=Math.Min(FootageTrackingDecode.FrameLimit,FootageTrackingDecode.MemoryBudget/(w*h*3));
        var (from,to,_) = LandmarkWindow(cursor,Duration(),fps,_span.Value,limit,cuts,direction);
        if(to<=from)return;
        var seeds=new List<FootageMultiPose.Subject>();
        if (session.Length > 0 && project.tracks.Any(t => t.GetValueOrDefault("body_session","").AsString()==session && TrackLocked(t)))
        { _status.Text="Unlock the subject tracks before continuing this session."; return; }
        if(session.Length>0)
        {
            var restored = RestorePeopleSeeds(project, session, cuts, cursor, fps,direction);
            if (restored == null || restored.Count == 0)
            { _status.Text="Cannot continue all subjects in this shot; choose a frame with reliable joints or start a new session."; return; }
            seeds = restored;
        }
        maximum=Math.Clamp(maximum,1,6);
        if(seeds.Count>maximum){_status.Text="Increase maximum people to retain every subject in the session.";return;}
        if(LandmarkTrackCount(project)+(maximum-seeds.Count)*17>256){_status.Text="Free landmark track slots or lower maximum people.";return;}
        using var operation=new CancellationTokenSource(); _work=operation; _forward.Disabled=_backward.Disabled=true;_stop.Disabled=false;
        _playing=false;_play.Text="Play";CancelPreview();_status.Text="Tracking people locally…";
        try
        {
            string ffmpeg=ActorVideo.executable("ffmpeg"),path=ProjectSettings.GlobalizePath(project.footage);
            var source=await DecodeLandmarkWindow(ffmpeg,path,w,h,from,to,cursor,fps,limit,cuts,direction,operation.Token);
            if(document!=project||_work!=operation)return;
            double seedTime = seeds.Select(s => direction * s.LastTime).DefaultIfEmpty(double.NegativeInfinity).Max();
            source.RemoveAll(f=>direction * f.Seconds < seedTime - 1e-5);
            if(source.Count==0)return;
            var subjects=await Task.Run(()=>FootageMultiPose.Analyze(model,source,w,h,Math.Clamp(confidence,.1f,.95f),maximum,operation.Token,seeds,direction),operation.Token);
            if(document!=project||_work!=operation)return;
            if(subjects.Count==0){_status.Text="No reliable people found.";return;}
            var before=project.Snapshot();
            StorePeople(project,subjects,session.Length==0?ActorData.new_id():session,cuts,direction);
            project.cursor=source[0].Seconds;
            _status.Text=$"Tracked {subjects.Count} people over {source.Count} source frames. Ambiguous matches are flagged.";
            Commit(before,true);
        }
        catch(OperationCanceledException){}
        catch(Exception error){if(_work==operation&&IsInsideTree())_status.Text=error.Message;}
        finally{if(_work==operation&&IsInsideTree()){_work=null;SchedulePreview();Refresh();}}
    }
    internal static List<FootageMultiPose.Subject>? RestorePeopleSeeds(MotionTrackingDocument project,
        string session, double[] cuts, double cursor, double fps,int direction=1)
    {
        if (direction is not (-1 or 1) || string.IsNullOrEmpty(session) || !double.IsFinite(cursor) || !double.IsFinite(fps) || fps <= 0) return null;
        var seeds = new List<FootageMultiPose.Subject>();
        var groups = project.tracks.Where(t => t.GetValueOrDefault("body_session", "").AsString() == session)
            .GroupBy(t => t.GetValueOrDefault("body_group", "").AsString());
        foreach (var group in groups)
        {
            if (string.IsNullOrEmpty(group.Key)) return null;
            var byJoint = group.GroupBy(t => t.GetValueOrDefault("body_joint", -1).AsInt32())
                .ToDictionary(g => g.Key, g => ReadSamples(g.First()).OrderBy(s => s.Time).ToArray());
            double time = direction * byJoint.Values.SelectMany(s => s).Where(s => s.Observed &&
                direction * (s.Time - cursor) <= .5 / fps && FootageShotCuts.SameShot(cuts, cursor, s.Time))
                .Select(s => direction * s.Time).DefaultIfEmpty(double.NaN).Max();
            if (!double.IsFinite(time)) return null;
            var joints = new Sample[17];
            for (int j = 0; j < 17; j++)
            {
                // Find the nearest sample INCLUDING lost observations: do
                // not replace an explicitly lost joint with a neighbor.
                int nearest = byJoint.TryGetValue(j, out var samples) ? Nearest(samples, time, .55 / fps) : -1;
                var near = nearest >= 0 ? samples![nearest] : default;
                joints[j] = nearest >= 0 && near.Observed && near.Quality > 0 &&
                    FootageShotCuts.SameShot(cuts, time, near.Time) ? near : new Sample(time, Vector2.Zero, 0, false, true);
            }
            var valid = joints.Where(j => j.Observed).Select(j => j.Point).ToArray();
            if (valid.Length < 4) return null;
            var lo = valid.Aggregate((a,b) => a.Min(b)); var hi = valid.Aggregate((a,b) => a.Max(b));
            var box = new Rect2(lo, hi - lo).Grow(.025f).Intersection(new Rect2(Vector2.Zero, Vector2.One));
            if (!box.HasArea()) return null;
            var subject = new FootageMultiPose.Subject(new FootageMultiPose.Detection(box, joints, 1,
                new Vector3(-1, -1, -1)), time) { Group = group.Key };
            var checkpoint = group.FirstOrDefault(t => t.GetValueOrDefault("body_joint", -1).AsInt32() == 0);
            if (checkpoint != null)
                foreach (string key in direction > 0 ? new[]{"body_association","body_association_reverse"} : new[]{"body_association_reverse","body_association"})
                    if (checkpoint.TryGetValue(key, out var association) && association.VariantType == Variant.Type.Dictionary &&
                        subject.RestoreAssociation(association.AsGodotDictionary())) break;
            seeds.Add(subject);
        }
        return seeds;
    }

    internal static void StorePeople(MotionTrackingDocument project,List<FootageMultiPose.Subject> subjects,string session,double[] cuts,int direction=1)
    {
        foreach(var subject in subjects)
        {
            if(subject.Joints[0].Count==0)continue;
            string group=subject.Group.Length>0?subject.Group:ActorData.new_id();
            var existing=project.tracks.Where(t=>t.GetValueOrDefault("body_group","").AsString()==group)
                .GroupBy(t=>t.GetValueOrDefault("body_joint",-1).AsInt32()).ToDictionary(g=>g.Key,g=>g.First());
            int suffix=1;while(project.tracks.Any(t=>t.GetValueOrDefault("body_title","").AsString()==$"Person {suffix}"))suffix++;
            string title=existing.Count>0?existing.Values.First().GetValueOrDefault("body_title","Person").AsString():$"Person {suffix}";
            var times=subject.Joints[0].Select(s=>s.Time).OrderBy(t=>t).ToArray();
            for(int j=0;j<17;j++)
            {
                bool has=existing.TryGetValue(j,out var track);
                track??=new Settings{["id"]=ActorData.new_id(),["title"]=title+" · "+FootageBodyLandmarks.Names[j],
                    ["body_group"]=group,["body_joint"]=j,["body_title"]=title,["body_session"]=session,["exclude_camera"]=true};
                var history=ReadSamples(track);
                history.RemoveAll(s=>!s.Manual&&s.Time>=times[0]-1e-5&&s.Time<=times[^1]+1e-5);
                var anchors=ManualFrameAnchors(times,history.Where(s=>s.Manual).ToArray(),cuts);
                history.AddRange(subject.Joints[j].OrderBy(s=>s.Time).Where((s,i)=>!anchors.ContainsKey(i)));Store(track,history);
                if(!has)project.tracks.Add(track);
                if(j==0)
                {
                    project.selected_track=track["id"].AsString();
                    string key=direction>0?"body_association":"body_association_reverse";
                    double previous = double.NaN;
                    if (track.TryGetValue(key, out var checkpoint) && checkpoint.VariantType == Variant.Type.Dictionary)
                        previous = checkpoint.AsGodotDictionary().GetValueOrDefault("time", double.NaN).AsDouble();
                    // Keep independent directional endpoints; the joint fingerprint
                    // rejects stale evidence after an edit.
                    if (!double.IsFinite(previous) || direction*(subject.LastTime-previous)>=-1e-5)
                        track[key] = subject.AssociationCheckpoint();
                }
            }
        }
    }
}
