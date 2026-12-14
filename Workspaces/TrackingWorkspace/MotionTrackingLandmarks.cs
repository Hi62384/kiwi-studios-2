using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

public partial class MotionTrackingWorkspace
{


    private static OptionButton LandmarkDirectionControl(VBoxContainer rows)
    {
        var direction = new OptionButton();
        direction.AddItem("Forward from playhead");
        direction.AddItem("Backward from playhead");
        direction.Select(0);
        Setting(rows,"Tracking direction",direction);
        return direction;
    }

    internal static (double From,double To,bool Cut) LandmarkWindow(double cursor,double duration,double fps,double range,int limit,double[] cuts,int direction)
    {
        var shot = FootageShotCuts.Bounds(cuts,cursor);
        // Reserve a few frames for variable presentation intervals.
        double span = Math.Min(range,Math.Max(1.05/fps,(limit-3)/fps));
        double from = direction>0 ? Math.Max(Math.Max(0,shot.Start),cursor-.5/fps) : cursor+.5/fps-span;
        double to = direction>0 ? from+span : cursor+.5/fps;
        bool cut = direction>0 ? to>=shot.End : from<=shot.Start;
        return (Math.Max(Math.Max(0,shot.Start),from),Math.Min(Math.Min(duration,shot.End),to),cut);
    }

    private static async Task<List<FootageTrackingDecode.TimedPixels>> DecodeLandmarkWindow(string decoder,string path,
        int width,int height,double from,double to,double cursor,double fps,int limit,double[] cuts,int direction,CancellationToken token)
    {
        // An earliest-first bounded decode of VFR footage can fill up
        // before the requested backward anchor. Retry a shorter interval.
        for(int attempt=0;attempt<4;attempt++)
        {
            var frames=await FootageTrackingDecode.ReadRgb(decoder,path,width,height,from,to,token,lowResource:true);
            bool truncated=direction<0&&frames.Count>=limit&&frames[^1].Seconds<cursor-1/fps;
            if(!truncated)
            {
                frames.RemoveAll(f=>!FootageShotCuts.SameShot(cuts,cursor,f.Seconds));
                if(direction<0)frames.Reverse();
                return frames;
            }
            frames.Clear();
            from+=(to-from)*.5;
        }
        throw new InvalidOperationException("The bounded backward decode could not reach the playhead. Reduce the tracking range.");
    }

