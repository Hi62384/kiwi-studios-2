using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;
using Model = FootageObjectMotion.Model;
using Pair = FootagePlanarSolver.PointPair;

public partial class MotionTrackingWorkspace
{
    private readonly VBoxContainer _objectTools = new() { Visible = false };
    private readonly OptionButton _objectModel = new() { FitToLongestItem = false };
    private readonly OptionButton _objectPicker = new() { FitToLongestItem = false, SizeFlagsHorizontal = SizeFlags.ExpandFill };
    private readonly LineEdit _objectName = new() { Name = "ObjectTrackName", PlaceholderText = "Object name" };
    private bool _correctObjectFrame;
    private static readonly string[] ObjectModels =
        { "Translation", "Translation and scale", "Similarity", "Affine", "Perspective" };

    private void AddObjectTools(Control sidebar)
    {
        Button(sidebar, "Object tracking", () =>
        {
            _objectTools.Visible = !_objectTools.Visible;
            _canvas.CancelRegion();
            RefreshOverlay();
        });
        sidebar.AddChild(_objectTools);
        var tracks = new HBoxContainer();
        _objectTools.AddChild(tracks);
        tracks.AddChild(_objectPicker);
        Button(tracks, "+", AddObjectTrack);
        Button(tracks, "−", RemoveObjectTrack);
        _objectPicker.ItemSelected += index =>
        {
            if (_work != null) return;
            document.selected_object_id = _objectPicker.GetItemMetadata((int)index).AsString();
            _canvas.CancelRegion();
            Refresh();
        };
        _objectTools.AddChild(_objectName);
        _objectName.TextSubmitted += value =>
        {
            var current = document.ObjectTrack();
            string name = value.Trim();
            if (_work != null || current == null || name.Length == 0 || name == current.title) return;
            var before = document.Snapshot();
            current.title = name;
            Commit(before, true);
            _objectName.ReleaseFocus();
        };
        _objectTools.AddChild(_objectModel);
        foreach (string model in ObjectModels) _objectModel.AddItem(model);
        _objectModel.ItemSelected += selected =>
        {
            var current = document.ObjectTrack();
            if (_work != null || (current?.model ?? document.object_model) == selected) return;
            var before = document.Snapshot();
            if (document.AdoptLegacyObject() is { } objectTrack)
            {
                objectTrack.model = (int)selected;
                objectTrack.samples.Clear();
            }
            else document.object_model = (int)selected;
            Commit(before, true);
        };
        void DrawRegion(bool correction)
        {
            if (_video.Count == 0 || _work != null) return;
            if (correction && (document.ObjectTrack()?.samples.Count ?? document.object_samples.Count) == 0)
            {
                _status.Text = "Track an object before correcting a frame.";
                return;
            }
            _playing = false;
            _play.Text = "Play";
            _featureDrawMode = 0;
            _correctObjectFrame = correction;
            _canvas.DrawObjectRegion = true;
            _status.Text = correction ? "Drag the corrected bounds on this frame." : "Drag a rectangle around the object.";
        }
        Button(_objectTools, "Draw region", () => DrawRegion(false));
        Button(_objectTools, "Track object forward", () => _ = TrackObject(1));
        Button(_objectTools, "Track object backward", () => _ = TrackObject(-1));
        Button(_objectTools, "Learned object tracking…", OpenLearnedObject);
        Button(_objectTools, "Correct frame", () => DrawRegion(true));
        Button(_objectTools, "Clear correction", ClearObjectCorrection);
        Button(_objectTools, "Smooth object copy…", OpenSmoothObjectCopy);
        var correctionTools = new HBoxContainer();
        _objectTools.AddChild(correctionTools);
        Button(correctionTools, "← From correction", () => _ = TrackObject(-1, true));
        Button(correctionTools, "From correction →", () => _ = TrackObject(1, true));
        Button(_objectTools, "Exclude points from camera", ExcludeObjectPoints);
        Button(_objectTools, "Object to Scene", () =>
        {
            var current = document.ObjectTrack();
            if ((current?.samples ?? document.object_samples).Any(row => row["valid"].AsBool()))
                EmitSignal(SignalName.use_track_in_scene, document, "::object::" + (current?.id ?? ""));
            else _status.Text = "Track an object before sending it to Scene.";
        });
        _canvas.ObjectRegionSelected = rect =>
        {
            if (_featureDrawMode != 0) { FinishFeatureRegion(rect); return; }
            if (_correctObjectFrame) CorrectObjectFrame(rect);
            else SetObjectRegion(rect);
        };
    }

