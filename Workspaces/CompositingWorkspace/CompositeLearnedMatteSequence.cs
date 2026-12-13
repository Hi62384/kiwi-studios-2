using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

// Disk-backed foreground estimates on native presentation timestamps. The
// working raster and one inference are retained, not the complete video.
internal static class CompositeLearnedMatteSequence
{
    internal sealed record Batch(string Folder, double Start, double End, Vector2I Size, List<CompositePaintedMatte.Frame> Frames)
    {
        internal (ulong Modified, long Length) SourceStamp { get; init; }
        internal CompositeFootageDecoder.Fields Fields { get; init; }
        internal string TrackId { get; init; } = "";
        internal int MissingTrackFrames { get; set; }
        internal CompositeSelectedSubject.Selection? SubjectSelection { get; init; }
    }

    internal const long MaximumOutputBytes = 2L * 1024 * 1024 * 1024;

    internal static double[] Plan(CompositeFootageDecoder.Index index, double start, double end)
    {
        if (index.Times.Length == 0 || !double.IsFinite(start) || !double.IsFinite(end) || start < 0 || end <= start)
            throw new ArgumentException("Select a nonempty source-time range.");
        int first = index.Ordinal(index.At(start));
        if (first < 0) throw new InvalidDataException("The source presentation index is invalid.");
        var times = new List<double>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        for (int i = first; i < index.Times.Length && index.Times[i] < end - .0000005; i++)
        {
            double at = index.Times[i];
            if (!double.IsFinite(at) || at < 0 || !keys.Add(CompositePaintedMatte.At(at)))
                throw new InvalidDataException("The footage contains invalid or indistinguishable presentation times.");
            if (times.Count == CompositePaintedMatte.MaximumFrames)
                throw new InvalidOperationException($"This range exceeds {CompositePaintedMatte.MaximumFrames} source frames. Choose a shorter range.");
            times.Add(at);
        }
        if (times.Count == 0) throw new InvalidOperationException("No presentation frames fall inside this range.");
        return times.ToArray();
    }