    private void OpenLandmarks(bool face)
    {
        if (_work != null || _video.Count == 0)
        {
            _status.Text = "Open footage and finish the current tracking operation.";
            return;
        }
        var project = document;
        var selected = project.ObjectTrack();
        var bodyGroups = LandmarkGroups(project, "body").ToArray();
        if (face && selected?.region.HasArea() != true && bodyGroups.Length == 0)
        {
            _status.Text = "Track a person or draw a face region with Object Tracking first.";
            return;
        }
        string kind = face ? "face" : "body";
        string modelType = face ? "OpenVINO 35-point facial landmark" : "MoveNet SinglePose";
        var dialog = new ConfirmationDialog { Title = face ? "Face landmarks" : "Body landmarks", OkButtonText = "Track from playhead" };
        AddChild(dialog);
        var rows = new VBoxContainer { CustomMinimumSize = new Vector2(340, 0) };
        dialog.AddChild(rows);
        string model = TrackingLocalModels.Resolve(face ? "face" : "body");
        var pick = new Button { Text = model.Length > 0 ? model.GetFile() : $"Choose {modelType} ONNX model…" };
        rows.AddChild(pick);
        dialog.GetOkButton().Disabled = model.Length == 0;
        pick.Pressed += () =>
        {
            var picker = new FileDialog { Title = $"Choose a local {modelType} model", FileMode = FileDialog.FileModeEnum.OpenFile,
                Access = FileDialog.AccessEnum.Filesystem, Filters = new[] { "*.onnx ; ONNX model" } };
            dialog.AddChild(picker);
            picker.FileSelected += path =>
            {
                model = path;
                pick.Text = path.GetFile();
                dialog.GetOkButton().Disabled = false;
                picker.QueueFree();
            };
            picker.Canceled += picker.QueueFree;
            picker.CloseRequested += picker.QueueFree;
            picker.PopupCenteredRatio(.65f);
        };
        var groups = new OptionButton();
        groups.AddItem("New subject");
        groups.SetItemMetadata(0, "");
        groups.Select(0);
        var active = Current()?.GetValueOrDefault(kind + "_group", "").AsString() ?? "";
        foreach (var group in LandmarkGroups(project, kind))
        {
            int index = groups.ItemCount;
            groups.AddItem("Update " + group.Title);
            groups.SetItemMetadata(index, group.Id);
            if (group.Id == active) groups.Select(index);
        }
        rows.AddChild(groups);
        var direction = LandmarkDirectionControl(rows);
        var selectedRegion = selected?.region;
        Rect2 frame = new(Vector2.Zero, Vector2.One);
        var region = selectedRegion is { } box ? box.Intersection(frame) : default;
        SpinBox? cutoff = null;
        CheckButton? useRegion = null;
        if (!face)
        {
            cutoff = new SpinBox { MinValue = .05, MaxValue = 1, Step = .01, Value = .35 };
            Setting(rows, "Minimum confidence", cutoff);
            useRegion = new CheckButton { Text = "Follow selected object's region", Disabled = !region.HasArea(),
                TooltipText = "Track the subject with Object Tracking first to follow it through the shot." };
            rows.AddChild(useRegion);
        }
        string headModel = TrackingLocalModels.Resolve("head");
        string meshModel = "", expressionModel = "";
        CheckButton? expressions = null;
        OptionButton? faceSource = null;
        if (face)
        {
            faceSource = new OptionButton();
            if (region.HasArea())
            {
                faceSource.AddItem("Object region · " + selected!.title);
                faceSource.SetItemMetadata(0, "");
            }
            string activeBody = Current()?.GetValueOrDefault("body_group", "").AsString() ?? "";
            foreach (var body in bodyGroups)
            {
                int index = faceSource.ItemCount;
                faceSource.AddItem("Head from " + body.Title);
                faceSource.SetItemMetadata(index, body.Id);
                if (body.Id == activeBody) faceSource.Select(index);
            }
            if (faceSource.Selected < 0) faceSource.Select(0);
            Setting(rows, "Face region source", faceSource);
            rows.AddChild(new Label { Text = "Body-guided crops use visible head joints and retain gaps when the subject is lost.",
                AutowrapMode = TextServer.AutowrapMode.WordSmart });
            expressions = new CheckButton { Text = "Capture 52 learned facial blendshapes (optional)" };
            rows.AddChild(expressions);
            meshModel = TrackingLocalModels.Resolve("face_mesh");
            expressionModel = TrackingLocalModels.Resolve("face_blendshapes");
            void ExpressionPicker(string role, string label, Func<string> get, Action<string> set)
            {
                var button = new Button { Text = get().Length > 0 ? get().GetFile() : label };
                rows.AddChild(button);
                button.Pressed += () =>
                {
                    var file = new FileDialog { Title = label, FileMode = FileDialog.FileModeEnum.OpenFile,
                        Access = FileDialog.AccessEnum.Filesystem, Filters = new[] { "*.onnx ; ONNX model" } };
                    dialog.AddChild(file);
                    file.FileSelected += path => { set(path); button.Text = path.GetFile(); file.QueueFree(); };
                    file.Canceled += file.QueueFree;
                    file.CloseRequested += file.QueueFree;
                    file.PopupCenteredRatio(.65f);
                };
            }
            ExpressionPicker("face_mesh", "Choose MediaPipe Face Mesh V2…", () => meshModel, path => meshModel = path);
            ExpressionPicker("face_blendshapes", "Choose MediaPipe face blendshapes…", () => expressionModel, path => expressionModel = path);
            rows.AddChild(new Label { Text = "Requires both local models. Scores are facial movement channels, not emotion or identity.",
                AutowrapMode = TextServer.AutowrapMode.WordSmart });
            var headRow = new HBoxContainer();
            rows.AddChild(headRow);
            var head = new Button { Text = headModel.Length == 0 ? "Choose head-pose model… (optional)" : headModel.GetFile(),
                SizeFlagsHorizontal = SizeFlags.ExpandFill, TooltipText = "Use a compatible OpenVINO head-pose ONNX model for camera-relative yaw, pitch and roll." };
            var clear = new Button { Text = "×", TooltipText = "Clear the head-pose model", Disabled = headModel.Length == 0 };
            headRow.AddChild(head);
            headRow.AddChild(clear);
            clear.Pressed += () =>
            {
                headModel = "";
                head.Text = "Choose head-pose model… (optional)";
                clear.Disabled = true;
            };
            head.Pressed += () =>
            {
                var picker = new FileDialog { Title = "Choose an OpenVINO-compatible head-pose model",
                    FileMode = FileDialog.FileModeEnum.OpenFile, Access = FileDialog.AccessEnum.Filesystem,
                    Filters = new[] { "*.onnx ; Local head-pose model" } };
                dialog.AddChild(picker);
                picker.FileSelected += file =>
                {
                    headModel = file;
                    head.Text = file.GetFile();
                    clear.Disabled = false;
                    picker.QueueFree();
                };
                picker.Canceled += picker.QueueFree;
                picker.CloseRequested += picker.QueueFree;
                picker.PopupCenteredRatio(.65f);
            };
        }
        dialog.Confirmed += () =>
        {
            if (document == project && _work == null && model.Length > 0)
            {
                TrackingLocalModels.Remember(face ? "face" : "body", model);
                if (face) TrackingLocalModels.Remember("head", headModel);
                bool captureExpressions = face && expressions?.ButtonPressed == true;
                if (captureExpressions && (meshModel.Length == 0 || expressionModel.Length == 0))
                { _status.Text = "Choose both expression models, then retry."; dialog.QueueFree(); return; }
                if (captureExpressions)
                {
                    TrackingLocalModels.Remember("face_mesh", meshModel);
                    TrackingLocalModels.Remember("face_blendshapes", expressionModel);
                }
                string body = faceSource != null ? faceSource.GetItemMetadata(faceSource.Selected).AsString() : "";
                bool follow = (face && body.Length == 0) || useRegion?.ButtonPressed == true;
                _ = TrackLandmarks(model, groups.GetItemMetadata(groups.Selected).AsString(),
                    follow ? region : frame, (float)(cutoff?.Value ?? 0), face, follow ? selected : null, face ? headModel : "", body,
                    captureExpressions ? meshModel : "", captureExpressions ? expressionModel : "",direction.Selected==1?-1:1);
            }
            dialog.QueueFree();
        };
        dialog.Canceled += dialog.QueueFree;
        dialog.CloseRequested += dialog.QueueFree;
        dialog.PopupCentered();
    }