    private void ExcludeObjectPoints()
    {
        if (_work != null) return;
        var project = document;
        var current = project.ObjectTrack();
        Rect2 region = current?.region ?? project.object_region;
        var samples = current?.samples ?? project.object_samples;
        var bounds = samples.Where(row => row.GetValueOrDefault("valid", false).AsBool())
            .Select(row => (Time: row["time"].AsDouble(), Inverse: FootagePlanarSolver.Inverse(row["matrix"].AsFloat64Array())))
            .Where(row => double.IsFinite(row.Time) && row.Inverse != null)
            .OrderBy(row => row.Time).ToArray();
        if (!region.HasArea() || bounds.Length < 3)
        {
            _status.Text = "Track the moving object for at least three frames first.";
            return;
        }
        var times = bounds.Select(row => row.Time).ToArray();
        double tolerance = .55 / FrameRate();
        var excluded = new HashSet<string>(StringComparer.Ordinal);
        foreach (var point in project.tracks.Where(IsStaticTrack))
        {
            int seen = 0, inside = 0;
            foreach (var sample in ReadSamples(point))
            {
                if (sample.Lost || !double.IsFinite(sample.Time) || !sample.Point.IsFinite()) continue;
                int index = Array.BinarySearch(times, sample.Time);
                if (index < 0)
                {
                    index = Math.Min(~index, times.Length - 1);
                    if (index > 0 && Math.Abs(times[index - 1] - sample.Time) < Math.Abs(times[index] - sample.Time)) index--;
                }
                if (Math.Abs(times[index] - sample.Time) > tolerance) continue;
                seen++;
                Vector2 position = FootagePlanarSolver.Map(bounds[index].Inverse!, sample.Point);
                if (position.IsFinite() && region.HasPoint(position)) inside++;
            }
            if (seen >= 3 && inside * 10 >= seen * 7) excluded.Add(point["id"].AsString());
        }
        if (excluded.Count == 0) { _status.Text = "No eligible point stays inside the tracked object."; return; }
        var dialog = new ConfirmationDialog { Name = "ObjectCameraExclusions", Title = "Exclude moving points",
            DialogText = $"Exclude {excluded.Count} point track(s) that follow this object?", OkButtonText = "Exclude points" };
        AddChild(dialog);
        dialog.Canceled += dialog.QueueFree;
        dialog.Confirmed += () =>
        {
            if (document == project && _work == null)
            {
                var before = project.Snapshot();
                foreach (var track in project.tracks)
                    if (excluded.Contains(track["id"].AsString())) track["exclude_camera"] = true;
                RemoveStaticLandmarks(excluded);
                Commit(before, true);
                _status.Text = $"{excluded.Count} point track(s) excluded from the next camera solve.";
            }
            dialog.QueueFree();
        };
        dialog.PopupCentered();
    }

    private void AddObjectTrack()
    {
        if (_work != null) return;
        var before = document.Snapshot();
        document.AdoptLegacyObject();
        var track = new MotionObjectTrack { title = NextObjectName(), model = document.object_model };
        document.object_tracks.Add(track);
        document.selected_object_id = track.id;
        _canvas.CancelRegion();
        Commit(before, true);
    }

    private string NextObjectName()
    {
        int number = 1;
        while (document.object_tracks.Any(track => track.title == $"Object {number}")) number++;
        return $"Object {number}";
    }

    private void RemoveObjectTrack()
    {
        if (_work != null || document.ObjectTrack() == null && !document.object_region.HasArea()) return;
        var before = document.Snapshot();
        var current = document.AdoptLegacyObject();
        if (current == null) return;
        document.object_tracks.Remove(current);
        document.selected_object_id = document.object_tracks.Count > 0 ? document.object_tracks[0].id : "";
        _canvas.CancelRegion();
        Commit(before, true);
    }

    private void RefreshObjectControls()
    {
        var current = document.ObjectTrack();
        _objectPicker.Clear();
        foreach (var track in document.object_tracks)
        {
            _objectPicker.AddItem(track.title);
            int index = _objectPicker.ItemCount - 1;
            _objectPicker.SetItemMetadata(index, track.id);
            if (track == current) _objectPicker.Select(index);
        }
        if (_objectPicker.ItemCount == 0) _objectPicker.AddItem("Object");
        _objectPicker.Disabled = _work != null || current == null;
        _objectName.Visible = current != null;
        _objectName.Editable = _work == null;
        if (!_objectName.HasFocus()) _objectName.Text = current?.title ?? "";
        _objectModel.Disabled = _work != null;
        _objectModel.Select(Math.Clamp(current?.model ?? document.object_model, 0, ObjectModels.Length - 1));
    }