    internal static async Task<Batch> Generate(string source, string model, string destination,
        string ffmpeg, string ffprobe, Vector2I size, double start, double end,
        CompositeInputColor.Profile profile, CompositeFootageDecoder.Fields fields,
        float shift, float feather, IProgress<string>? progress, CancellationToken cancel,
        CompositeSubjectTrackGuide? guide = null, CompositeSelectedSubject.Selection? selection = null)
    {
        cancel.ThrowIfCancellationRequested();
        if (size.X < 1 || size.Y < 1 || Math.Max(size.X, size.Y) > 1024)
            throw new ArgumentException("Use an analysis raster no larger than 1024 pixels per side.");
        if (!Directory.Exists(destination)) throw new DirectoryNotFoundException("Choose an existing matte destination folder.");
        if (!float.IsFinite(shift) || !float.IsFinite(feather)) throw new ArgumentException("Invalid matte edge settings.");
        var sourceStamp = CompositingEvaluator.TrackingFileStamp(source);
        if (sourceStamp.Modified == 0 || sourceStamp.Length <= 0)
            throw new IOException("The source footage is missing or unreadable.");
        progress?.Report("Reading source timestamps…");
        CompositeFootageDecoder.Index index;
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            index = await CompositeFootageDecoder.ReadIndex(ffprobe, source, timeout.Token).ConfigureAwait(false);
        }
        var times = Plan(index, start, end);
        if (guide != null && selection != null) throw new ArgumentException("Choose one subject selection mode.");
        var selector = selection == null ? null : new CompositeSelectedSubject(selection);
        string folder = Path.Combine(destination, "SubjectMatte-" + Guid.NewGuid().ToString("N"));
        var batch = new Batch(folder, start, end, size, new List<CompositePaintedMatte.Frame>(times.Length))
        { SourceStamp = sourceStamp, Fields = fields, TrackId = guide?.Id ?? (selector == null ? "" : CompositeSelectedSubject.ModeId),
            SubjectSelection = selection };
        long outputBytes = 0;
        bool complete = false;
        try
        {
            using var session = new LocalOnnxSession(model);
            Directory.CreateDirectory(folder);
            var color = index.Color with { Interpretation = profile };
            for (int i = 0; i < times.Length; i++)
            {
                cancel.ThrowIfCancellationRequested();
                double at = times[i];
                progress?.Report($"Analyzing {i + 1}/{times.Length} · {at:F3} s");
                var region = guide == null ? new Rect2I(Vector2I.Zero, size) : guide.RegionAt(at, size);
                using var inferred = region.HasArea() ? await InferFrame(at, region).ConfigureAwait(false) : null;
                using var empty = inferred == null ? Image.CreateEmpty(size.X, size.Y, false, Image.Format.Rgba8) : null;
                var image = inferred ?? empty!;
                if (inferred == null)
                {
                    batch.MissingTrackFrames++;
                    progress?.Report($"Frame {i + 1}/{times.Length}: subject lost or uncertain; writing an empty matte.");
                }
                cancel.ThrowIfCancellationRequested();
                string path = Path.Combine(folder, $"matte-{i:D4}.png");
                batch.Frames.Add(new(CompositePaintedMatte.At(at), at, path));
                if (image.SavePng(path) != Error.Ok) throw new IOException("Could not save " + Path.GetFileName(path));
                outputBytes += new FileInfo(path).Length;
                if (outputBytes > MaximumOutputBytes)
                    throw new IOException("This matte sequence exceeds the 2 GiB output limit. Use a shorter range or smaller analysis raster.");
            }
            if (batch.MissingTrackFrames == times.Length)
                throw new InvalidOperationException("The selected subject has no reliable observations in the requested range.");
            cancel.ThrowIfCancellationRequested();
            if (CompositingEvaluator.TrackingFileStamp(source) != sourceStamp)
                throw new IOException("The source footage changed during matte analysis.");
            complete = true;
            return batch;

            async Task<Image?> InferFrame(double at, Rect2I region)
            {
                byte[] rgba;
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel))
                {
                    timeout.CancelAfter(TimeSpan.FromSeconds(30));
                    rgba = await CompositeFootageDecoder.Decode(ffmpeg, source, at, size.X, size.Y,
                        timeout.Token, color, fields).ConfigureAwait(false);
                }
                if (color.LinearDecode) rgba = MotionTrackingWorkspace.LinearProjectionBytes(rgba, size.X, size.Y, cancel);
                var crop = CompositeSubjectTrackGuide.Crop(rgba, size, region);
                var result = CompositeSubjectMatte.Predict(session, crop, region.Size.X, region.Size.Y, cancel);
                if (selector != null)
                {
                    var selected = selector.Select(result, rgba, size, at, cancel);
                    if (selected == null) return null;
                    result = selected.Value;
                }
                return CompositeSubjectMatte.SoftMatte(result, size, region, shift, feather);
            }
        }
        finally { if (!complete) Discard(batch); }
    }

    internal static void Discard(Batch batch)
    {
        // Only remove files created by this exact job. Do not recursively
        // delete a user-selected directory or destroy files retained for redo.
        foreach (var frame in batch.Frames)
        {
            try { File.Delete(frame.Path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        try { if (Directory.Exists(batch.Folder)) Directory.Delete(batch.Folder, false); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal static void SetSettings(Settings settings, Batch batch, string videoId, string source, string projectRoot)
    {
        if (batch.Frames.Count is < 1 or > CompositePaintedMatte.MaximumFrames ||
            !double.IsFinite(batch.Start) || !double.IsFinite(batch.End) || batch.End <= batch.Start || videoId.Length == 0 || source.Length == 0)
            throw new ArgumentException("Invalid learned matte sequence.");
        settings[CompositeSubjectMatte.CanvasMatte] = true; // Do not composite the mask as independent white artwork.
        settings[CompositePaintedMatte.Enabled] = true;
        settings[CompositePaintedMatte.TransparentBefore] = true;
        settings[CompositePaintedMatte.BlendFrames] = false;
        settings[CompositePaintedMatte.Align] = false;
        settings[CompositePaintedMatte.Luminance] = false;
        settings[CompositeRotoTiming.Property] = videoId;
        settings[CompositingEvaluator.RotoFramingProperty] = true;
        settings[CompositePaintedMatte.SourceIdentity] = ProjectAssetReference.Encode(source, projectRoot);
        if (batch.SourceStamp.Modified != 0)
        {
            string resolved = CompositeSourceAssets.Resolve(source, projectRoot);
            if (CompositingEvaluator.TrackingFileStamp(resolved) != batch.SourceStamp)
                throw new InvalidOperationException("The source footage changed before publishing the matte.");
            settings[CompositePaintedMatte.SourceModified] = (long)batch.SourceStamp.Modified;
            settings[CompositePaintedMatte.SourceLength] = batch.SourceStamp.Length;
            settings[CompositePaintedMatte.SourceFields] = (int)batch.Fields;
        }
        settings[CompositePaintedMatte.SourceStart] = batch.Start;
        settings[CompositePaintedMatte.SourceEnd] = batch.End;
        settings[CompositePaintedMatte.RasterSize] = batch.Size;
        if (batch.TrackId.Length > 0)
        {
            settings[CompositeSubjectTrackGuide.TrackIdProperty] = batch.TrackId;
            settings[CompositeSubjectTrackGuide.MissingProperty] = batch.MissingTrackFrames;
        }
        if (batch.SubjectSelection is { } selected)
        {
            settings["painted_matte_subject_seed"] = selected.Seed;
            settings["painted_matte_subject_threshold"] = selected.Threshold;
        }
        foreach (var frame in batch.Frames)
            settings[frame.Key] = ProjectAssetReference.Encode(frame.Path, projectRoot);
    }
}

public partial class CompositingWorkspace
{
    private CompositeGraph? LearnedMatteGraph(Resource video)
    {
        string graphId = Text(video, "processing_graph_id");
        if (graphId.Length == 0) return null;
        using var graphs = document.Get("graphs").AsGodotArray();
        foreach (var entry in graphs)
            if (entry.As<Resource>() is CompositeGraph graph && graph.id == graphId) return graph;
        return null;
    }

    internal void AddLearnedMatteControl(Control parent, Resource video)
    {
        bool graph = Text(video, "processing_graph_id").Length > 0;
        var button = new Button
        {
            Name = "GenerateLearnedMatte", Text = "Generate subject matte sequence…",
            Disabled = video.Get("locked").AsBool() || graph && LearnedMatteGraph(video) == null || Text(video, "source_path").Length == 0,
            TooltipText = graph ? "Generate an editable source-space matte and add an unconnected Roto Matte node to this processing graph. Route it through the same spatial transforms as the footage."
                : "Run a local U²-Net-compatible model on actual source frames. Save editable alpha PNGs and one mask layer."
        };
        parent.AddChild(button);
        button.Pressed += () => OpenLearnedMatte(video);
    }

    internal void OpenLearnedMatte(Resource video)
    {
        Resource active = document;
        string id = Text(video, "id"), source = Text(video, "source_path");
        string processingId = Text(video, "processing_graph_id");
        bool graphMode = processingId.Length > 0;
        var processing = graphMode ? LearnedMatteGraph(video) : null;
        if (video.Get("locked").AsBool() || Layer(id) != video || graphMode && processing == null ||
            !CompositeRotoTiming.TryResolve(active, id, out var timing)) return;
        bool SameProcessing() => Text(video, "processing_graph_id") == processingId &&
            (!graphMode || LearnedMatteGraph(video) == processing);
        string path = CompositeSourceAssets.Resolve(source, ProjectAssetReference.Root());
        using var media = ActorVideo.info(path);
        double duration = media.GetValueOrDefault("duration", 0d).AsDouble();
        var native = CompositeFootageGeometry.Read(media).Size;
        if (native.X <= 0 || native.Y <= 0 || !double.IsFinite(duration) || duration <= 0) return;
        double lower = Math.Max(0, timing.Start);
        double upper = Math.Min(Math.Min(timing.End, active.Get("duration").AsDouble()), timing.CompositionTime(duration));
        if (!double.IsFinite(lower) || !double.IsFinite(upper) || upper <= lower) return;
        var stamp = CompositingEvaluator.TrackingFileStamp(path);
        using var options = video.Get("settings").AsGodotDictionary();
        var profile = CompositeInputColor.Read(options.GetValueOrDefault(CompositeInputColor.Property, 0));
        var fields = (CompositeFootageDecoder.Fields)Math.Clamp(options.GetValueOrDefault("deinterlace_fields", 0).AsInt32(), 0, 3);
        string root = ProjectAssetReference.Root();
        string folder = ProjectSettings.GlobalizePath(root);
        string modelPath = "";
        var dialog = new AcceptDialog { Title = "Generate Subject Matte Sequence", OkButtonText = "Close" };
        AddChild(dialog);
        var form = new VBoxContainer { CustomMinimumSize = new Vector2(500, 0) };
        dialog.AddChild(form);
        form.AddChild(new Label { Text = "Local foreground inference · one editable alpha image per source frame. Does not guarantee a persistent subject identity.", AutowrapMode = TextServer.AutowrapMode.WordSmart });
        if (graphMode)
            form.AddChild(new Label { Text = "Processing graph: generate an editable source-space node. Optionally apply it through a compatible chain of warps and retiming; unsupported graphs keep the node available for manual routing.", AutowrapMode = TextServer.AutowrapMode.WordSmart });
        var model = new Button { Text = "Choose local U²-Net ONNX…" };
        var output = new Button { Text = "Destination: " + folder, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
        form.AddChild(model);
        form.AddChild(output);
        SpinBox NumberField(string label, string name, double min, double max, double value, double step)
        {
            var row = new HBoxContainer(); form.AddChild(row);
            row.AddChild(new Label { Text = label, SizeFlagsHorizontal = SizeFlags.ExpandFill });
            var field = new SpinBox { Name = name, MinValue = min, MaxValue = max, Step = step, Value = value, CustomMinimumSize = new Vector2(130, 0) };
            row.AddChild(field); return field;
        }
        double initial = Math.Clamp(preview_time, lower, Math.Max(lower, upper - .001));
        var start = NumberField("Composition start (s)", "LearnedMatteStart", lower, upper, initial, .001);
        var end = NumberField("Composition end (s)", "LearnedMatteEnd", lower, upper, Math.Min(upper, initial + 2), .001);
        var side = NumberField("Analysis longest side (px)", "LearnedMatteSide", 128, 1024, 640, 16);
        var subject = new OptionButton { Name = "LearnedMatteSubject" };
        subject.AddItem("All foreground (independent frames)");
        subject.SetItemMetadata(0, "");
        subject.AddItem("Selected subject (no linked track required)");
        subject.SetItemMetadata(1, CompositeSelectedSubject.ModeId);
        if (evaluator.ResolveTracking(options) is { } linked &&
            CompositeFootageRelink.SameSource(linked.footage, source))
        {
            foreach (var item in linked.object_tracks)
            {
                if (!item.region.HasArea() || item.samples.Count == 0) continue;
                subject.AddItem("Track: " + item.title);
                subject.SetItemMetadata(subject.ItemCount - 1, item.id);
            }
            if (linked.object_tracks.Count == 0 && linked.object_region.HasArea() && linked.object_samples.Count > 0)
            {
                subject.AddItem("Track: Legacy object");
                subject.SetItemMetadata(subject.ItemCount - 1, CompositeSubjectTrackGuide.LegacyId);
            }
        }
        form.AddChild(subject);
        subject.Select(0);
        subject.TooltipText = "Select an initial foreground region or an existing object track. Lost or uncertain observations remain transparent.";
        bool SeedMode() => subject.Selected == 1;
        var seedX = NumberField("Subject seed X (left → right)", "LearnedMatteSeedX", 0, .999, .5, .001);
        var seedY = NumberField("Subject seed Y (top → bottom)", "LearnedMatteSeedY", 0, .999, .5, .001);
        var threshold = NumberField("Foreground core threshold", "LearnedMatteSubjectThreshold", .2, .85, .5, .01);
        var chooseSeed = new Button { Text = "Pick subject on start frame…", Name = "LearnedMattePickSubject" };
        form.AddChild(chooseSeed);
        double[] CaptureCuts(Settings sourceOptions)
        {
            var authored = CompositeFootageRelink.CutsMatch(video, sourceOptions)
                ? sourceOptions.GetValueOrDefault("shot_cuts", Array.Empty<double>()).AsFloat64Array() : Array.Empty<double>();
            var tracking = evaluator.ResolveTracking(sourceOptions);
            var linkedCuts = tracking != null && CompositeFootageRelink.SameSource(tracking.footage, source)
                ? tracking.shot_cuts : Array.Empty<double>();
            return authored.Concat(linkedCuts).Where(c => double.IsFinite(c) && c > 0).Distinct().OrderBy(c => c).ToArray();
        }
        var padding = NumberField("Tracked subject margin", "LearnedMatteTrackMargin", 0, .5, .15, .01);
        padding.Editable = false;
        double guideFps = media.GetValueOrDefault("fps", 24d).AsDouble();
        CompositeSubjectTrackGuide CaptureGuide(Settings sourceOptions, string trackId, float margin)
        {
            var track = evaluator.ResolveTracking(sourceOptions) ??
                throw new InvalidOperationException("The linked subject tracking document is missing.");
            double[] cuts = CompositeFootageRelink.CutsMatch(video, sourceOptions)
                ? sourceOptions.GetValueOrDefault("shot_cuts", Array.Empty<double>()).AsFloat64Array() : Array.Empty<double>();
            return CompositeSubjectTrackGuide.Capture(track, trackId, source,
                double.IsFinite(guideFps) && guideFps > 0 ? guideFps : 24, margin, cuts);
        }
        var shift = NumberField("Edge expansion / contraction (px)", "LearnedMatteShift", -32, 32, 0, 1);
        var feather = NumberField("Edge feather (px)", "LearnedMatteFeather", 0, 32, 0, 1);
        var attach = new CheckButton
        {
            Text = graphMode ? "Apply through compatible processing graph" : "Use as video layer mask (transparent outside generated range)"
        };
        form.AddChild(attach);
        var status = new Label { Text = $"Maximum {CompositePaintedMatte.MaximumFrames:N0} source frames or 2 GiB of generated PNGs per sequence.", AutowrapMode = TextServer.AutowrapMode.WordSmart };
        form.AddChild(status);
        var actions = new HBoxContainer(); form.AddChild(actions);
        var generate = new Button { Text = "Generate editable matte", Name = "RunLearnedMatte", Disabled = true };
        var stop = new Button { Text = "Cancel analysis", Disabled = true };
        actions.AddChild(generate); actions.AddChild(stop);
        CancellationTokenSource? operation = null;
        bool Current() => GodotObject.IsInstanceValid(this) && IsInsideTree() && GodotObject.IsInstanceValid(dialog) &&
            !dialog.IsQueuedForDeletion() && document == active && Layer(id) == video && !video.Get("locked").AsBool();
        void Refresh()
        {
            bool busy = operation != null;
            generate.Disabled = busy || modelPath.Length == 0 || end.Value <= start.Value || !System.IO.Directory.Exists(folder);
            stop.Disabled = !busy;
            model.Disabled = output.Disabled = busy;
            foreach (var field in new[] { start, end, side, shift, feather }) field.Editable = !busy;
            subject.Disabled = busy;
            padding.Editable = !busy && subject.Selected > 1;
            foreach (var field in new[] { seedX, seedY, threshold })
            {
                if (field.GetParent() is Control row) row.Visible = SeedMode();
                field.Editable = !busy && SeedMode();
            }
            chooseSeed.Visible = SeedMode();
            chooseSeed.Disabled = busy;
            string routeError = "";
            bool compatible = !graphMode || processing != null && CompositeMatteGraphRoute.Trace(processing, id, out routeError) != null;
            bool existingMask = Text(video, "mask_id").Length > 0;
            attach.Disabled = busy || existingMask || !compatible;
            attach.TooltipText = existingMask ? "The footage already has a layer mask. Keep it or clear it explicitly before auto-applying a new matte."
                : !compatible ? routeError : graphMode ? "Route through matching warp and retime ports and multiply alpha at the graph output."
                : "Coverage is transparent outside the analyzed interval.";
        }
        void Pick(bool chooseModel)
        {
            if (!Current() || operation != null) return;
            var picker = new FileDialog { Access = FileDialog.AccessEnum.Filesystem,
                FileMode = chooseModel ? FileDialog.FileModeEnum.OpenFile : FileDialog.FileModeEnum.OpenDir,
                Title = chooseModel ? "Choose a local ONNX foreground model" : "Choose matte output folder" };
            dialog.AddChild(picker);
            if (chooseModel) picker.AddFilter("*.onnx", "ONNX model");
            else if (System.IO.Directory.Exists(folder)) picker.CurrentDir = folder;
            picker.FileSelected += chosen => { modelPath = ProjectSettings.GlobalizePath(chosen); model.Text = chosen.GetFile(); picker.QueueFree(); Refresh(); };
            picker.DirSelected += chosen => { folder = ProjectSettings.GlobalizePath(chosen); output.Text = "Destination: " + folder; picker.QueueFree(); Refresh(); };
            picker.Canceled += picker.QueueFree;
            picker.CloseRequested += picker.QueueFree;
            picker.PopupCenteredRatio(.65f);
        }
        async void PickSeed()
        {
            if (!Current() || operation != null || !SeedMode()) return;
            double sourceTime = Math.Max(0, timing.SourceTime(start.Value));
            string decoder = ActorVideo.executable("ffmpeg"), probe = ActorVideo.executable("ffprobe");
            float scale = Math.Min(1, 480f / Math.Max(native.X, native.Y));
            var raster = new Vector2I(Math.Max(1, Mathf.RoundToInt(native.X * scale)), Math.Max(1, Mathf.RoundToInt(native.Y * scale)));
            using var job = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            operation = job; Refresh(); status.Text = "Reading the first source presentation frame…";
            try
            {
                var index = await CompositeFootageDecoder.ReadIndex(probe, path, job.Token);
                var color = index.Color with { Interpretation = profile };
                var bytes = await CompositeFootageDecoder.Decode(decoder, path, index.At(sourceTime), raster.X, raster.Y, job.Token, color, fields);
                if (color.LinearDecode) bytes = MotionTrackingWorkspace.LinearProjectionBytes(bytes, raster.X, raster.Y, job.Token);
                if (!Current() || job.IsCancellationRequested) return;
                using var image = Image.CreateFromData(raster.X, raster.Y, false, Image.Format.Rgba8, bytes);
                var picker = new AcceptDialog { Title = "Click inside the desired foreground subject", OkButtonText = "Cancel" };
                dialog.AddChild(picker);
                var thumbnail = new TextureRect
                {
                    Texture = ImageTexture.CreateFromImage(image), CustomMinimumSize = new Vector2(480, 270),
                    ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                    MouseFilter = Control.MouseFilterEnum.Stop
                };
                picker.AddChild(thumbnail);
                thumbnail.GuiInput += input =>
                {
                    if (input is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } mouse || !Current()) return;
                    var extent = (Vector2)raster;
                    float fit = Math.Min(thumbnail.Size.X / extent.X, thumbnail.Size.Y / extent.Y);
                    if (fit <= 0) return;
                    var displayed = extent * fit;
                    var uv = (mouse.Position - (thumbnail.Size - displayed) * .5f) / displayed;
                    if (!uv.IsFinite() || uv.X < 0 || uv.X >= 1 || uv.Y < 0 || uv.Y >= 1) return;
                    seedX.Value = Math.Min(.999, uv.X); seedY.Value = Math.Min(.999, uv.Y);
                    status.Text = "Subject point selected. Generate the sequence to follow its learned foreground region.";
                    picker.QueueFree();
                };
                picker.Confirmed += picker.QueueFree;
                picker.Canceled += picker.QueueFree;
                picker.CloseRequested += picker.QueueFree;
                picker.PopupCentered();
                status.Text = "Click on the subject in the source preview.";
            }
            catch (OperationCanceledException) { if (Current()) status.Text = "Source preview canceled or timed out."; }
            catch (Exception error) { if (Current()) status.Text = error.Message; }
            finally { operation = null; if (Current()) Refresh(); }
        }
        chooseSeed.Pressed += PickSeed;

        async void Generate()
        {
            if (!Current() || operation != null || generate.Disabled) return;
            using var currentOptions = video.Get("settings").AsGodotDictionary();
            if (Math.Clamp(currentOptions.GetValueOrDefault("deinterlace_fields", 0).AsInt32(), 0, 3) != (int)fields ||
                CompositeInputColor.Read(currentOptions.GetValueOrDefault(CompositeInputColor.Property, 0)) != profile ||
                !CompositeRotoTiming.TryResolve(active, id, out var currentTiming) || currentTiming != timing ||
                !CompositeFootageRelink.SameSource(source, Text(video, "source_path")) ||
                CompositingEvaluator.TrackingFileStamp(path) != stamp || !SameProcessing())
            { status.Text = "The source, clip timing or processing graph changed. Reopen this tool."; return; }
            double from = Math.Max(0, timing.SourceTime(start.Value)), to = Math.Min(duration, timing.SourceTime(end.Value));
            float scale = Math.Min(1, (float)side.Value / Math.Max(native.X, native.Y));
            var size = new Vector2I(Math.Max(1, Mathf.RoundToInt(native.X * scale)), Math.Max(1, Mathf.RoundToInt(native.Y * scale)));
            string chosenModel = modelPath, chosenFolder = folder;
            float expand = (float)shift.Value, blur = (float)feather.Value;
            bool useMask = !attach.Disabled && attach.ButtonPressed && Text(video, "mask_id").Length == 0;
            string decoder = ActorVideo.executable("ffmpeg"), probe = ActorVideo.executable("ffprobe");
            using var job = new CancellationTokenSource();
            operation = job;
            Refresh();
            CompositeLearnedMatteSequence.Batch? batch = null;
            bool published = false;
            try
            {
                string trackId = subject.GetSelectedMetadata().AsString();
                float margin = (float)padding.Value;
                bool selectedSubject = trackId == CompositeSelectedSubject.ModeId;
                var selection = selectedSubject
                    ? new CompositeSelectedSubject.Selection(new Vector2((float)seedX.Value, (float)seedY.Value), (float)threshold.Value, CaptureCuts(currentOptions))
                    : null;
                var guide = trackId.Length == 0 || selectedSubject ? null : CaptureGuide(currentOptions, trackId, margin);
                var progress = new Progress<string>(message => { if (Current() && operation == job) status.Text = message; });
                batch = await Task.Run(() => CompositeLearnedMatteSequence.Generate(path, chosenModel, chosenFolder,
                    decoder, probe, size, from, to, profile, fields, expand, blur, progress, job.Token, guide, selection), job.Token);
                job.Token.ThrowIfCancellationRequested();
                if (!Current()) throw new InvalidOperationException("The source layer is no longer editable.");
                using var afterOptions = video.Get("settings").AsGodotDictionary();
                if (Math.Clamp(afterOptions.GetValueOrDefault("deinterlace_fields", 0).AsInt32(), 0, 3) != (int)fields ||
                    CompositeInputColor.Read(afterOptions.GetValueOrDefault(CompositeInputColor.Property, 0)) != profile ||
                    !CompositeRotoTiming.TryResolve(active, id, out var after) || after != timing ||
                    !CompositeFootageRelink.SameSource(source, Text(video, "source_path")) ||
                    CompositingEvaluator.TrackingFileStamp(path) != stamp || !SameProcessing() ||
                    ProjectAssetReference.Root() != root)
                    throw new InvalidOperationException("The footage, project or clip changed during analysis.");
                if (selection != null && !selection.Cuts.SequenceEqual(CaptureCuts(afterOptions)))
                    throw new InvalidOperationException("The source shot boundaries changed during matte analysis.");
                if (guide != null && !guide.Matches(CaptureGuide(afterOptions, trackId, margin)))
                    throw new InvalidOperationException("The selected object track changed during matte analysis.");
                // One history checkpoint; never replace a pre-existing authored mask.
                string matte = CommitLearnedMatte(video, batch, source, root, useMask);
                published = true;
                LocalProjectFilesystem.update_root_folder();
                status.Text = $"Created {batch.Frames.Count} editable matte frames. Use Painted matte frames to correct individual images.";
                selected_id = matte;
                dialog.QueueFree();
            }
            catch (OperationCanceledException) { if (Current()) status.Text = job.IsCancellationRequested ? "Analysis canceled." : "Source decoding timed out."; }
            catch (Exception error) { if (Current()) status.Text = error.Message; }
            finally
            {
                if (batch != null && !published) CompositeLearnedMatteSequence.Discard(batch);
                operation = null;
                if (Current()) Refresh();
            }
        }
        void Close() { operation?.Cancel(); dialog.QueueFree(); }
        model.Pressed += () => Pick(true);
        output.Pressed += () => Pick(false);
        subject.ItemSelected += _ => Refresh();
        start.ValueChanged += _ => Refresh();
        end.ValueChanged += _ => Refresh();
        generate.Pressed += Generate;
        stop.Pressed += () => operation?.Cancel();
        dialog.Confirmed += Close;
        dialog.Canceled += Close;
        dialog.CloseRequested += Close;
        dialog.TreeExiting += () => operation?.Cancel();
        Refresh();
        dialog.PopupCentered();
    }

    internal string CommitLearnedMatte(Resource video, CompositeLearnedMatteSequence.Batch batch,
        string source, string root, bool attach)
    {
        string id = Text(video, "id");
        if (Layer(id) != video || video.Get("locked").AsBool() || !CompositeFootageRelink.SameSource(source, Text(video, "source_path")))
            throw new InvalidOperationException("The source layer is no longer editable.");
        bool graphMode = Text(video, "processing_graph_id").Length > 0;
        var processing = graphMode ? LearnedMatteGraph(video) : null;
        if (graphMode && processing == null) throw new InvalidOperationException("The footage processing graph is missing.");
        CompositeMatteGraphRoute.Plan? route = null;
        if (processing != null && attach)
        {
            if (Text(video, "mask_id").Length > 0)
                throw new InvalidOperationException("The footage already has a layer mask.");
            route = CompositeMatteGraphRoute.Trace(processing, id, out string routeError)
                ?? throw new InvalidOperationException(routeError);
        }
        using var settings = new Settings();
        CompositeLearnedMatteSequence.SetSettings(settings, batch, id, source, root);
        var before = Snapshot();
        var mask = (CompositeLayer)_documents.add_layer_resource(document, (int)CompositeLayer.Kind.Mask, "Learned Subject Matte");
        mask.settings = settings.Duplicate(true);
        if (processing != null)
        {
            // Raw node evaluation does not evaluate the video graph again.
            // Only a traced, explicitly opted-in route may modify connections;
            // all other graphs retain an unconnected source-space node.
            var raw = new CompositeGraphNode
            {
                kind = "Roto Matte",
                position = new Vector2(80 + processing.nodes.Count * 35, 320 + processing.nodes.Count * 35),
                settings = new Settings
                {
                    ["layer_id"] = mask.id,
                    [CompositingEvaluator.RawRotoPort] = true
                }
            };
            processing.nodes.Add(raw);
            if (route != null) CompositeMatteGraphRoute.Apply(processing, route, raw);
            document.Set("active_graph_id", processing.id);
        }
        else if (attach && Text(video, "mask_id").Length == 0) video.Set("mask_id", mask.id);
        selected_id = mask.id;
        _commit("Generate subject matte sequence", before);
        return mask.id;
    }
}