    private static IEnumerable<(string Id, string Title)> LandmarkGroups(MotionTrackingDocument project, string kind) =>
        project.tracks.Select(track => (Id: track.GetValueOrDefault(kind + "_group", "").AsString(),
                Title: track.GetValueOrDefault(kind + "_title", "Subject").AsString()))
            .Where(group => group.Id.Length > 0).DistinctBy(group => group.Id);

    internal static Settings? FindHeadPoseTrack(MotionTrackingDocument project, string group) =>
        project.tracks.FirstOrDefault(track => track.ContainsKey("head_pose") &&
            track.GetValueOrDefault("face_group", "").AsString() == group);

    private async Task TrackLandmarks(string model, string group, Rect2 region, float confidence, bool face,
        MotionObjectTrack? selected, string headModel, string bodyGroup = "", string meshModel = "", string expressionModel = "",int direction=1)
    {
        if(direction is not (-1 or 1))return;
        var project = document;
        string kind = face ? "face" : "body";
        string groupField = kind + "_group", jointField = kind + "_joint", titleField = kind + "_title";
        var names = face ? FootageFaceLandmarks.Names : FootageBodyLandmarks.Names;
        var previous = project.tracks.Where(track => group.Length > 0 && track.GetValueOrDefault(groupField, "").AsString() == group)
            .GroupBy(track => track.GetValueOrDefault(jointField, -1).AsInt32())
            .Where(entries => entries.Key >= 0 && entries.Key < names.Length)
            .ToDictionary(entries => entries.Key, entries => entries.First());
        if (previous.Values.Any(TrackLocked))
        { _status.Text = "Unlock the subject's joint tracks before updating it."; return; }
        if (LandmarkTrackCount(project) + names.Length - previous.Count > 256)
        {
            _status.Text = $"Free enough point tracks for the {names.Length} {kind} landmarks.";
            return;
        }
        var dimensions = DecodeDimensions();
        float scale = Math.Min(1, 640f / Math.Max(dimensions.X, dimensions.Y));
        int width = Math.Max(11, (int)Math.Round(dimensions.X * scale));
        int height = Math.Max(11, (int)Math.Round(dimensions.Y * scale));
        int frames = Math.Min(FootageTrackingDecode.FrameLimit, FootageTrackingDecode.MemoryBudget / (width * height * 3));
        if (region.Size.X * width < 8 || region.Size.Y * height < 8)
        {
            _status.Text = "Choose a larger subject region.";
            return;
        }
        double cursor = project.cursor;
        double[] shotCuts = (double[])project.shot_cuts.Clone();
        double fps=FrameRate();
        var (from,to,limitedByCut)=LandmarkWindow(cursor,Duration(),fps,_span.Value,frames,shotCuts,direction);
        if (to <= from) return;
        string ffmpeg = ActorVideo.executable("ffmpeg"), path = ProjectSettings.GlobalizePath(project.footage);
        using var operation = new CancellationTokenSource();
        _work = operation;
        _forward.Disabled = _backward.Disabled = true;
        _stop.Disabled = false;
        _playing = false;
        _play.Text = "Play";
        CancelPreview();
        _status.Text = $"Tracking {kind} landmarks locally…";
        try
        {
            var source = await DecodeLandmarkWindow(ffmpeg,path,width,height,from,to,cursor,fps,frames,shotCuts,direction,operation.Token);
            if (document != project || _work != operation) return;
            if (source.Count == 0)
            {
                _status.Text = "No decoded frames are available in this shot.";
                return;
            }
            // Face inference always consumes a crop per frame. A manually
            // chosen region stays fixed when no object track was selected.
            var regions = bodyGroup.Length > 0
                ? FaceRegionsFromBody(project, bodyGroup, source.Select(frame => frame.Seconds).ToArray(), .55 / FrameRate(), new Vector2(width,height))
                : selected == null
                    ? (face ? Enumerable.Repeat<Rect2?>(region, source.Count).ToArray() : null)
                    : LandmarkRegions(project, selected, region, source);
            var headSamples = new List<FootageFaceLandmarks.HeadPose>();
            var results = await Task.Run(() => face
                ? FootageFaceLandmarks.Analyze(model, source, width, height, regions!, operation.Token, headModel, headSamples)
                : FootageBodyLandmarks.Analyze(model, source, width, height, region, confidence, operation.Token, regions), operation.Token);
            // The landmark pass disposes its sessions before expression inference.
            // Reuse the bounded decoded frames rather than decoding footage twice.
            var expressionSamples = face && meshModel.Length > 0 && expressionModel.Length > 0
                ? await Task.Run(() => FootageFaceExpressions.Analyze(meshModel, expressionModel, source,
                    width, height, regions!, operation.Token), operation.Token)
                : Array.Empty<FootageFaceExpressions.Observation>();
            if (document != project || _work != operation) return;
            if (previous.Count == 0 && results.All(track => track.All(sample => sample.Lost)))
            {
                _status.Text = "No reliable landmarks found in this range.";
                return;
            }
            var before = project.Snapshot();
            string label = face ? "Face" : "Body";
            int suffix = 1;
            var existing = LandmarkGroups(project, kind).ToArray();
            while (existing.Any(item => item.Title == $"{label} {suffix}")) suffix++;
            string title = group.Length == 0 ? $"{label} {suffix}" : existing.First(item => item.Id == group).Title;
            group = group.Length == 0 ? ActorData.new_id() : group;
            double start = Math.Min(source[0].Seconds,source[^1].Seconds), end = Math.Max(source[0].Seconds,source[^1].Seconds);
            var times=source.Select(frame=>frame.Seconds).OrderBy(t=>t).ToArray();
            for (int index = 0; index < results.Length; index++)
            {
                bool exists = previous.TryGetValue(index, out var track);
                track ??= new Settings
                {
                    ["id"] = ActorData.new_id(), ["title"] = title + " · " + names[index],
                    ["exclude_camera"] = true, [groupField] = group, [titleField] = title, [jointField] = index
                };
                if (face && bodyGroup.Length > 0) track["face_body_group"] = bodyGroup;
                else if (face) track.Remove("face_body_group");
                var samples = ReadSamples(track);
                samples.RemoveAll(sample => !sample.Manual && sample.Time >= start - 1e-5 && sample.Time <= end + 1e-5);
                // Keep user corrections at their authored times and suppress
                // the corresponding decoded frame rather than adding two
                // competing keys at slightly different source timestamps.
                var corrected = samples.Where(sample => sample.Manual).ToArray();
                var anchors = ManualFrameAnchors(times, corrected, shotCuts);
                samples.AddRange(results[index].OrderBy(sample=>sample.Time).Where((sample, frameIndex) => !anchors.ContainsKey(frameIndex)));
                Store(track, samples);
                if (face && index == 4)
                {
                    MergeHeadPose(track, start, end, headSamples);
                    MergeFaceExpressions(track, start, end, expressionSamples);
                }
                if (!exists) project.tracks.Add(track);
                if (index == (face ? 4 : 0)) project.selected_track = track["id"].AsString();
            }
            project.cursor = Math.Clamp(source[0].Seconds, 0, Duration());
            _status.Text = $"Tracked {names.Length} landmarks over {source.Count} source frames.";
            if (limitedByCut) _status.Text += " Stopped at shot cut.";
            Commit(before, true);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (_work == operation && IsInsideTree()) _status.Text = error.Message; }
        finally
        {
            if (_work == operation && IsInsideTree()) { _work = null; SchedulePreview(); Refresh(); }
        }
    }

