using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

[GlobalClass]
public partial class MotionTrackingWorkspace : Control
{
    [Signal] public delegate void document_changedEventHandler();
    [Signal] public delegate void tracking_savedEventHandler(string path, Resource document);
    [Signal] public delegate void use_track_in_sceneEventHandler(Resource document, string trackId);
    [Signal] public delegate void use_proxy_in_sceneEventHandler(Resource document, Mesh mesh);

    public MotionTrackingDocument document { get; private set; } = new();
    public Variant source { get; private set; }
    public string path { get; private set; } = "";
    public bool dirty { get; private set; }
    private Godot.Collections.Array<MotionTrackingDocument> _undo = new(), _redo = new();
    private long _saved;
    private readonly MotionTrackCanvas _canvas = new() { SizeFlagsVertical = Control.SizeFlags.ExpandFill, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
    private readonly ItemList _tracks = new() { CustomMinimumSize = new Vector2(170, 0), SizeFlagsVertical = Control.SizeFlags.ExpandFill };
    private readonly CheckButton _staticTrack = new()
    {
        Name = "UseStaticTrack",
        Text = "Use in camera solve",
        TooltipText = "Turn this off for points on moving subjects or reflections. The point remains available for tracking."
    };
    private readonly Label _title = new() { TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
    private readonly Label _status = new() { Name = "TrackingStatus", TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
    private readonly Label _quality = new();
    private readonly HSlider _timeline = new() { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, Step = .001 };
    private readonly MotionTrackingDiagnostics _diagnostics = new() { Name = "TrackingDiagnostics", Visible = false };
    private readonly SpinBox _time = new() { Step = .001, Suffix = " s", CustomMinimumSize = new Vector2(115, 0) };
    private readonly SpinBox _span = new() { MinValue = .1, MaxValue = 12, Step = .1, Value = 3, Suffix = " s" };
    private readonly SpinBox _radius = new() { MinValue = 4, MaxValue = 48, Step = 1, Value = 12, Suffix = " px" };
    private readonly SpinBox _search = new() { MinValue = 2, MaxValue = 192, Step = 1, Value = 28, Suffix = " px" };
    private readonly SpinBox _threshold = new() { MinValue = .3, MaxValue = .98, Step = .01, Value = .68 };
    private readonly CheckButton _recover = new()
    {
        Text = "Recover lost tracks", ButtonPressed = true,
        TooltipText = "Search after occlusion, retry periodically during longer losses, and retain explicit lost frames."
    };
    private readonly CheckButton _adaptScale = new()
    {
        Text = "Adapt to zoom",
        TooltipText = "Test larger and smaller feature patches when the match is weak."
    };
    private readonly CheckButton _adaptRotation = new()
    {
        Text = "Adapt to rotation",
        TooltipText = "Check rotated feature patches when a point turns between frames."
    };
    private readonly Button _forward = new() { Text = "Track forward" }, _backward = new() { Text = "Track backward" };
    private readonly Button _stop = new() { Text = "Stop", Disabled = true };
    private CancellationTokenSource? _work;
    private Settings _video = new();
    private bool _refreshing, _adding, _correcting;
    private bool _reconstructionReady;
    private readonly CheckButton _showReconstruction = new() { Text = "Show 3D reprojection", Disabled = true };
    private double _previewRetry;

    internal readonly record struct Sample(double Time, Vector2 Point, float Quality, bool Manual, bool Lost,
        bool Uncertain = false, bool Estimated = false, float ForwardBackwardError = -1)
    {
        internal bool Observed => !Lost && !Uncertain && !Estimated && Point.IsFinite() && double.IsFinite(Time);
    }

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var root = new VBoxContainer();
        AddChild(root);
        root.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        var menu = new HBoxContainer();
        root.AddChild(menu);
        menu.AddChild(_title);
        Button(menu, "Open…", OpenDocument);
        Button(menu, "Choose footage…", OpenFootage);
        menu.AddChild(_relinkFootage);
        _relinkFootage.Pressed += OpenRelinkFootage;
        Button(menu, "Save", save);
        Button(menu, "Save As…", () => SaveAs());
        Button(menu, "Undo", Undo);
        Button(menu, "Redo", Redo);
        Button(menu, "Export data…", ExportData);
        Button(menu, "To Scene", SendToScene);
        Button(menu, "Head pose to Scene", SendHeadPoseToScene);

        var tools = new HBoxContainer();
        root.AddChild(tools);
        Button(tools, "+ Point", () => { _adding = true; _correcting = false; _status.Text = "Click a feature in the footage."; });
        Button(tools, "Correct point", () => { _correcting = true; _adding = false; _status.Text = "Click the new position at the current time."; });
        Button(tools, "Detect points", () => RunWorker(0));
        Button(tools, "Solve plane", () => _ = SolvePlaneAsync());
        Button(tools, "Smooth plane…", OpenSmoothPlane);
        Button(tools, "Calibrate camera…", CalibrateCamera);
        Button(tools, "Smooth camera…", OpenSmoothCamera);
        Button(tools, "Solve two views…", OpenRelativeCamera);
        tools.AddChild(_backward);
        tools.AddChild(_forward);
        tools.AddChild(_stop);
        _backward.Pressed += () => RunWorker(-1);
        _forward.Pressed += () => RunWorker(1);
        _stop.Pressed += () => { Cancel(); _status.Text = "Tracking stopped."; };

        var content = new HBoxContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        root.AddChild(content);
        var sidebar = new VBoxContainer();
        content.AddChild(sidebar);
        sidebar.AddChild(new Label { Text = "POINT TRACKS" });
        Button(sidebar, "Auto-track points", () => _ = TrackAsync(1, detectAndTrack: true));
        Button(sidebar, "Track all forward", () => _ = TrackAllAsync(1));
        Button(sidebar, "Track all backward", () => _ = TrackAllAsync(-1));
        Button(sidebar, "Track all both ways", () => _ = TrackAllAsync(0));
        var landmarks = new HBoxContainer();
        sidebar.AddChild(landmarks);
        Button(landmarks, "Body landmarks…", () => OpenLandmarks(false));
        Button(sidebar, "Auto-track people…", OpenMultiPose);
        Button(landmarks, "Face landmarks…", () => OpenLandmarks(true));
        AddObjectTools(sidebar);
        sidebar.AddChild(_tracks);
        _tracks.ItemSelected += index =>
        {
            document.selected_track = _tracks.GetItemMetadata((int)index).AsString();
            RefreshStaticTrack();
            RefreshOverlay();
        };
        sidebar.AddChild(_staticTrack);
        _staticTrack.Toggled += SetStaticTrack;
        Button(sidebar, "Point tools…", OpenPointTools);
        Button(sidebar, "Smooth point copy…", OpenSmoothPointCopy);
        Button(sidebar, "Delete track", DeleteTrack);
        content.AddChild(_canvas);
        _canvas.PlacePoint = ClickPoint;
        var sidebarScroll = new ScrollContainer { CustomMinimumSize = new Vector2(220, 0),
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        content.AddChild(sidebarScroll);
        var settings = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        sidebarScroll.AddChild(settings);
        settings.AddChild(new Label { Text = "TRACKING" });
        Setting(settings, "Range", _span);
        _trackingDetail.AddItem("Fast (720 px)");
        _trackingDetail.AddItem("Detailed (1440 px)");
        _trackingDetail.AddItem("Source (budgeted)");
        _trackingDetail.Select(0);
        _trackingDetail.TooltipText = "Higher detail uses shorter tracking windows to preserve the frame memory limit. Feature and search radii are measured in analysis pixels.";
        Setting(settings, "Analysis detail", _trackingDetail);
        Setting(settings, "Feature radius", _radius);
        Setting(settings, "New feature limit", _featureLimit);
        Button(settings, "Feature regions…", OpenFeatureRegions);
        Setting(settings, "Search radius", _search);
        Setting(settings, "Minimum match", _threshold);
        settings.AddChild(_recover);
        settings.AddChild(_adaptScale);
        settings.AddChild(_adaptRotation);
        settings.AddChild(_quality);
        settings.AddChild(new HSeparator());
        settings.AddChild(new Label { Text = "RECONSTRUCTION" });
        Button(settings, "Camera to Scene", () =>
        {
            if (document.camera_samples.Count > 0) EmitSignal(SignalName.use_track_in_scene, document, "::camera::");
            else _status.Text = "Solve the camera from tracked points first.";
        });
        Button(settings, "Reconstruct 3D points", () => _ = ReconstructPoints());
        Button(settings, "Extend camera track", () => _ = ExtendCameraTrack());
        var fitLens = new CheckButton { Text = "Refine tangential distortion",
            TooltipText = "Include the lens offsets when refining camera poses and landmarks." };
        settings.AddChild(fitLens);
        var fitIntrinsics = new CheckButton { Text = "Refine focal length, center and radial distortion",
            TooltipText = "Fit the shared lens when static points cover enough of the image across solved frames." };
        settings.AddChild(fitIntrinsics);
        Button(settings, "Refine camera solve", () => _ = RefineCameraSolve(fitLens.ButtonPressed, fitIntrinsics.ButtonPressed));
        Button(settings, "Save lens preset…", () => _ = SaveLensPreset());
        Button(settings, "Calibrate lens from images…", () => CameraCalibrationImageSet.Open(this, Lens(document)));
        Button(settings, "Review checkerboard…", ReviewCameraCalibration);
        Button(settings, "Preview lens correction…", () => PreviewLens());
        Button(settings, "Align ground…", AlignGroundDialog);
        Button(settings, "Detect ground…", DetectGroundDialog);
        Button(settings, "Align to shot…", ChooseReferenceShot);
        Button(settings, "Match Light to Shadow…", MatchDirectionalLight);
        settings.AddChild(_showReconstruction);
        _showReconstruction.Toggled += _ => RefreshOverlay();
        Button(settings, "Review Reconstruction Accuracy…", OpenReprojectionReport);
        Button(settings, "Reconstruction Overlay…", OpenReconstructionOverlay);
        Button(settings, "3D points to Scene", () =>
        {
            if (ReconstructionCurrent(document)) EmitSignal(SignalName.use_track_in_scene, document, "::points::");
            else _status.Text = "Reconstruct the points from the current tracks and camera first.";
        });
        Button(settings, "Build Mesh from Depth…", BuildDepthMeshDialog);
        Button(settings, "Edit Depth Map…", ChooseDepthMapToEdit);
        Button(settings, "Inspect Point Cloud…", ChoosePointCloud);
        Button(settings, "Inspect Solved Points…", InspectSolvedPoints);
        Button(settings, "Open Reconstruction Preview…", ChooseReconstructionPreview);
        Button(settings, "Mesh from 3D Points…", BuildSparseMeshDialog);
        Button(settings, "Fit Planar Proxy…", FitPlaneProxyDialog);
        Button(settings, "Estimate Stereo Depth…", StereoDepthDialog);
        Button(settings, "Estimate Depth from Footage…", DepthSweepDialog);
        Button(settings, "Estimate Relative Depth…", OpenMonocularDepth);
        Button(settings, "Fuse aligned depth maps…", OpenAlignedDepthFusion);

        var timeline = new HBoxContainer();
        root.AddChild(timeline);
        timeline.AddChild(_play);
        _play.Pressed += () => { _playing = !_playing; _play.Text = _playing ? "Pause" : "Play"; SchedulePreview(); };
        Button(timeline, "‹", () => _ = StepFrameAsync(-1));
        Button(timeline, "›", () => _ = StepFrameAsync(1));
        Button(timeline, "Shot cuts…", () =>
        {
            var project = document;
            using var info = ActorVideo.info(project.footage);
            FootageShotCuts.Edit(this, project.cursor, info.GetValueOrDefault("duration", 0.0).AsDouble(), project.shot_cuts, cuts =>
            {
                if (document != project) return;
                Cancel(); // An in-flight worker must not commit observations using obsolete shot boundaries.
                var before = project.Snapshot();
                project.shot_cuts = cuts;
                Commit(before, true);
            }, project.footage, info.GetValueOrDefault("fps", 24.0).AsDouble());
        });
        var ruler = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        ruler.AddThemeConstantOverride("separation", 2);
        timeline.AddChild(ruler);
        ruler.AddChild(_diagnostics);
        _diagnostics.Seek = Seek;
        _diagnostics.Resized += _diagnostics.QueueRedraw;
        var sliderFrame = new MarginContainer();
        ruler.AddChild(sliderFrame);
        sliderFrame.AddChild(_timeline);
        _diagnostics.VisibilityChanged += () => sliderFrame.AddThemeConstantOverride("margin_left",
            _diagnostics.Visible ? MotionTrackingDiagnostics.LabelWidth : 0);
        timeline.AddChild(_time);
        _time.ValueChanged += Seek;
        _timeline.ValueChanged += Seek;
        root.AddChild(_status);
        VisibilityChanged += () =>
        {
            if (!IsVisibleInTree()) { Cancel(); CancelPreview(); _playing = false; _play.Text = "Play"; }
            else SchedulePreview();
        };
        Refresh();
    }

    public override void _ExitTree() { Cancel(); CancelPreview(); ResetPresentationIndex(); }

    private static void Button(Control parent, string text, Action run)
    {
        var button = new Button { Text = text };
        parent.AddChild(button);
        button.Pressed += run;
    }

    private static void Setting(Control parent, string title, Control input)
    {
        var row = new HBoxContainer();
        parent.AddChild(row);
        row.AddChild(new Label { Text = title, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        row.AddChild(input);
    }

    public Settings capture_state() => new()
    {
        ["document"] = document, ["undo"] = _undo, ["redo"] = _redo, ["path"] = path, ["saved"] = _saved,
        ["dirty"] = dirty, ["recover_short_gaps"] = _recover.ButtonPressed, ["adapt_to_zoom"] = _adaptScale.ButtonPressed,
        ["adapt_to_rotation"] = _adaptRotation.ButtonPressed, ["analysis_detail"] = _trackingDetail.Selected, ["feature_limit"] = _featureLimit.Value, ["object_tools_open"] = _objectTools.Visible
    };

    public void open_source(Variant value, Settings state)
    {
        Cancel();
        document = state.GetValueOrDefault("document", default(Variant)).As<MotionTrackingDocument>() ??
            (value.VariantType == Variant.Type.String
                ? ResourceLoader.Load<MotionTrackingDocument>(value.AsString(), cacheMode: ResourceLoader.CacheMode.Ignore)
                : value.AsGodotObject() as MotionTrackingDocument) ?? new MotionTrackingDocument();
        path = state.GetValueOrDefault("path", value.VariantType == Variant.Type.String ? value.AsString() : "").AsString();
        source = path.Length > 0 ? path : document;
        _undo = state.TryGetValue("undo", out var undo) ? undo.AsGodotArray<MotionTrackingDocument>() : new();
        _redo = state.TryGetValue("redo", out var redo) ? redo.AsGodotArray<MotionTrackingDocument>() : new();
        _saved = state.GetValueOrDefault("saved", Fingerprint()).AsInt64();
        dirty = state.GetValueOrDefault("dirty", false).AsBool();
        _recover.SetPressedNoSignal(state.GetValueOrDefault("recover_short_gaps", true).AsBool());
        _adaptScale.SetPressedNoSignal(state.GetValueOrDefault("adapt_to_zoom", false).AsBool());
        _adaptRotation.SetPressedNoSignal(state.GetValueOrDefault("adapt_to_rotation", false).AsBool());
        _trackingDetail.Select(Math.Clamp(state.GetValueOrDefault("analysis_detail", 0).AsInt32(), 0, 2));
        _featureLimit.SetValueNoSignal(Math.Clamp(state.GetValueOrDefault("feature_limit",18d).AsDouble(),1,64));
        _objectTools.Visible = state.GetValueOrDefault("object_tools_open",
            document.object_tracks.Count > 0 || document.object_region.HasArea()).AsBool();
        _adding = _correcting = false;
        ReadMedia();
        _status.Text = FootageStatus();
        Refresh();
    }

    private double FrameRate() => Math.Clamp(_video.GetValueOrDefault("fps",
        document.source_frame_rate > 0 && double.IsFinite(document.source_frame_rate) ? document.source_frame_rate : 24.0).AsDouble(), 1, 240);
    private double Duration() => _video.Count == 0 ? _offlineDuration : _video.GetValueOrDefault("duration", 0.0).AsDouble();
    private long Fingerprint() => unchecked((uint)GD.Hash(new Godot.Collections.Array
    {
        document.title, document.footage, document.source_bytes, document.source_modified, document.source_frame_size,
        document.source_frame_rate, document.source_duration, document.feature_region, document.camera_exclusion_regions, document.tracks, document.planar_samples, document.planar_original_samples, document.planar_smoothing_settings, document.planar_reference, document.camera_samples, document.camera_original_samples, document.camera_original_points, document.camera_smoothing_settings, document.shot_cuts,
        document.camera_fov, document.camera_aspect, document.camera_principal, document.camera_radial, document.camera_tangential, document.camera_projection,
        document.calibration_size, document.calibration_plane, document.calibration_report, document.planar_proxy_draft, document.reconstructed_points,
        document.metric_scale_known,
        document.object_region, document.object_reference_time, document.object_model, document.object_samples,
        document.object_tracks.Select(track => track.Fingerprint()).ToArray()
    }));

    private void ReadMedia()
    {
        ResetPresentationIndex();
        _footagePresent = document.footage.Length > 0 && Godot.FileAccess.FileExists(document.footage);
        _footagePoll = 1;
        _video = _footagePresent ? ActorVideo.info(document.footage) : new Settings();
        _offlineDuration = 0;
        if (_video.Count == 0)
        {
            double observations = SavedObservationEnd();
            double savedDuration = double.IsFinite(document.source_duration) ? document.source_duration : 0;
            _offlineDuration = Math.Max(savedDuration, observations > 0 ? observations + .001 : 0);
        }
        _playing = false;
        _play.Text = "Play";
        _canvas.Frame = null;
        _previewRetry = 0;
        SchedulePreview();
    }

    public override void _Process(double delta)
    {
        if (!IsVisibleInTree()) return;
        PollFootage(delta);
        if (_video.Count == 0) return;
        if (_playing)
        {
            double next = document.cursor + delta;
            if (next >= Duration()) { _playing = false; _play.Text = "Play"; }
            Seek(next);
        }
        else StepPreview(delta);
        if (_previewRetry < 0) return;
        _previewRetry -= delta;
        if (_previewRetry <= 0) RefreshFrame();
    }

    private void RefreshFrame()
    {
        if (_exactTime == document.cursor && _canvas.Frame != null) return;
        if (_video.Count == 0) { _canvas.Frame = null; _previewRetry = -1; }
        else
        {
            var texture = ActorVideo.frame(document.footage, document.cursor, true);
            if (texture != null) { _canvas.Frame = texture; _previewRetry = -1; }
            else _previewRetry = .09;
        }
        _canvas.QueueRedraw();
    }

    private void OpenFootage()
    {
        var expected = document;
        using var file = ActorProperty.create("video", "Footage", "");
        file.options["extensions"] = ActorVideo.extensions();
        var picker = ActorProjectFilePicker.open(this, file, "Choose footage", false);
        picker.Connect(ActorProjectFilePicker.SignalName.finished, Callable.From<string>(selected =>
        {
            if (selected.Length == 0 || selected == ActorProjectFilePicker.EMPTY_RESOURCE || !IsVisibleInTree() || document != expected) return;
            if (document.footage.Length == 0 ||
                document.tracks.Count == 0 && document.object_tracks.Count == 0 && document.object_samples.Count == 0 &&
                document.planar_samples.Count == 0 && document.camera_samples.Count == 0 && document.reconstructed_points.Count == 0 &&
                document.shot_cuts.Length == 0)
            {
                SetFootage(selected);
                return;
            }
            var replace = new ConfirmationDialog
            {
                Title = "Replace footage", OkButtonText = "Replace and clear tracking",
                DialogText = "Replacing footage clears the current tracking and solves. Use Relink footage to keep them when the original file has moved."
            };
            AddChild(replace);
            replace.Confirmed += () => { if (document == expected) SetFootage(selected); replace.QueueFree(); };
            replace.Canceled += replace.QueueFree;
            replace.PopupCentered(new Vector2I(495, 165));
        }), (uint)ConnectFlags.OneShot);
    }

    private void OpenDocument()
    {
        var property = ActorProperty.create("document", "Tracking project", "");
        property.options["extensions"] = new[] { "tres", "res" };
        property.options["native_resource_types"] = new[] { nameof(MotionTrackingDocument) };
        var picker = ActorProjectFilePicker.open(this, property, "Open tracking project", false);
        picker.Connect(ActorProjectFilePicker.SignalName.finished, Callable.From<string>(selected =>
        {
            if (selected.Length == 0 || selected == ActorProjectFilePicker.EMPTY_RESOURCE) return;
            if (ResourceLoader.Load(selected) is MotionTrackingDocument)
                GetTree().GetFirstNodeInGroup("actor_scene_tabs")?.Call("open_tracking", selected);
            else _status.Text = "Choose a motion tracking project.";
        }), (uint)ConnectFlags.OneShot);
    }

    internal bool SetFootage(string input)
    {
        var info = ActorVideo.info(input);
        if (info.Count == 0) { _status.Text = "The selected file does not contain readable video."; return false; }
        Cancel();
        ResetPresentationIndex();
        var before = document.Snapshot();
        if (document.footage != input) document.shot_cuts = Array.Empty<double>();
        document.footage = input;
        document.tracks.Clear();
        document.feature_region = default;
        document.camera_exclusion_regions = new();
        document.object_region = default;
        document.object_reference_time = 0;
        document.object_samples.Clear();
        document.object_tracks.Clear();
        document.selected_object_id = "";
        document.cursor = 0;
        document.selected_track = "";
        document.linked_actor_id = "";
        RememberMedia(input, info);
        _video = info;
        _offlineDuration = 0;
        _playing = false;
        _play.Text = "Play";
        _canvas.Frame = null;
        SchedulePreview();
        _status.Text = "";
        Commit(before);
        return true;
    }

    private void Commit(MotionTrackingDocument before, bool keepSolutions = false)
    {
        if (!keepSolutions)
        {
            document.planar_samples.Clear();
            document.planar_original_samples.Clear();
            InvalidateCameraSolve();
        }
        _undo.Add(before);
        if (_undo.Count > 24) _undo.RemoveAt(0);
        _redo.Clear();
        MarkChanged();
    }

    private void MarkChanged()
    {
        dirty = Fingerprint() != _saved;
        Refresh();
        EmitSignal(SignalName.document_changed);
    }

    private void Undo()
    {
        if (_undo.Count == 0) return;
        Cancel();
        _redo.Add(document.Snapshot());
        Restore(_undo[^1]);
        _undo.RemoveAt(_undo.Count - 1);
        MarkChanged();
    }

    private void Redo()
    {
        if (_redo.Count == 0) return;
        Cancel();
        _undo.Add(document.Snapshot());
        Restore(_redo[^1]);
        _redo.RemoveAt(_redo.Count - 1);
        MarkChanged();
    }

    private void Restore(MotionTrackingDocument snapshot)
    {
        bool changedSource = document.footage != snapshot.footage;
        document = snapshot;
        if (path.Length == 0) source = document;
        if (changedSource)
        {
            ReadMedia();
            _status.Text = FootageStatus();
        }
    }

    private Settings? Current() =>
        document.tracks.FirstOrDefault(track => track.GetValueOrDefault("id", "").AsString() == document.selected_track);

    private static bool IsStaticTrack(Settings track) => !track.GetValueOrDefault("exclude_camera", false).AsBool();

    private void RefreshStaticTrack()
    {
        var current = Current();
        _staticTrack.Disabled = current == null || _work != null;
        _staticTrack.SetPressedNoSignal(current != null && IsStaticTrack(current));
    }

    private void SetStaticTrack(bool included)
    {
        if (_work != null || Current() is not { } track || IsStaticTrack(track) == included)
        {
            RefreshStaticTrack();
            return;
        }
        var before = document.Snapshot();
        track["exclude_camera"] = !included;
        if (!included) RemoveStaticLandmarks(new HashSet<string> { document.selected_track });
        Commit(before, true);
        _status.Text = included ? "Point included in the next camera solve." :
            "Moving point excluded from the next camera solve. Existing camera poses are preserved.";
    }

    private void RemoveStaticLandmarks(HashSet<string> ids)
    {
        for (int i = document.reconstructed_points.Count - 1; i >= 0; i--)
            if (ids.Contains(document.reconstructed_points[i]["track_id"].AsString()))
                document.reconstructed_points.RemoveAt(i);
    }

    internal static List<Sample> ReadSamples(Settings track)
    {
        double[] times = track.GetValueOrDefault("times", Array.Empty<double>()).AsFloat64Array();
        Vector2[] positions = track.GetValueOrDefault("points", Array.Empty<Vector2>()).AsVector2Array();
        float[] quality = track.GetValueOrDefault("quality", Array.Empty<float>()).AsFloat32Array();
        int[] flags = track.GetValueOrDefault("flags", Array.Empty<int>()).AsInt32Array();
        float[] errors = track.GetValueOrDefault("fb_error", Array.Empty<float>()).AsFloat32Array();
        var samples = new List<Sample>(Math.Min(times.Length, positions.Length));
        for (int i = 0; i < Math.Min(times.Length, positions.Length); i++)
        {
            int flag = i < flags.Length ? flags[i] : 0;
            samples.Add(new Sample(times[i], positions[i], i < quality.Length ? quality[i] : 1, (flag & 1) != 0, (flag & 2) != 0, (flag & 4) != 0, (flag & 8) != 0,
                i < errors.Length ? errors[i] : -1));
        }
        return samples;
    }

    private static void Store(Settings track, List<Sample> samples)
    {
        samples.Sort((a, b) => a.Time.CompareTo(b.Time));
        track["times"] = samples.Select(sample => sample.Time).ToArray();
        track["points"] = samples.Select(sample => sample.Point).ToArray();
        track["quality"] = samples.Select(sample => sample.Quality).ToArray();
        track["flags"] = samples.Select(SampleFlags).ToArray();
        track["fb_error"] = samples.Select(sample => sample.ForwardBackwardError).ToArray();
    }

    private void AddPoint(Vector2 point, double time)
    {
        string id = ActorData.new_id();
        var track = new Settings { ["id"] = id, ["title"] = $"Point {document.tracks.Count + 1}" };
        Store(track, new List<Sample> { new(time, point, 1, true, false) });
        document.tracks.Add(track);
        document.selected_track = id;
    }

    internal void ClickPoint(Vector2 point)
    {
        if (_video.Count == 0 || _work != null || !point.IsFinite() ||
            point.X < 0 || point.X > 1 || point.Y < 0 || point.Y > 1) return;
        if (_correcting && Current() is { } selected)
        {
            if (TrackLocked(selected)) { _status.Text = "Unlock this track before correcting it."; return; }
            var before = document.Snapshot();
            ApplyPointOverride(selected, new Sample(document.cursor, point, 1, true, false), .5 / FrameRate());
            _correcting = false;
            CommitPointEdit(before, selected);
            return;
        }
        if (!_adding)
        {
            var near = document.tracks
                .Where(track => !track.GetValueOrDefault("hidden", false).AsBool() && ReadSamples(track).Any(s => Math.Abs(s.Time - document.cursor) < .75 / FrameRate()
                    && point.DistanceSquaredTo(s.Point) < .0016f)).FirstOrDefault();
            if (near != null)
            {
                document.selected_track = near["id"].AsString();
                Refresh();
                return;
            }
        }
        if (FeatureTrackCount(document) >= 64) { _status.Text = "This project already has 64 point tracks."; return; }
        var snapshot = document.Snapshot();
        AddPoint(point, document.cursor);
        _adding = false;
        Commit(snapshot);
    }

    private void DeleteTrack()
    {
        if (Current() is not { } track || TrackLocked(track)) return;
        Cancel();
        var before = document.Snapshot();
        document.tracks.Remove(track);
        document.selected_track = "";
        CommitPointEdit(before, track);
    }

    private void Seek(double time)
    {
        if (_refreshing) return;
        document.cursor = Math.Clamp(time, 0, Math.Max(0, Duration() - .0001));
        SchedulePreview();
        _refreshing = true;
        _timeline.SetValueNoSignal(document.cursor);
        _time.SetValueNoSignal(document.cursor);
        _diagnostics.SetCursor(document.cursor);
        _refreshing = false;
        RefreshFrame();
        RefreshOverlay();
    }

    private void Refresh()
    {
        _title.Text = (dirty ? "•  " : "") + document.title + (document.footage.Length == 0 ? "" : "  /  " + document.footage.GetFile());
        _refreshing = true;
        double duration = Duration();
        _timeline.MaxValue = _time.MaxValue = duration;
        _timeline.SetValueNoSignal(document.cursor);
        _time.SetValueNoSignal(document.cursor);
        _tracks.Clear();
        foreach (var track in document.tracks)
        {
            int index = _tracks.ItemCount;
            string group = track.GetValueOrDefault("track_group", "").AsString();
            _tracks.AddItem((group.Length > 0 ? group + " / " : "") + track.GetValueOrDefault("title", "Point").AsString() +
                (IsStaticTrack(track) ? "" : " · moving") + (TrackLocked(track) ? " · locked" : "") +
                (track.GetValueOrDefault("hidden", false).AsBool() ? " · hidden" : ""));
            _tracks.SetItemMetadata(index, track["id"]);
            if (document.selected_track == track["id"].AsString()) _tracks.Select(index);
        }
        _refreshing = false;
        _forward.Disabled = _backward.Disabled = _work != null || Current() == null || _video.Count == 0;
        _play.Disabled = _video.Count == 0;
        _relinkFootage.Visible = document.footage.Length > 0;
        _relinkFootage.TooltipText = _video.Count == 0 ? FootageStatus() : document.footage;
        _stop.Disabled = _work == null;
        RefreshStaticTrack();
        RefreshObjectControls();
        _reconstructionReady = ReconstructionCurrent(document);
        _showReconstruction.Disabled = !_reconstructionReady;
        using var selected = Current();
        _diagnostics.UpdateTracks(document, selected, duration, FrameRate());
        _diagnostics.SetCursor(document.cursor);
        RefreshFrame();
        RefreshOverlay();
    }

    private void RefreshOverlay()
    {
        var markers = new List<(Vector2 Point, bool Selected, bool Lost)>();
        _canvas.FeatureRegion = document.feature_region;
        _canvas.CameraExclusions = document.camera_exclusion_regions.ToArray();
        var observations = new Dictionary<string, Vector2>();
        using var active = Current();
        bool face = (active?.GetValueOrDefault("face_group", "").AsString() ?? "").Length > 0;
        string kind = face ? "face" : "body";
        string groupField = kind + "_group", jointField = kind + "_joint";
        string group = active?.GetValueOrDefault(groupField, "").AsString() ?? "";
        var joints = new Vector2?[face ? FootageFaceLandmarks.Names.Length : FootageBodyLandmarks.Names.Length];
        double tolerance = .7 / FrameRate();
        bool reproject = _reconstructionReady && _showReconstruction.ButtonPressed;
        _canvas.Trail = Array.Empty<Vector2[]>();
        _quality.Text = "";
        foreach (var track in document.tracks)
        {
            var samples = ReadSamples(track);
            if (samples.Count == 0) continue;
            var sample = samples.MinBy(item => Math.Abs(item.Time - document.cursor));
            bool selected = track["id"].AsString() == document.selected_track;
            if (Math.Abs(sample.Time - document.cursor) < tolerance)
            {
                if (sample.Point.IsFinite() && (!track.GetValueOrDefault("hidden", false).AsBool() || selected))
                    markers.Add((sample.Point, selected, sample.Lost));
                int joint = track.GetValueOrDefault(jointField, -1).AsInt32();
                if (group.Length > 0 && joint >= 0 && joint < joints.Length && !sample.Lost && sample.Point.IsFinite() &&
                    track.GetValueOrDefault(groupField, "").AsString() == group)
                    joints[joint] = sample.Point;
                if (reproject && sample.Observed) observations[track["id"].AsString()] = sample.Point;
            }
            if (!selected) continue;
            var trail = new List<Vector2[]>();
            var segment = new List<Vector2>();
            foreach (var entry in samples)
            {
                if (Math.Abs(entry.Time - document.cursor) > .5) continue;
                if (!entry.Lost) segment.Add(entry.Point);
                else if (segment.Count > 0) { trail.Add(segment.ToArray()); segment.Clear(); }
            }
            if (segment.Count > 0) trail.Add(segment.ToArray());
            _canvas.Trail = trail;
            _quality.Text = Math.Abs(sample.Time - document.cursor) >= tolerance ? "Point · no sample at this time" :
                sample.Uncertain ? "Identity uncertain · lost" : sample.Lost ? "Lost · correct this frame" :
                sample.Estimated ? "Interpolated estimate · not measured" : sample.Manual ? "Manual key" : face ? "Face landmark" :
                group.Length > 0 ? $"Model score {sample.Quality:P0}" : $"Match {sample.Quality:P0}";
            if (sample.Observed && float.IsFinite(sample.ForwardBackwardError) && sample.ForwardBackwardError >= 0)
                _quality.Text += $" · FB {sample.ForwardBackwardError:F2} analysis px";
            if (track.GetValueOrDefault("derived_from_track", "").AsString().Length > 0 &&
                track.GetValueOrDefault("smoothing_strength", 0d).AsDouble() > 0)
                _quality.Text += " · smoothed (original score)";
        }
        _canvas.Markers = markers;
        _canvas.Skeleton = (face ? FootageFaceLandmarks.Connections : FootageBodyLandmarks.Bones)
            .Where(edge => joints[edge.Start].HasValue && joints[edge.End].HasValue)
            .Select(edge => (joints[edge.Start]!.Value, joints[edge.End]!.Value)).ToArray();
        if (face) ShowFaceMeasurements(joints, group, tolerance);
        if (reproject && CameraAt(document, document.cursor, .75 / FrameRate()) is { } camera)
        {
            var lens = Lens(document);
            var picture = new Rect2(Vector2.Zero, Vector2.One);
            _canvas.Reconstructed = document.reconstructed_points
                .Select(point => new MotionTrackCanvas.Reprojection(
                    FootageCameraCalibration.Project(lens, camera, point["position"].AsVector3()),
                    observations.TryGetValue(point["track_id"].AsString(), out var position) && picture.HasPoint(position) ? position : null))
                .Where(point => point.Predicted.IsFinite() && picture.HasPoint(point.Predicted)).ToArray();
            var dimensions = new Vector2(_video.GetValueOrDefault("width", 1).AsSingle(), _video.GetValueOrDefault("height", 1).AsSingle());
            if (Math.Abs(_video.GetValueOrDefault("rotation", 0).AsInt32()) % 180 == 90)
                dimensions = new Vector2(dimensions.Y, dimensions.X);
            var errors = _canvas.Reconstructed.Where(point => point.Observed.HasValue)
                .Select(point => ((point.Predicted - point.Observed!.Value) * dimensions).LengthSquared()).ToArray();
            if (errors.Length > 0)
            {
                string metric = $"Reprojection RMS {Math.Sqrt(errors.Average()):F2} px";
                _quality.Text = _quality.Text.Length > 0 ? _quality.Text + " · " + metric : metric;
            }
        }
        else _canvas.Reconstructed = Array.Empty<MotionTrackCanvas.Reprojection>();
        _canvas.Plane = PlaneAt(document, document.cursor, .75 / FrameRate());
        RefreshGeometryOverlay();
        RefreshObjectOutline();
        _canvas.QueueRedraw();
    }

    private void Cancel()
    {
        var operation = _work;
        _work = null;
        // Clear the editor reference before notifying callbacks. A failed
        // or exiting worker may already have disposed its own token source.
        try { operation?.Cancel(); }
        catch (ObjectDisposedException) { }
        _canvas.CancelRegion();
        _featureDrawMode = 0;
        _objectModel.Disabled = false;
        _objectPicker.Disabled = document.object_tracks.Count == 0;
        _objectName.Editable = true;
        if (IsInsideTree())
        {
            _stop.Disabled = true;
            _forward.Disabled = _backward.Disabled = Current() == null || _video.Count == 0;
            RefreshStaticTrack();
        }
    }

    private void RunWorker(int direction) => _ = TrackAsync(direction);

    internal async Task TrackAsync(int direction, bool detectAndTrack = false)
    {
        if (_work != null || _video.Count == 0) return;
        var selected = Current();
        var originalSamples = selected != null ? ReadSamples(selected) : new List<Sample>();
        bool detect = direction == 0 || detectAndTrack;
        if (!detect && (originalSamples.Count == 0 || selected == null || TrackLocked(selected))) return;
        double cursor = document.cursor;
        // Never seed a new shot from a nearby observation in another shot.
        var candidates = originalSamples.Where(item => item.Observed &&
            FootageShotCuts.SameShot(document.shot_cuts, item.Time, cursor)).ToArray();
        if (!detect && candidates.Length == 0)
        { _status.Text = "Correct a point in this shot before tracking this section."; return; }
        var seed = detect ? new Sample(cursor, Vector2.Zero, 1, true, false)
            : candidates.MinBy(item => Math.Abs(item.Time - cursor));
        if (detect && FeatureTrackCount(document) >= 64) { _status.Text = "The document already has 64 point tracks."; return; }
        var previewSize = TrackingDimensions();
        int width = previewSize.X, height = previewSize.Y;
        int maximumFrames = Math.Min(FootageTrackingDecode.FrameLimit, FootageTrackingDecode.MemoryBudget / (width * height));
        double fps = FrameRate(), length = Math.Min(_span.Value, Math.Max(1.05 / fps, (maximumFrames - 3) / fps));
        var project = document;
        // Snapshot editor state before handing tracking work to a worker.
        double[] shotCuts = (double[])project.shot_cuts.Clone();
        double from = Math.Max(0, seed.Time - (direction < 0 ? length : .7 / fps));
        double to = Math.Min(Duration(), seed.Time + (direction > 0 ? length : 1.2 / fps));
        var shot = FootageShotCuts.Bounds(shotCuts, seed.Time);
        // Keep a small amount on the other side so the UI can report that the
        // tracker stopped at a cut, without decoding an entire unrelated shot.
        if (double.IsFinite(shot.Start)) from = Math.Max(from, shot.Start - 1.2 / fps);
        if (double.IsFinite(shot.End)) to = Math.Min(to, shot.End + 1.2 / fps);
        if (to <= from) return;
        string decoder = ActorVideo.executable("ffmpeg"), input = ProjectSettings.GlobalizePath(document.footage);
        int radius = (int)_radius.Value, search = (int)_search.Value;
        double threshold = _threshold.Value;
        Rect2 featureRegion = project.feature_region;
        Rect2[] masks = project.camera_exclusion_regions.ToArray();
        int detectionLimit = (int)_featureLimit.Value;
        bool recover = _recover.ButtonPressed;
        bool adaptScale = _adaptScale.ButtonPressed;
        bool adaptRotation = _adaptRotation.ButtonPressed;
        using var operation = new CancellationTokenSource();
        _work = operation;
        _backward.Disabled = _forward.Disabled = true;
        _stop.Disabled = false;
        _status.Text = "Tracking…";
        _playing = false;
        _play.Text = "Play";
        try
        {
            var frames = await FootageTrackingDecode.Read(decoder, input, width, height, from, to, operation.Token, lowResource: true);
            if (frames.Count == 0) throw new InvalidOperationException("No original video frames were decoded in range.");
            int first = NearestFrameInShot(frames, seed.Time, shotCuts);
            if (first < 0) throw new InvalidOperationException("No decoded frame is available in this shot.");
            var dimensions = new Vector2(width, height);
            if (detect)
            {
                double at = frames[first].Seconds;
                var existing = project.tracks.Select(track => ReadSamples(track)
                    .FirstOrDefault(sample => !sample.Lost && Math.Abs(sample.Time - at) <= .35 / fps))
                    .Where(sample => sample.Quality > 0).Select(sample => sample.Point * dimensions).ToArray();
                int count = Math.Min(detectionLimit, 64 - FeatureTrackCount(project));
                var batches = await Task.Run(() =>
                {
                    Rect2I? region = featureRegion.HasArea() ? new Rect2I((Vector2I)(featureRegion.Position * dimensions),
                        (Vector2I)(featureRegion.Size * dimensions)) : null;
                    var points = FootagePointTracker.Detect(frames[first].Image, Math.Min(80, Math.Max(48, count * 2)),
                            region, operation.Token, point => FeatureAllowed(point / dimensions, featureRegion, masks))
                        .Where(point => point.X >= radius + 1 && point.Y >= radius + 1 &&
                            point.X < width - radius - 1 && point.Y < height - radius - 1 &&
                            existing.All(other => other.DistanceSquaredTo(point) >= 36))
                        .Take(count);
                    var result = new List<List<Sample>>();
                    foreach (var point in points)
                    {
                        operation.Token.ThrowIfCancellationRequested();
                        var anchor = new Sample(at, point / dimensions, 1, true, false);
                        var history = detectAndTrack
                            ? TrackFrames(frames, first, direction, anchor, Array.Empty<Sample>(), dimensions,
                                radius, search, threshold, recover, operation.Token, adaptScale, adaptRotation, shotCuts)
                            : new List<Sample> { anchor };
                        if (!detectAndTrack || history.Count(sample => !sample.Lost) > 1) result.Add(history);
                    }
                    return result;
                }, operation.Token);
                if (project != document || _work != operation) return;
                if (batches.Count == 0)
                {
                    _status.Text = "No additional reliable features found.";
                    return;
                }
                var snapshot = document.Snapshot();
                foreach (var history in batches)
                {
                    AddPoint(history[0].Point, at);
                    Store(document.tracks[^1], history);
                }
                document.cursor = Math.Clamp(at, 0, Duration());
                _status.Text = detectAndTrack ? $"Tracked {batches.Count} new features." : $"Detected {batches.Count} features.";
                Commit(snapshot);
                return;
            }
            var manual = originalSamples.Where(sample => sample.Manual).ToArray();
            var tracked = await Task.Run(() => TrackFrames(frames, first, direction, seed, manual, dimensions,
                radius, search, threshold, recover, operation.Token, adaptScale, adaptRotation, shotCuts), operation.Token);
            if (project != document || _work != operation || selected == null) return;
            var before = document.Snapshot();
            MergeTrackingResult(selected, originalSamples, tracked, frames.Select(frame => frame.Seconds).ToArray(), shotCuts);
            document.cursor = Math.Clamp(tracked[^1].Time, 0, Duration());
            int lost = tracked.Count(sample => sample.Lost);
            _status.Text = tracked[^1].Lost ? "Track lost · correct the highlighted frame and continue."
                : lost > 0 ? $"Tracked {tracked.Count - lost} frames · {lost} marked lost." : $"Tracked {tracked.Count} source frames.";
            if (!tracked[^1].Lost && StoppedAtShotCut(frames, tracked[^1].Time, direction, shotCuts))
                _status.Text += " · stopped at shot cut";
            CommitPointEdit(before, selected);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (_work == operation && IsInsideTree()) _status.Text = error.Message; }
        finally
        {
            if (_work == operation && IsInsideTree()) { _work = null; SchedulePreview(); Refresh(); }
        }
    }

    internal static List<Sample> TrackFrames(IReadOnlyList<FootageTrackingDecode.TimedFrame> frames, int first,
        int direction, Sample seed, Sample[] manual, Vector2 dimensions, int radius, int search,
        double threshold, bool recover, CancellationToken cancellation, bool adaptScale = false, bool adaptRotation = false,
        double[]? shotCuts = null)
    {
        const int frequentRecoveryFrames = 8;
        const int recoveryInterval = 4;
        if (direction is not (-1 or 1)) throw new ArgumentOutOfRangeException(nameof(direction));
        var point = seed.Point * dimensions;
        var velocity = Vector2.Zero;
        int trusted = first, lost = 0;
        // Manual keys may have been placed at a subframe time. Preserve that
        // authored timestamp instead of creating a second key on the decoded frame.
        var samples = new List<Sample> { seed.Manual ? seed : seed with { Time = frames[first].Seconds } };
        var anchors = ManualFrameAnchors(frames.Select(frame => frame.Seconds).ToArray(), manual,
            shotCuts ?? Array.Empty<double>());
        for (int index = first + direction; index >= 0 && index < frames.Count; index += direction)
        {
            cancellation.ThrowIfCancellationRequested();
            var frame = frames[index];
            // A cut starts a different shot. Do not manufacture a match or
            // automatically reacquire an unrelated feature across it.
            if (shotCuts is { Length: > 0 } && !FootageShotCuts.SameShot(shotCuts, frames[first].Seconds, frame.Seconds)) break;
            if (anchors.TryGetValue(index, out var anchor))
            {
                if (!anchor.Observed)
                {
                    samples.Add(anchor);
                    lost++;
                    continue; // Never use an occluded or interpolated key as an image template.
                }
                point = anchor.Point * dimensions;
                velocity = Vector2.Zero;
                trusted = index;
                lost = 0;
                samples.Add(anchor);
                continue;
            }

            // Long occlusions stay explicitly lost. After eight consecutive
            // attempts, retry periodically rather than exhausting the CPU on
            // every frame; a manual key always takes precedence.
            if (lost >= frequentRecoveryFrames && lost % recoveryInterval != 0)
            {
                samples.Add(new Sample(frame.Seconds, point / dimensions, 0, false, true));
                lost++;
                continue;
            }
            int bounds = lost == 0 ? search : Math.Max(search, Math.Min(96, search + Math.Min(lost, 24) * 4));
            double elapsed = frame.Seconds - frames[trusted].Seconds;
            var estimate = point + (velocity * (float)elapsed).LimitLength(bounds);
            double confidence = lost == 0 ? threshold : Math.Min(.995, Math.Max(.83, threshold + .07));
            var match = FootagePointTracker.Track(frames[trusted].Image, frame.Image, point, estimate, radius, bounds,
                confidence, cancellation, adaptScale, adaptRotation);
            if (!match.Found)
            {
                samples.Add(new Sample(frame.Seconds, point / dimensions, (float)match.Quality, false, true));
                if (!recover) break;
                lost++;
                continue;
            }

            velocity = Math.Abs(elapsed) > .000001 ? (match.Position - point) / (float)elapsed : Vector2.Zero;
            point = match.Position;
            trusted = index;
            lost = 0;
            samples.Add(new Sample(frame.Seconds, point / dimensions, (float)match.Quality, false, false,
                ForwardBackwardError: double.IsFinite(match.ReprojectionError) ? (float)match.ReprojectionError : -1));
        }
        return samples;
    }

    internal static Dictionary<int, Sample> ManualFrameAnchors(double[] times, Sample[] manual, double[] cuts)
    {
        var anchors = new Dictionary<int, Sample>();
        if (times.Length == 0) return anchors;
        foreach (var correction in manual)
        {
            if (!correction.Manual || !correction.Point.IsFinite() ||
                !double.IsFinite(correction.Time)) continue;
            int at = Array.BinarySearch(times, correction.Time);
            if (at < 0) at = ~at;
            int nearest = -1;
            foreach (int candidate in new[] { at - 1, at })
            {
                if (candidate < 0 || candidate >= times.Length ||
                    !FootageShotCuts.SameShot(cuts, correction.Time, times[candidate])) continue;
                if (nearest < 0 || Math.Abs(times[candidate] - correction.Time) < Math.Abs(times[nearest] - correction.Time))
                    nearest = candidate;
            }
            if (nearest < 0) continue;
            double time = times[nearest];
            // Variable-rate footage needs the midpoint on the appropriate
            // side, not a single nominal or minimum neighboring duration.
            double interval = correction.Time < time
                ? nearest > 0 ? time - times[nearest - 1] : nearest + 1 < times.Length ? times[nearest + 1] - time : 0
                : nearest + 1 < times.Length ? times[nearest + 1] - time : nearest > 0 ? time - times[nearest - 1] : 0;
            double tolerance = Math.Max(.00001, interval * .5);
            double distance = Math.Abs(correction.Time - time);
            if (distance > tolerance + .00001) continue;
            if (!anchors.TryGetValue(nearest, out var existing) || distance < Math.Abs(existing.Time - time))
                anchors[nearest] = correction;
        }
        return anchors;
    }

    private static bool StoppedAtShotCut(IReadOnlyList<FootageTrackingDecode.TimedFrame> frames, double time,
        int direction, double[] cuts)
    {
        if (cuts.Length == 0 || frames.Count == 0) return false;
        int current = Enumerable.Range(0, frames.Count).MinBy(index => Math.Abs(frames[index].Seconds - time));
        int next = current + direction;
        return next >= 0 && next < frames.Count && !FootageShotCuts.SameShot(cuts, frames[current].Seconds, frames[next].Seconds);
    }

    private static int NearestFrameInShot(IReadOnlyList<FootageTrackingDecode.TimedFrame> frames, double time, double[] cuts)
    {
        int best = -1;
        for (int i = 0; i < frames.Count; i++)
        {
            if (!FootageShotCuts.SameShot(cuts, time, frames[i].Seconds)) continue;
            if (best < 0 || Math.Abs(frames[i].Seconds - time) < Math.Abs(frames[best].Seconds - time)) best = i;
        }
        return best;
    }

    public void save()
    {
        if (path.Length == 0) SaveAs();
        else save_to(path);
    }

    private async void SaveAs()
    {
        var current = document;
        var result = await GodotRequest.Resolve(this, ActorProjectResourceSaveDialog.pick(this, "Save motion tracking",
            "Motion Tracking", "tres", false, new[] { "tres", "res" }, current));
        if (!GodotObject.IsInstanceValid(this) || !IsInsideTree() || current != document ||
            result.VariantType != Variant.Type.Dictionary) return;
        using var selection = result.AsGodotDictionary();
        string destination = selection.GetValueOrDefault("path", "").AsString();
        if (!selection.GetValueOrDefault("cancelled", true).AsBool() && destination.Length > 0) save_to(destination);
    }

    public int save_to(string destination)
    {
        var error = ResourceSaver.Save(document, destination);
        if (error != Error.Ok) { _status.Text = $"Could not save tracking ({error})."; return (int)error; }
        path = destination;
        source = path;
        _saved = Fingerprint();
        dirty = false;
        _status.Text = "Tracking project saved.";
        Refresh();
        EmitSignal(SignalName.tracking_saved, path, document);
        LocalProjectFilesystem.update_root_folder();
        return (int)Error.Ok;
    }

    private void SendToScene()
    {
        if (Current() is not { } track || ReadSamples(track).Count(sample => !sample.Lost) == 0)
        { _status.Text = "Select a track with a valid point."; return; }
        EmitSignal(SignalName.use_track_in_scene, document, track["id"].AsString());
    }

    private void SendHeadPoseToScene()
    {
        using var selected = Current();
        string group = selected?.GetValueOrDefault("face_group", "").AsString() ?? "";
        using var pose = group.Length == 0 ? null : FindHeadPoseTrack(document, group);
        if (pose == null)
        {
            _status.Text = "Select a face with tracked head orientation.";
            return;
        }
        EmitSignal(SignalName.use_track_in_scene, document, "::head::" + group);
    }

}