    internal void SetObjectRegion(Rect2 requested)
    {
        var region = requested.Abs().Intersection(new Rect2(Vector2.Zero, Vector2.One));
        if (_work != null || !region.HasArea()) return;
        var before = document.Snapshot();
        var active = document.AdoptLegacyObject();
        if (active == null)
        {
            active = new MotionObjectTrack { title = NextObjectName(), model = document.object_model };
            document.object_tracks.Add(active);
            document.selected_object_id = active.id;
        }
        active.region = region;
        active.reference_time = document.cursor;
        active.samples.Clear();
        Commit(before, true);
    }

    internal void CorrectObjectFrame(Rect2 requested)
    {
        var bounds = requested.Abs().Intersection(new Rect2(Vector2.Zero, Vector2.One));
        if (_work != null || !bounds.HasArea() || document.AdoptLegacyObject() is not { } active ||
            !active.region.HasArea() || active.samples.Count == 0) return;
        double cursor = document.cursor;
        var closest = active.samples.MinBy(row => Math.Abs(row["time"].AsDouble() - cursor));
        if (closest == null || Math.Abs(closest["time"].AsDouble() - cursor) > .55 / FrameRate()) return;
        double time = closest["time"].AsDouble();
        var reference = active.samples.Where(row => row["valid"].AsBool())
            .MinBy(row => Math.Abs(row["time"].AsDouble() - time));
        var oldBounds = reference?["bounds"].AsRect2() ?? active.region;
        if (!oldBounds.HasArea()) return;
        var scale = bounds.Size / oldBounds.Size;
        var offset = bounds.Position - oldBounds.Position * scale;
        var adjust = new[] { (double)scale.X, 0, offset.X, 0, scale.Y, offset.Y, 0, 0, 1 };
        var previous = reference?["matrix"].AsFloat64Array() ?? new[] { 1d, 0, 0, 0, 1, 0, 0, 0, 1 };
        var matrix = FootagePlanarSolver.Multiply(adjust, previous);
        var replacement = ObjectRow(active.region, DecodeDimensions(), time, matrix, 0, 1);
        if (!replacement["valid"].AsBool()) return;
        var before = document.Snapshot();
        replacement["manual"] = true;
        if (!closest.GetValueOrDefault("manual", false).AsBool()) replacement["uncorrected"] = closest.Duplicate(true);
        else if (closest.TryGetValue("uncorrected", out var original)) replacement["uncorrected"] = original;
        int index = active.samples.IndexOf(closest);
        active.samples[index] = replacement;
        Commit(before, true);
    }

    private void ClearObjectCorrection()
    {
        if (_work != null || document.ObjectTrack() is not { } active) return;
        var correction = CorrectionAtCursor(active);
        if (correction == null)
        {
            _status.Text = "Move the playhead to a manually corrected object frame.";
            return;
        }
        var before = document.Snapshot();
        double time = correction["time"].AsDouble();
        var restored = correction.GetValueOrDefault("uncorrected", default(Variant));
        active.samples[active.samples.IndexOf(correction)] = restored.VariantType == Variant.Type.Dictionary
            ? restored.AsGodotDictionary().Duplicate(true) : new Settings { ["time"] = time, ["valid"] = false };
        Commit(before, true);
    }

    private Settings? CorrectionAtCursor(MotionObjectTrack track)
    {
        double cursor = document.cursor;
        var nearest = track.samples.Where(row => row.GetValueOrDefault("manual", false).AsBool() && row["valid"].AsBool())
            .MinBy(row => Math.Abs(row["time"].AsDouble() - cursor));
        return nearest != null && Math.Abs(nearest["time"].AsDouble() - cursor) <= .55 / FrameRate() ? nearest : null;
    }