    internal static Rect2?[] FaceRegionsFromBody(MotionTrackingDocument project, string bodyGroup, double[] times,
        double tolerance, Vector2 dimensions)
    {
        var joints = project.tracks.Where(track => track.GetValueOrDefault("body_group", "").AsString() == bodyGroup)
            .Where(track => track.GetValueOrDefault("body_joint", -1).AsInt32() is >= 0 and <= 4)
            .GroupBy(track => track["body_joint"].AsInt32())
            .ToDictionary(group => group.Key, group => ReadSamples(group.First()).OrderBy(sample => sample.Time).ToArray());
        var result = new Rect2?[times.Length];
        var frame = new Rect2(Vector2.Zero,Vector2.One);
        for (int i=0; i<times.Length; i++)
        {
            var points = new Dictionary<int,Vector2>();
            foreach (var (joint,samples) in joints)
            {
                int near = Nearest(samples,times[i],tolerance);
                if (near < 0 || !samples[near].Observed ||
                    !FootageShotCuts.SameShot(project.shot_cuts,times[i],samples[near].Time)) continue;
                points[joint]=samples[near].Point*dimensions;
            }
            // A single nose or eye cannot define a stable head crop.
            if (points.Count < 3) continue;
            var lo=points.Values.Aggregate((a,b)=>a.Min(b));
            var hi=points.Values.Aggregate((a,b)=>a.Max(b));
            float side=Math.Max((hi.X-lo.X)*1.65f,(hi.Y-lo.Y)*2.5f);
            if(side<12||!float.IsFinite(side))continue;
            var center=(lo+hi)*.5f;
            // Extend above the eyes and below the nose, without squashing a
            // partially off-screen crop back into the image.
            center.Y+=(hi.Y-lo.Y)*.25f;
            var box=new Rect2((center-Vector2.One*side*.5f)/dimensions,Vector2.One*side/dimensions);
            if(box.Intersection(frame).HasArea())result[i]=box;
        }
        return result;
    }

    internal static void MergeFaceExpressions(Settings track, double start, double end, FootageFaceExpressions.Observation[] source)
    {
        if (source.Length == 0) return;
        var rows = new Godot.Collections.Array<Settings>();
        if (track.TryGetValue("face_expressions", out var existing))
            foreach (var row in existing.AsGodotArray<Settings>())
            {
                double time = row["time"].AsDouble();
                if (time < start - 1e-5 || time > end + 1e-5) rows.Add(row);
            }
        foreach (var sample in source)
            rows.Add(new Settings { ["time"] = sample.Time, ["presence"] = sample.Presence,
                ["valid"] = sample.Coefficients != null, ["coefficients"] = sample.Coefficients ?? Array.Empty<float>() });
        track["face_expressions"] = new Godot.Collections.Array<Settings>(rows.OrderBy(row => row["time"].AsDouble()));
    }

    private static void MergeHeadPose(Settings track, double start, double end, List<FootageFaceLandmarks.HeadPose> source)
    {
        if (source.Count == 0) return; // No head model was run; preserve the independent pose track.
        var samples = new Godot.Collections.Array<Settings>();
        if (track.TryGetValue("head_pose", out var existing))
        {
            var rows = existing.AsGodotArray<Settings>();
            foreach (var row in rows)
            {
                double time = row["time"].AsDouble();
                if (time < start - 1e-5 || time > end + 1e-5) samples.Add(row);
            }
        }
        foreach (var sample in source)
            samples.Add(new Settings { ["time"] = sample.Time,
                ["angles"] = sample.Degrees is { } vector ? Variant.From(vector) : default });
        var ordered = new Godot.Collections.Array<Settings>(samples.OrderBy(row => row["time"].AsDouble()));
        track["head_pose"] = ordered;
    }