    private void OpenLearnedObject()
    {
        if (_work != null || _video.Count == 0 || document.ObjectTrack() is not { } track || !track.region.HasArea())
        { _status.Text = "Draw an object region before starting learned tracking."; return; }
        var project = document;
        string selected = TrackingLocalModels.Resolve("object");
        var dialog = new ConfirmationDialog { Title = "Learned object tracking", OkButtonText = "Track locally" };
        AddChild(dialog);
        var rows = new VBoxContainer { CustomMinimumSize = new Vector2(390, 0) };
        dialog.AddChild(rows);
        var choose = new Button { Text = selected.Length == 0 ? "Choose ViTTrack ONNX model…" : selected.GetFile() };
        rows.AddChild(choose);
        dialog.GetOkButton().Disabled = selected.Length == 0;
        choose.Pressed += () =>
        {
            var picker = new FileDialog { Title = "Choose local ViTTrack 2023sep ONNX", FileMode = FileDialog.FileModeEnum.OpenFile,
                Access = FileDialog.AccessEnum.Filesystem, Filters = new[] { "*.onnx ; ONNX model" } };
            dialog.AddChild(picker);
            picker.FileSelected += path =>
            { selected = path; choose.Text = path.GetFile(); dialog.GetOkButton().Disabled = false; picker.QueueFree(); };
            picker.Canceled += picker.QueueFree; picker.CloseRequested += picker.QueueFree; picker.PopupCenteredRatio(.65f);
        };
        var direction = new OptionButton(); direction.AddItem("Forward"); direction.AddItem("Backward");
        Setting(rows, "Direction", direction);
        var corrected = new CheckButton { Text = "Start from corrected frame", Disabled = CorrectionAtCursor(track) == null };
        rows.AddChild(corrected);
        rows.AddChild(new Label
        {
            Text = "Optional OpenCV Zoo ViTTrack 2023sep model. Uses the original region as a fixed visual template, marks uncertain returns lost, and searches wider after sustained loss. CPU inference, at most 960 px per frame; no upload or automatic model download. Rotation, affine and perspective use measured image features inside the learned bounds; frames without geometric consensus remain lost.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        });
        dialog.Confirmed += () =>
        {
            if (document == project && _work == null && project.ObjectTrack() == track && selected.Length > 0)
            {
                TrackingLocalModels.Remember("object", selected);
                _ = TrackObject(direction.Selected == 0 ? 1 : -1, corrected.ButtonPressed, selected);
            }
            dialog.QueueFree();
        };
        dialog.Canceled += dialog.QueueFree; dialog.CloseRequested += dialog.QueueFree; dialog.PopupCentered();
    }

    internal async Task TrackObject(int direction, bool fromCorrection = false, string learnedModel = "")
    {
        if (_work != null || _video.Count == 0 || direction is not (1 or -1)) return;
        var project = document;
        var active = project.AdoptLegacyObject();
        var region = active?.region ?? default;
        if (!region.HasArea())
        {
            _status.Text = "Draw a tracking region around the object first.";
            return;
        }
        var model = (Model)Math.Clamp(active!.model, 0, ObjectModels.Length - 1);
        bool learned = !string.IsNullOrWhiteSpace(learnedModel);
        double at = active.reference_time, fps = FrameRate();
        double[]? anchor = null;
        Rect2 seedRegion = region;
        double? boundary = null;
        if (fromCorrection)
        {
            var correction = CorrectionAtCursor(active);
            if (correction == null)
            {
                _status.Text = "Move the playhead to a manually corrected object frame.";
                return;
            }
            at = correction["time"].AsDouble();
            anchor = correction["matrix"].AsFloat64Array();
            seedRegion = correction["bounds"].AsRect2().Intersection(new Rect2(Vector2.Zero, Vector2.One));
            var next = active.samples.Where(row => row.GetValueOrDefault("manual", false).AsBool() && row["valid"].AsBool() &&
                    direction * (row["time"].AsDouble() - at) > .000001)
                .MinBy(row => Math.Abs(row["time"].AsDouble() - at));
            if (next != null) boundary = next["time"].AsDouble();
        }
        var dimensions = TrackingDimensions();
        if (learned)
        {
            float scale = Math.Min(1, 960f / Math.Max(dimensions.X, dimensions.Y));
            dimensions = new Vector2I(Math.Max(11, (int)Math.Round(dimensions.X * scale)),
                Math.Max(11, (int)Math.Round(dimensions.Y * scale)));
        }
        int maximumFrames = Math.Min(FootageTrackingDecode.FrameLimit,
            FootageTrackingDecode.MemoryBudget / (dimensions.X * dimensions.Y * (learned ? 3 : 1)));
        double span = Math.Min(_span.Value, Math.Max(1.05 / fps, (maximumFrames - 3) / fps));
        double from = Math.Max(0, at - (direction < 0 ? span : .7 / fps));
        double until = Math.Min(Duration(), at + (direction > 0 ? span : 1.2 / fps));
        double[] shotCuts = (double[])project.shot_cuts.Clone();
        var shot = FootageShotCuts.Bounds(shotCuts, at);
        if (double.IsFinite(shot.Start)) from = Math.Max(from, shot.Start - 1.2 / fps);
        if (double.IsFinite(shot.End)) until = Math.Min(until, shot.End + 1.2 / fps);
        if (boundary is double stop)
        {
            if (direction > 0) until = Math.Min(until, stop);
            else from = Math.Max(from, stop);
        }
        if (until <= from) return;
        string encoder = ActorVideo.executable("ffmpeg"), footage = ProjectSettings.GlobalizePath(project.footage);
        int radius = (int)_radius.Value, search = (int)_search.Value;
        double confidence = _threshold.Value;
        bool recover = _recover.ButtonPressed;
        using var operation = new CancellationTokenSource();
        _work = operation;
        _stop.Disabled = false;
        _forward.Disabled = _backward.Disabled = true;
        _objectModel.Disabled = true;
        _objectPicker.Disabled = true;
        _objectName.Editable = false;
        _playing = false;
        _play.Text = "Play";
        _canvas.CancelRegion();
        CancelPreview();
        _status.Text = learned ? "Tracking object with the local ViTTrack model…" : "Tracking features inside the object region…";
        try
        {
            ObjectSample[] tracked;
            double referenceTime;
            double[] decodedTimes;
            if (learned)
            {
                var rgb = await FootageTrackingDecode.ReadRgb(encoder, footage, dimensions.X, dimensions.Y, from, until,
                    operation.Token, lowResource: true);
                if (rgb.Count < 2) throw new InvalidOperationException("Choose a region with footage in the tracking direction.");
                decodedTimes = rgb.Select(frame => frame.Seconds).ToArray();
                int first = Enumerable.Range(0, rgb.Count).Where(i => FootageShotCuts.SameShot(shotCuts, at, rgb[i].Seconds))
                    .OrderBy(i => Math.Abs(rgb[i].Seconds - at)).DefaultIfEmpty(-1).First();
                if (first < 0) throw new InvalidOperationException("No decoded frame is available in this shot.");
                referenceTime = rgb[first].Seconds;
                tracked = await Task.Run(() => FootageLearnedObject.Track(learnedModel, rgb, first, direction, seedRegion,
                    dimensions, model, confidence, recover, operation.Token, shotCuts), operation.Token);
            }
            else
            {
                var frames = await FootageTrackingDecode.Read(encoder, footage, dimensions.X, dimensions.Y, from, until, operation.Token, lowResource: true);
                if (frames.Count < 2) throw new InvalidOperationException("Choose a region with footage in the tracking direction.");
                int first = NearestFrameInShot(frames, at, shotCuts);
                if (first < 0) throw new InvalidOperationException("No decoded frame is available in this shot.");
                referenceTime = frames[first].Seconds;
                decodedTimes = frames.Select(frame => frame.Seconds).ToArray();
                tracked = await Task.Run(() => ObjectFrames(frames, first, direction, seedRegion, dimensions, model, radius,
                    search, confidence, recover, operation.Token, shotCuts), operation.Token);
            }
            if (document != project || _work != operation) return;
            if (tracked.Length == 0 || tracked.Count(sample => sample.Fit.HasValue) < 2 && active.samples.Count == 0)
            {
                _status.Text = "The object needs more visible detail to track with this motion model.";
                return;
            }

            var before = project.Snapshot();
            if (!fromCorrection) active.reference_time = referenceTime;
            double low = tracked.Min(item => item.Time), high = tracked.Max(item => item.Time);
            var manual = active.samples.Where(row => row.GetValueOrDefault("manual", false).AsBool())
                .Select(row => row["time"].AsDouble()).Where(double.IsFinite).ToHashSet();
            var protectedTimes = ObjectCorrectionFrames(decodedTimes, manual, shotCuts);
            var rows = active.samples.Where(row => row["time"].AsDouble() < low || row["time"].AsDouble() > high ||
                manual.Contains(row["time"].AsDouble())).ToList();
            foreach (var sample in tracked)
            {
                if (manual.Contains(sample.Time) || protectedTimes.Contains(sample.Time)) continue;
                if (sample.Fit is not { } fit)
                {
                    var lost = new Settings { ["time"] = sample.Time, ["valid"] = false };
                    if (sample.IdentityUncertain) lost["identity_uncertain"] = true;
                    if (sample.Method.Length > 0) lost["method"] = sample.Method;
                    rows.Add(lost);
                    continue;
                }
                double[] matrix = fit.Matrix;
                var normalized = new[]
                {
                    matrix[0], matrix[1] * dimensions.Y / dimensions.X, matrix[2] / dimensions.X,
                    matrix[3] * dimensions.X / dimensions.Y, matrix[4], matrix[5] / dimensions.Y,
                    matrix[6] * dimensions.X, matrix[7] * dimensions.Y, matrix[8]
                };
                var projection = anchor == null ? normalized : FootagePlanarSolver.Multiply(normalized, anchor);
                var row = ObjectRow(region, dimensions, sample.Time, projection, fit.Inliers, sample.Confidence);
                if (sample.Method.Length > 0) row["method"] = sample.Method;
                rows.Add(row);
            }
            active.samples.Clear();
            foreach (var row in rows.OrderBy(row => row["time"].AsDouble())) active.samples.Add(row);
            int valid = active.samples.Count(row => row["valid"].AsBool());
            _status.Text = $"Tracked {valid} frames · {active.samples.Count - valid} lost";
            if (learned) _status.Text += " · local ViTTrack";
            if (tracked[^1].Fit.HasValue && decodedTimes.Any(time => direction * (time - tracked[^1].Time) > 1e-5 &&
                !FootageShotCuts.SameShot(shotCuts, time, tracked[^1].Time)))
                _status.Text += " · stopped at shot cut";
            Commit(before, true);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (_work == operation && IsInsideTree()) _status.Text = error.Message; }
        finally
        {
            if (_work == operation && IsInsideTree()) { _work = null; Refresh(); }
        }
    }

    internal static HashSet<double> ObjectCorrectionFrames(double[] decodedTimes,IEnumerable<double> manual,double[] cuts)
    {
        var times=decodedTimes.Where(double.IsFinite).Distinct().OrderBy(t=>t).ToArray();
        var anchors=ManualFrameAnchors(times,manual.Select(t=>new Sample(t,Vector2.Zero,1,true,false)).ToArray(),cuts);
        return anchors.Keys.Select(index=>times[index]).ToHashSet();
    }

    internal readonly record struct ObjectSample(double Time, FootagePlanarSolver.Result? Fit, double Confidence,
        bool IdentityUncertain = false, string Method = "");

    private static Settings ObjectRow(Rect2 region, Vector2 dimensions, double time, double[] matrix, int inliers, double confidence)
    {
        var corners = ObjectCorners(region, matrix);
        if (corners.Length != 4) return new Settings { ["time"] = time, ["valid"] = false };
        var bounds = new Rect2(corners[0], Vector2.Zero);
        foreach (var point in corners) bounds = bounds.Expand(point);
        var edge = (corners[1] - corners[0]) * dimensions;
        var side = (corners[3] - corners[0]) * dimensions;
        return new Settings
        {
            ["time"] = time, ["valid"] = true, ["matrix"] = matrix,
            ["position"] = FootagePlanarSolver.Map(matrix, region.GetCenter()), ["bounds"] = bounds,
            ["scale"] = new Vector2(edge.Length() / (region.Size.X * dimensions.X), side.Length() / (region.Size.Y * dimensions.Y)),
            ["rotation"] = edge.Angle(), ["confidence"] = confidence, ["inliers"] = inliers
        };
    }

    internal static ObjectSample[] ObjectFrames(IReadOnlyList<FootageTrackingDecode.TimedFrame> frames, int first,
        int direction, Rect2 region, Vector2 dimensions, Model model, int radius, int search, double confidence,
        bool recover, CancellationToken token, double[]? shotCuts = null)
    {
        var reference = frames[first];
        var bounds = new Rect2I((Vector2I)(region.Position * dimensions), (Vector2I)(region.Size * dimensions));
        radius = Math.Clamp(Math.Min(radius, Math.Min(bounds.Size.X, bounds.Size.Y) / 3), 3, 48);
        // Select valid patches before feature suppression, so corners too
        // close to the frame edge cannot displace usable object features.
        var seeds = FootagePointTracker.Detect(reference.Image, 20, bounds, token,
            point => point.X >= radius && point.Y >= radius &&
                point.X < dimensions.X - radius - 1 && point.Y < dimensions.Y - radius - 1);
        if (seeds.Length == 0 && model == Model.Translation) seeds = new[] { region.GetCenter() * dimensions };
        int minimum = Math.Max(FootageObjectMotion.Minimum(model), (seeds.Length + 4) / 5);
        if (seeds.Length < minimum && !recover) return Array.Empty<ObjectSample>();

        var observations = new Dictionary<double, List<Pair>>();
        foreach (var point in seeds)
        {
            var seed = new Sample(reference.Seconds, point / dimensions, 1, true, false);
            foreach (var sample in TrackFrames(frames, first, direction, seed, Array.Empty<Sample>(), dimensions, radius, search,
                confidence, recover, token, model != Model.Translation, model >= Model.Similarity, shotCuts))
            {
                if (sample.Lost) continue;
                if (!observations.TryGetValue(sample.Time, out var pairs)) observations.Add(sample.Time, pairs = new());
                pairs.Add(new Pair(point, sample.Point * dimensions));
            }
        }
        var result = new List<ObjectSample>();
        var appearanceBounds = new Rect2(region.Position * dimensions, region.Size * dimensions);
        bool appearanceUsable = recover && FootageObjectAppearance.CanCompare(reference.Image, appearanceBounds);
        var referenceCenter = appearanceBounds.GetCenter();
        Vector2 lastCenter = referenceCenter, velocity = Vector2.Zero;
        double lastTime = reference.Seconds;
        double[]? lastProjection = null;
        int gap = 0;
        bool usedAppearance = false;
        for (int i = first; i >= 0 && i < frames.Count; i += direction)
        {
            token.ThrowIfCancellationRequested();
            double time = frames[i].Seconds;
            if (shotCuts is { Length: > 0 } && !FootageShotCuts.SameShot(shotCuts, reference.Seconds, time)) break;
            var fit = observations.TryGetValue(time, out var pairs) && pairs.Count >= minimum
                ? FootageObjectMotion.Solve(pairs.ToArray(), model, 2.5) : null;
            // Even when the selected region has too few detectable corners,
            // its authored bounds provide an initial pose for appearance
            // recovery on later frames.
            bool referenceSeed = i == first && !fit.HasValue && recover;
            if (referenceSeed)
                fit = new FootagePlanarSolver.Result(new double[] { 1, 0, 0, 0, 1, 0, 0, 0, 1 }, seeds.Length, 0);
            if (fit is { } candidate && FootagePlanarSolver.ProjectRegion(appearanceBounds, candidate.Matrix).Length != 4)
                fit = null;
            var center = fit.HasValue ? FootagePlanarSolver.Map(fit.Value.Matrix, referenceCenter) : lastCenter;
            bool uncertain = false;
            double elapsed = time - lastTime;
            double appearanceConfidence = referenceSeed ? 1 : 0;
            int reach = Math.Max(search, Math.Min(96, search + gap * 4));
            var prediction = lastCenter + (velocity * (float)elapsed).LimitLength(reach);
            // Even before a formal gap, a sudden jump beyond the bounded
            // motion prediction may indicate that features latched onto a
            // different object. Send it through the existing identity-aware
            // recovery rather than immediately accepting the fit.
            bool unexpectedJump = fit.HasValue && lastProjection != null &&
                (!center.IsFinite() || center.DistanceTo(prediction) > reach);
            // Periodically compare a healthy point fit with the original
            // appearance as well, so gradual drift does not silently latch
            // onto another target. Skip this for regions without enough texture.
            bool identityReview = appearanceUsable && lastProjection != null && Math.Abs(i - first) % 5 == 0;
            if (recover && appearanceUsable && (gap > 0 || usedAppearance || unexpectedJump || identityReview || !fit.HasValue && lastProjection != null))
            {
                double matchThreshold = Math.Clamp(confidence - .08, .74, .92);
                if (fit.HasValue)
                {
                    uncertain = !center.IsFinite() || center.DistanceTo(prediction) > reach ||
                        !FootageObjectAppearance.Matches(reference.Image, frames[i].Image, appearanceBounds, fit.Value.Matrix, matchThreshold) ||
                        FootageObjectAppearance.Ambiguous(reference.Image, frames[i].Image, appearanceBounds, fit.Value.Matrix,
                            center, prediction, reach, matchThreshold, token);
                }
                // Preserve the last known shape while searching around the
                // predicted center if feature matching cannot confirm it.
                if (!fit.HasValue || uncertain)
                {
                    // A long loss cannot justify a full appearance search on
                    // every frame. Continue recording lost samples and retry
                    // periodically; a credible new feature fit is still checked.
                    if (!fit.HasValue && gap >= 8 && gap % 4 != 0)
                    {
                        gap++;
                        result.Add(new ObjectSample(time, null, 0, uncertain));
                        continue;
                    }
                    bool rejectedFit = uncertain;
                    fit = null;
                    var recovered = FootageObjectAppearance.Recover(reference.Image, frames[i].Image,
                        appearanceBounds, prediction, reach, Math.Max(.86, matchThreshold), token, out uncertain,
                        lastProjection, model >= Model.Scale, model >= Model.Similarity);
                    // Wider search only after local recovery has failed for
                    // a sustained interval, at the existing sparse retry cadence.
                    // Never override a detected local ambiguity with another match.
                    if (recovered == null && !uncertain && gap >= 8 && gap % 8 == 0)
                        recovered = FootageObjectAppearance.RecoverWide(reference.Image, frames[i].Image,
                            appearanceBounds, Math.Max(.9, matchThreshold), token, out uncertain,
                            lastProjection, model >= Model.Scale, model >= Model.Similarity);
                    if (recovered is { } match && FootagePlanarSolver.ProjectRegion(appearanceBounds, match.Matrix).Length == 4)
                    {
                        fit = new FootagePlanarSolver.Result(match.Matrix, 0, 0);
                        center = FootagePlanarSolver.Map(match.Matrix, referenceCenter);
                        appearanceConfidence = match.Score;
                    }
                    else uncertain |= rejectedFit;
                }
            }
            if (!fit.HasValue || !center.IsFinite() || uncertain || gap > 0 && !recover)
            {
                gap++;
                result.Add(new ObjectSample(time, null, 0, uncertain));
                continue;
            }
            if (Math.Abs(elapsed) > .000001) velocity = (center - lastCenter) / (float)elapsed;
            lastTime = time;
            lastCenter = center;
            lastProjection = (double[])fit.Value.Matrix.Clone();
            gap = 0;
            usedAppearance = appearanceConfidence > 0;
            result.Add(new ObjectSample(time, fit, usedAppearance ? appearanceConfidence : (double)fit.Value.Inliers / seeds.Length));
        }
        return result.ToArray();
    }

    internal static Vector2[] ObjectCorners(Rect2 region, double[] matrix)
    {
        return FootagePlanarSolver.ProjectRegion(region, matrix);
    }

    internal static double[]? ObjectProjectionAt(MotionTrackingDocument document, double time, double tolerance, string id = "",
        bool requireRecent = false)
    {
        var active = document.ObjectTrack(id);
        if (id.Length > 0 && active == null) return null;
        var row = ObjectObservationAt(active?.samples ?? document.object_samples, document.shot_cuts, time, tolerance);
        if (row == null || !row.GetValueOrDefault("valid", false).AsBool() || row.GetValueOrDefault("identity_uncertain", false).AsBool()) return null;
        if (requireRecent && time - row["time"].AsDouble() > tolerance) return null;
        var matrix = row.GetValueOrDefault("matrix", Array.Empty<double>()).AsFloat64Array();
        return matrix.Length == 9 && matrix.All(double.IsFinite) && FootagePlanarSolver.Inverse(matrix) != null ? matrix : null;
    }

    private static Settings? ObjectObservationAt(Godot.Collections.Array<Settings> samples, double[] cuts, double time, double tolerance)
    {
        if (!double.IsFinite(time) || double.IsNaN(tolerance) || tolerance < 0) return null;
        int low = 0, high = samples.Count;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (samples[middle]["time"].AsDouble() <= time + .000001) low = middle + 1;
            else high = middle;
        }
        if (low == 0) return null;
        var row = samples[low - 1];
        double at = row["time"].AsDouble();
        if (!FootageShotCuts.SameShot(cuts, at, time)) return null;
        return double.IsFinite(at) && time - at <= tolerance + .000001 ? row : null;
    }

    private void RefreshObjectOutline()
    {
        _canvas.ObjectOutline = Array.Empty<Vector2>();
        var active = document.ObjectTrack();
        var region = active?.region ?? document.object_region;
        if (!_objectTools.Visible || !region.HasArea()) return;
        var sample = ObjectObservationAt(active?.samples ?? document.object_samples, document.shot_cuts, document.cursor, 1.1 / FrameRate());
        if (sample != null)
        {
            string status = sample.GetValueOrDefault("identity_uncertain", false).AsBool() ? "Object identity uncertain" : "Object lost";
            if (sample["valid"].AsBool())
            {
                _canvas.ObjectOutline = ObjectCorners(region, sample["matrix"].AsFloat64Array());
                status = sample.GetValueOrDefault("manual", false).AsBool()
                    ? "Object corrected" : $"Object match {sample.GetValueOrDefault("confidence", 0.0).AsDouble():P0}";
                if (sample.GetValueOrDefault("method", "").AsString() == FootageLearnedObject.Method)
                    status += " · learned score";
                else if (sample.GetValueOrDefault("method", "").AsString() == FootageLearnedObject.GeometryMethod)
                    status += " · learned location + measured geometry";
                if (sample.GetValueOrDefault("smoothed", false).AsBool()) status += " · smoothed (original confidence)";
            }
            _quality.Text = _quality.Text.Length == 0 ? status : _quality.Text + " · " + status;
        }
        else if (Math.Abs((active?.reference_time ?? document.object_reference_time) - document.cursor) <= .55 / FrameRate())
            _canvas.ObjectOutline = ObjectCorners(region, new[] { 1d, 0, 0, 0, 1, 0, 0, 0, 1 });
    }

    public override void _UnhandledKeyInput(InputEvent input)
    {
        if (!_canvas.DrawObjectRegion || input is not InputEventKey { Pressed: true, Keycode: Key.Escape }) return;
        _canvas.CancelRegion();
        _featureDrawMode = 0;
        GetViewport().SetInputAsHandled();
    }
}