    private Rect2?[] LandmarkRegions(MotionTrackingDocument project, MotionObjectTrack track, Rect2 region,
        List<FootageTrackingDecode.TimedPixels> frames)
    {
        double tolerance = 1.1 / FrameRate();
        var bounds = new Rect2(Vector2.Zero, Vector2.One);
        var result = new Rect2?[frames.Count];
        for (int i = 0; i < result.Length; i++)
        {
            double time = frames[i].Seconds;
            if (FootageShotCuts.SameShot(project.shot_cuts, track.reference_time, time) &&
                (track.samples.Count == 0 || Math.Abs(track.reference_time - time) < tolerance * .5))
            {
                result[i] = region;
                continue;
            }
            if (ObjectProjectionAt(project, time, tolerance, track.id) is not { } projection) continue;
            var corners = ObjectCorners(region, projection);
            if (corners.Length != 4) continue;
            var box = new Rect2(corners[0], Vector2.Zero);
            foreach (var point in corners) box = box.Expand(point);
            // Keep the original tracked extent so the model sees a stable
            // crop scale as the subject crosses the frame edge. The model
            // preprocessors pad the off-screen portion themselves.
            if (box.Position.IsFinite() && box.Size.IsFinite() && box.HasArea() && box.Intersection(bounds).HasArea())
                result[i] = box;
        }
        return result;
    }

    private void ShowFaceMeasurements(Vector2?[] points, string group, double tolerance)
    {
        Vector2? Eye(int first, int second) => points[first] is { } a && points[second] is { } b ? (a + b) / 2 :
            points[first] ?? points[second];
        var left = Eye(0, 1);
        var right = Eye(2, 3);
        bool hasEyes = left.HasValue && right.HasValue;
        Vector2 leftEyePoint = left.GetValueOrDefault(), rightEyePoint = right.GetValueOrDefault();
        var dimensions = (Vector2)DecodeDimensions();
        var eyeLine = (rightEyePoint - leftEyePoint) * dimensions;
        hasEyes &= eyeLine.IsFinite() && eyeLine.LengthSquared() > 1;
        float roll = Mathf.Wrap(Mathf.RadToDeg(eyeLine.Angle()), -90, 90);
        bool partialEyes = hasEyes && (!points[0].HasValue || !points[1].HasValue || !points[2].HasValue || !points[3].HasValue);
        _quality.Text = hasEyes ? $"Head roll {roll:F1}°" + (partialEyes ? " · Partial eye landmarks" : "") : "Face landmarks";
        using var poseTrack = FindHeadPoseTrack(document, group);
        if (poseTrack != null)
        {
            var samples = poseTrack["head_pose"].AsGodotArray<Settings>();
            var pose = samples.MinBy(row => Math.Abs(row["time"].AsDouble() - document.cursor));
            if (pose != null && Math.Abs(pose["time"].AsDouble() - document.cursor) <= tolerance &&
                FootageShotCuts.SameShot(document.shot_cuts, pose["time"].AsDouble(), document.cursor) &&
                pose["angles"].VariantType == Variant.Type.Vector3)
            {
                var degrees = pose["angles"].AsVector3();
                _quality.Text = $"Relative head pose · Yaw {degrees.X:F1}° · Pitch {degrees.Y:F1}° · Roll {degrees.Z:F1}°" +
                    (partialEyes ? " · Partial eye landmarks" : "");
            }
        }
        if (points[8] is { } mouthLeft && points[9] is { } mouthRight && points[10] is { } top && points[11] is { } bottom)
        {
            float width = ((mouthRight - mouthLeft) * dimensions).Length();
            if (width > 1) _quality.Text += $"  ·  Lip opening {((top - bottom) * dimensions).Length() / width:P0}";
        }
        var expressionTrack = FindExpressionTrack(document, group);
        if (expressionTrack != null)
        {
            var rows = expressionTrack["face_expressions"].AsGodotArray<Settings>();
            int nearest = FaceExpressionCurves.Nearest(rows, document.cursor);
            if (nearest >= 0)
            {
                double at = rows[nearest]["time"].AsDouble();
                if (Math.Abs(at - document.cursor) <= tolerance && FootageShotCuts.SameShot(document.shot_cuts, at, document.cursor))
                {
                    var scores = FaceExpressionCurves.Filter(rows, nearest, FaceExpressionCurves.Radius(expressionTrack),
                        FaceExpressionCurves.Strength(expressionTrack), FrameRate(), document.shot_cuts);
                    if (scores != null)
                        _quality.Text += $" · Jaw open {scores[25]:P0} · Eye blink L/R {scores[9]:P0}/{scores[10]:P0}";
                    else _quality.Text += " · Expression observation lost";
                }
            }
        }
        float eyeDistance = eyeLine.Length();
        if (hasEyes && eyeDistance > 1)
        {
            Vector2 up = new Vector2(eyeLine.Y, -eyeLine.X).Normalized();
            if (up.Y > 0) up = -up;
            Vector2 leftEye = leftEyePoint * dimensions, rightEye = rightEyePoint * dimensions;
            float? Height(int first, Vector2 eye)
            {
                if (points[first] is not { } a || points[first + 1] is not { } b || points[first + 2] is not { } c) return null;
                float value = (((a + b + c) / 3) * dimensions - eye).Dot(up) / eyeDistance;
                return float.IsFinite(value) ? value : null;
            }
            var leftHeight = Height(12, leftEye);
            var rightHeight = Height(15, rightEye);
            if (leftHeight.HasValue) _quality.Text += $"  ·  Left brow {leftHeight.Value:F2} eye widths";
            if (rightHeight.HasValue) _quality.Text += $"  ·  Right brow {rightHeight.Value:F2} eye widths";
        }
    }
}
