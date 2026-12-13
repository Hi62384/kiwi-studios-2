using Godot;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

public partial class CompositorProjectWorkflowTest
{
    private sealed class InlineMatteProgress(Action<string> report) : IProgress<string>
    {
        public void Report(string value) => report(value);
    }

    private void VerifyLearnedMattePlanning()
    {
        var index = new CompositeFootageDecoder.Index(new[] { 0d, .04, .09, .17, .22 });
        var times = CompositeLearnedMatteSequence.Plan(index, .045, .17);
        Check(times.SequenceEqual(new[] { .04, .09 }), "Subject sequence starts on the held VFR frame and excludes its end boundary");
        int capacity = CompositePaintedMatte.MaximumFrames;
        var extended = new CompositeFootageDecoder.Index(Enumerable.Range(0, capacity + 1).Select(i => i / 30d).ToArray());
        var full = CompositeLearnedMatteSequence.Plan(extended, 0, capacity / 30d);
        Check(full.Length == capacity && full[^1] == (capacity - 1) / 30d && full.Length > 256,
            "Long matte planning retains every presentation frame up to the expanded bounded capacity");
        using var longSettings = new Settings();
        // Deliberately insert keys in reverse order, with a malformed entry.
        for (int i = full.Length - 1; i >= 0; i--)
            longSettings[CompositePaintedMatte.At(full[i])] = "user://frame-" + i + ".png";
        longSettings[CompositePaintedMatte.Prefix + "bad"] = "user://invalid.png";
        var (left, right) = CompositePaintedMatte.Bracket(longSettings, (capacity - 3.5) / 30d);
        Check(left?.Path == "user://frame-" + (capacity - 4) + ".png" &&
            right?.Path == "user://frame-" + (capacity - 3) + ".png",
            "Long-sequence playback finds adjacent presentation paths without sorting the sequence");
        var (beforeFirst, firstFrame) = CompositePaintedMatte.Bracket(longSettings, -.5);
        var (lastFrame, afterLast) = CompositePaintedMatte.Bracket(longSettings, capacity / 30d);
        Check(beforeFirst == null && firstFrame?.Time == 0 && lastFrame?.Path == "user://frame-" + (capacity - 1) + ".png" &&
            afterLast == null, "Long matte bracketing preserves before-first and after-last semantics");
        bool rejected = false;
        try
        {
            CompositeLearnedMatteSequence.Plan(extended, 0, (capacity + 1) / 30d);
        }
        catch (InvalidOperationException) { rejected = true; }
        Check(rejected, "Oversized subject ranges are rejected instead of silently dropping source frames");

        using var document = new CompositingDocument { duration = 2 };
        var video = Add(document, CompositeLayer.Kind.Video, "VFR source");
        video.source_path = "user://subject-clip.mkv";
        video.start_time = .2; video.end_time = 1; video.source_time_offset = .05; video.playback_speed = 2;
        using var settings = new Settings
        {
            [CompositeRotoTiming.Property] = video.id,
            [CompositePaintedMatte.SourceIdentity] = video.source_path,
            [CompositePaintedMatte.SourceStart] = .05,
            [CompositePaintedMatte.SourceEnd] = .25
        };
        bool atFrame = CompositePaintedMatte.TrySourceClock(document, settings, .24, out double sample, out bool active);
        bool outside = CompositePaintedMatte.TrySourceClock(document, settings, .31, out _, out bool outsideActive);
        Check(atFrame && active && Math.Abs(sample - .13) < 1e-8 && outside && !outsideActive,
            "A learned matte follows source trim and speed and becomes transparent outside the analyzed interval");
        using var tracking = new MotionTrackingDocument { footage = video.source_path };
        var selected = new MotionObjectTrack { title = "Selected subject", region = new Rect2(.1f, .2f, .2f, .5f) };
        tracking.object_tracks.Add(selected);
        tracking.object_tracks.Add(new MotionObjectTrack { title = "Distractor", region = new Rect2(.65f, .2f, .2f, .5f) });
        tracking.selected_object_id = tracking.object_tracks[1].id;
        double[] Identity(float offset) => new[] { 1d, 0, (double)offset, 0, 1, 0, 0, 0, 1 };
        selected.samples.Add(new Settings { ["time"] = 0d, ["valid"] = true, ["matrix"] = Identity(0) });
        selected.samples.Add(new Settings { ["time"] = .1d, ["valid"] = true, ["identity_uncertain"] = true, ["matrix"] = Identity(.5f) });
        selected.samples.Add(new Settings { ["time"] = .2d, ["valid"] = false });
        selected.samples.Add(new Settings { ["time"] = .3d, ["valid"] = true, ["matrix"] = Identity(.5f) });
        var guide = CompositeSubjectTrackGuide.Capture(tracking, selected.id, video.source_path, 10, 0, new[] { .35d });
        var guideSize = new Vector2I(100, 100);
        Check(guide.RegionAt(0, guideSize).HasPoint(new Vector2I(20, 40)) &&
            !guide.RegionAt(0, guideSize).HasPoint(new Vector2I(75, 40)),
            "Explicit subject selection does not switch to the tracking workspace's current object");
        Check(!guide.RegionAt(.1, guideSize).HasArea() && !guide.RegionAt(.2, guideSize).HasArea(),
            "Uncertain identity and lost observations never generate foreground");
        Check(guide.RegionAt(.3, guideSize).HasPoint(new Vector2I(70, 40)) &&
            !guide.RegionAt(.36, guideSize).HasArea() && !guide.RegionAt(.6, guideSize).HasArea(),
            "Reliable reacquisition resumes the selected region but never holds it across a cut or stale interval");
        var pixels = new byte[400];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = (byte)i;
        var crop = CompositeSubjectTrackGuide.Crop(pixels, new Vector2I(10, 10), new Rect2I(2, 3, 4, 2));
        Check(crop.Length == 32 && crop[0] == pixels[128] && crop[16] == pixels[168],
            "Track-guided inference crops exact source pixels without changing row stride");
        Check(guide.Matches(CompositeSubjectTrackGuide.Capture(tracking, selected.id, video.source_path, 10, 0, new[] { .35d })) &&
            !guide.Matches(CompositeSubjectTrackGuide.Capture(tracking, selected.id, video.source_path, 10, .2f, new[] { .35d })),
            "A track snapshot detects changed analysis inputs");
        video.source_path = "user://other-clip.mkv";
        Check(!CompositePaintedMatte.TrySourceClock(document, settings, .24, out _, out _),
            "A generated matte refuses to follow a different footage source");
    }

    private async Task VerifyLearnedMatteSequence(string model)
    {
        string folder = ProjectSettings.GlobalizePath("user://learned-matte-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var workspace = new CompositingWorkspace();
        AddChild(workspace);
        try
        {
            await Frame();
            const int width = 64, height = 40;
            var size = new Vector2I(width, height);
            string ffmpeg = ActorVideo.executable("ffmpeg"), ffprobe = ActorVideo.executable("ffprobe");
            for (int i = 0; i < 3; i++)
            {
                using var image = Image.CreateEmpty(width, height, false, Image.Format.Rgba8);
                image.Fill(Colors.Black);
                image.FillRect(new Rect2I(i == 0 ? 5 : 39, 10, 16, 20), Colors.White);
                if (image.SavePng(Path.Combine(folder, $"frame{i:D2}.png")) != Error.Ok)
                    throw new IOException("Could not write learned matte video fixture.");
            }
            string footage = Path.Combine(folder, "subject.mkv");
            using var log = new Godot.Collections.Array();
            if (OS.Execute(ffmpeg, new[] { "-nostdin", "-v", "error", "-threads", "1", "-framerate", "10",
                "-i", Path.Combine(folder, "frame%02d.png"), "-c:v", "ffv1", "-threads", "1",
                "-pix_fmt", "bgr0", footage }, log, true) != 0)
                throw new IOException("Could not encode subject video: " + string.Join(" ", log));

            using var doc = new CompositingDocument { canvas_size = size, duration = .6, frame_rate = 20 };
            var video = Add(doc, CompositeLayer.Kind.Video, "Moving foreground");
            video.source_path = footage;
            video.start_time = .2; video.end_time = .3; video.source_time_offset = .05; video.playback_speed = 2;
            workspace.open_source(doc, new Settings());
            workspace.selected_id = video.id;
            workspace._refresh_inspector();
            string videoId = video.id;
            var actual = (CompositeLayer)((CompositingDocument)workspace.document).layer(videoId)!;
            var launch = workspace.inspector.GetChildren().OfType<Button>()
                .Single(button => button.Name == "GenerateLearnedMatte");
            launch.EmitSignal(Button.SignalName.Pressed);
            var dialog = workspace.GetChildren().OfType<AcceptDialog>().Single(window => window.Title == "Generate Subject Matte Sequence");
            var buttons = dialog.FindChildren("*", "Button", true, false).OfType<Button>().ToArray();
            buttons.Single(button => button.Text.StartsWith("Choose local U²-Net", StringComparison.Ordinal)).EmitSignal(Button.SignalName.Pressed);
            var picker = dialog.GetChildren().OfType<FileDialog>().Single();
            picker.Hide();
            picker.EmitSignal(FileDialog.SignalName.FileSelected, model);
            await Frame();
            buttons.Single(button => button.Text.StartsWith("Destination:", StringComparison.Ordinal)).EmitSignal(Button.SignalName.Pressed);
            picker = dialog.GetChildren().OfType<FileDialog>().Single(window => !window.IsQueuedForDeletion());
            picker.Hide();
            picker.EmitSignal(FileDialog.SignalName.DirSelected, folder);
            dialog.FindChildren("*", "CheckButton", true, false).OfType<CheckButton>()
                .Single().ButtonPressed = true;
            var generate = (Button)dialog.FindChild("RunLearnedMatte", true, false)!;
            generate.EmitSignal(Button.SignalName.Pressed);
            ulong deadline = Time.GetTicksMsec() + 45_000;
            while (GodotObject.IsInstanceValid(dialog) && generate.Disabled && Time.GetTicksMsec() < deadline) await Frame();
            var composition = (CompositingDocument)workspace.document;
            var matte = composition.layers.OfType<CompositeLayer>().SingleOrDefault(layer => layer.name == "Learned Subject Matte");
            Check(matte != null && actual.mask_id == matte.id, "Video inspector generates and attaches one editable learned matte layer");
            if (matte == null)
            {
                if (GodotObject.IsInstanceValid(dialog))
                    GD.Print("Learned matte diagnostic: ", string.Join(" | ", dialog.FindChildren("*", "Label", true, false).OfType<Label>().Select(label => label.Text)));
                return;
            }
            string matteId = matte.id;
            var frames = CompositePaintedMatte.Frames(matte.settings);
            Check(frames.Count == 3 && frames.Select(f => Math.Round(f.Time, 3)).SequenceEqual(new[] { 0d, .1, .2 }) &&
                frames.All(f => File.Exists(CompositeSourceAssets.Resolve(f.Path, ProjectAssetReference.Root()))),
                "The matte layer references one disk-backed editable PNG for each distinct source presentation frame");
            using var renderer = new CompositingEvaluator();
            float Alpha(double time, int x)
            {
                using var buffer = renderer.evaluate_layer_preview(composition, matteId, time);
                using var raster = buffer?.image;
                return raster?.GetPixel(x, 20).A ?? -1;
            }
            float first = Alpha(.22, 12), firstOther = Alpha(.22, 46), second = Alpha(.24, 46), secondOther = Alpha(.24, 12);
            Check(first is > .6f and < .95f && second is > .6f and < .95f && firstOther is >= 0 and < .06f && secondOther is >= 0 and < .06f,
                $"Inference follows changing source pixels and preserves fractional alpha ({first:F3}, {firstOther:F3}, {second:F3}, {secondOther:F3}) · {renderer.last_error}");
            Check(Alpha(.19, 12) is >= 0 and < .01f && Alpha(.31, 46) is >= 0 and < .01f,
                "No learned alpha is extrapolated into unprocessed composition time");
            actual.position += Vector2.Right * 8;
            Check(Alpha(.22, 24) > .6f && Alpha(.22, 8) is >= 0 and < .08f,
                "The generated matte follows a subsequent footage framing edit");
            actual.position -= Vector2.Right * 8;
            actual.source_path = Path.Combine(folder, "different.mkv");
            using (var wrong = renderer.evaluate_layer_preview(composition, matteId, .22))
                Check(wrong == null && renderer.last_error.Contains("different footage"), "A relink does not silently reuse stale learned alpha");
            actual.source_path = footage;
            var originalStamp = File.GetLastWriteTimeUtc(footage);
            try
            {
                File.SetLastWriteTimeUtc(footage, originalStamp.AddSeconds(10));
                using var replaced = renderer.evaluate_layer_preview(composition, matteId, .22);
                Check(replaced == null && renderer.last_error.Contains("different footage"),
                    "A generated matte rejects in-place replacement of its source, even at the original path");
            }
            finally { File.SetLastWriteTimeUtc(footage, originalStamp); }
            actual.settings["deinterlace_fields"] = 2;
            using (var reinterpreted = renderer.evaluate_layer_preview(composition, matteId, .22))
                Check(reinterpreted == null && renderer.last_error.Contains("different footage"),
                    "A generated matte rejects an incompatible change to source field decoding");
            actual.settings["deinterlace_fields"] = 0;

            string saved = ProjectSettings.LocalizePath(Path.Combine(folder, "composition.tres"));
            Check(ResourceSaver.Save(composition, saved) == Error.Ok, "A composition with disk-backed learned frames can be saved");
            using var restored = ResourceLoader.Load<CompositingDocument>(saved, cacheMode: ResourceLoader.CacheMode.Ignore);
            using var reopened = restored == null ? null : renderer.evaluate_layer_preview(restored, matteId, .24);
            using var reopenedImage = reopened?.image;
            Check(reopenedImage?.GetPixel(46, 20).A > .6f, "Reloaded generated matte preserves its source link and fractional coverage");

            workspace.undo();
            var before = (CompositingDocument)workspace.document;
            Check(before.layer(matteId) == null && ((CompositeLayer)before.layer(videoId)!).mask_id.Length == 0,
                "One undo removes the generated mask layer and its attachment");
            workspace.redo();
            var after = (CompositingDocument)workspace.document;
            Check(after.layer(matteId) is CompositeLayer returned && CompositePaintedMatte.Frames(returned.settings).Count == 3 &&
                ((CompositeLayer)after.layer(videoId)!).mask_id == matteId,
                "Redo restores the same editable generated files and attachment");

            // Reuse the verified small disk sequence to exercise the distinct
            // graph-mode publication contract without a second model run.
            var processed = (CompositeLayer)after.layer(videoId)!;
            using var graphEdits = new CompositeWorkspaceGraphEdits();
            var processing = (CompositeGraph)graphEdits.create_graph(after, videoId);
            int oldNodes = processing.nodes.Count, oldWires = processing.connections.Count;
            string oldOutput = processing.output_node, oldMask = processed.mask_id;
            workspace.selected_id = videoId;
            workspace._refresh_inspector();
            var graphLaunch = workspace.inspector.GetChildren().OfType<Button>()
                .Single(button => button.Name == "GenerateLearnedMatte");
            Check(!graphLaunch.Disabled, "Subject matte generation is available for an existing processing graph");
            graphLaunch.EmitSignal(Button.SignalName.Pressed);
            var graphDialog = workspace.GetChildren().OfType<AcceptDialog>()
                .Single(window => window.Title == "Generate Subject Matte Sequence" && !window.IsQueuedForDeletion());
            Check(graphDialog.FindChildren("*", "CheckButton", true, false).OfType<CheckButton>().Single().Disabled,
                "Graph-mode generation disables automatic canvas-mask attachment");
            graphDialog.QueueFree();
            var reusable = new CompositeLearnedMatteSequence.Batch(folder, .05, .25, size, frames)
            { SourceStamp = CompositingEvaluator.TrackingFileStamp(footage), Fields = CompositeFootageDecoder.Fields.Original };
            string graphMaskId = workspace.CommitLearnedMatte(processed, reusable, footage, ProjectAssetReference.Root(), false);
            var rawNode = processing.nodes.OfType<CompositeGraphNode>().Single(n => n.kind == "Roto Matte");
            Check(processing.nodes.Count == oldNodes + 1 && processing.connections.Count == oldWires &&
                processing.output_node == oldOutput && processed.mask_id == oldMask &&
                rawNode.settings["layer_id"].AsString() == graphMaskId &&
                rawNode.settings[CompositingEvaluator.RawRotoPort].AsBool(),
                "Publishing a processed-clip matte adds a source-space node without replacing existing graph wiring or masks");
            using (var raw = renderer.evaluate_node_output(after, processing, rawNode.id, .22))
                Check(raw?.coordinate_domain.ToString() == "source" && raw.image?.GetPixel(12, 20).A > .6f &&
                    raw.image?.GetPixel(46, 20).A < .06f, "Generated graph matte evaluates in source coordinates");
            using (var preview = renderer.evaluate_layer_preview(after, graphMaskId, .24))
                Check(preview?.coordinate_domain.ToString() == "source" && preview.image?.GetPixel(46, 20).A > .6f,
                    "Processed matte layer previews the editable source raster rather than guessing a graph transform");
            workspace.undo();
            var graphUndone = (CompositingDocument)workspace.document;
            var restoredGraph = graphUndone.graphs.OfType<CompositeGraph>().Single(g => g.id == processing.id);
            Check(graphUndone.layer(graphMaskId) == null && restoredGraph.nodes.Count == oldNodes,
                "One undo removes both the generated graph matte and its source node");
            workspace.redo();
            var graphRedone = (CompositingDocument)workspace.document;
            Check(graphRedone.layer(graphMaskId) != null &&
                graphRedone.graphs.OfType<CompositeGraph>().Single(g => g.id == processing.id).nodes.Count == oldNodes + 1,
                "Redo restores the graph source node and editable matte layer together");

            var autoVideo = (CompositeLayer)graphRedone.layer(videoId)!;
            autoVideo.mask_id = "";
            var autoGraph = graphRedone.graphs.OfType<CompositeGraph>().Single(g => g.id == processing.id);
            int autoNodes = autoGraph.nodes.Count;
            string autoMaskId = workspace.CommitLearnedMatte(autoVideo, reusable, footage, ProjectAssetReference.Root(), true);
            Check(autoGraph.nodes.Count == autoNodes + 2 && autoGraph.nodes.OfType<CompositeGraphNode>().Count(n => n.kind == "Mask") == 1 &&
                autoVideo.mask_id.Length == 0 && autoGraph.validate().Length == 0 &&
                graphRedone.layer(autoMaskId) != null,
                "Opted-in learned matte publication wires a final graph mask without creating a second canvas attachment");
            workspace.undo();
            Check(((CompositingDocument)workspace.document).layer(autoMaskId) == null,
                "Automatic graph matte routing is removed together with its layer by undo");

            using var cancel = new CancellationTokenSource();
            cancel.Cancel();
            bool canceled = false;
            int previousFolders = Directory.GetDirectories(folder).Length;
            try
            {
                await CompositeLearnedMatteSequence.Generate(footage, model, folder, ffmpeg, ffprobe, size, 0, .2,
                    CompositeInputColor.Profile.Auto, CompositeFootageDecoder.Fields.Original, 0, 0, null, cancel.Token);
            }
            catch (OperationCanceledException) { canceled = true; }
            Check(canceled && Directory.GetDirectories(folder).Length == previousFolders,
                "Cancellation does not publish or leave an unused generated matte directory");
            using var midCancel = new CancellationTokenSource();
            bool interrupted = false;
            try
            {
                var progress = new InlineMatteProgress(message =>
                {
                    if (message.StartsWith("Analyzing 2/", StringComparison.Ordinal)) midCancel.Cancel();
                });
                await Task.Run(() => CompositeLearnedMatteSequence.Generate(footage, model, folder, ffmpeg, ffprobe, size, 0, .3,
                    CompositeInputColor.Profile.Auto, CompositeFootageDecoder.Fields.Original, 0, 0, progress, midCancel.Token));
            }
            catch (OperationCanceledException) { interrupted = true; }
            Check(interrupted && Directory.GetDirectories(folder).Length == previousFolders,
                "Stopping a partially generated sequence deletes only its incomplete output");

            using var trackDoc = new MotionTrackingDocument { footage = footage };
            var objectTrack = new MotionObjectTrack { title = "One moving subject", region = new Rect2(4f / width, 9f / height, 18f / width, 22f / height) };
            trackDoc.object_tracks.Add(objectTrack);
            objectTrack.samples.Add(new Settings { ["time"] = 0d, ["valid"] = true,
                ["matrix"] = new[] { 1d, 0, 0, 0, 1, 0, 0, 0, 1 } });
            objectTrack.samples.Add(new Settings { ["time"] = .1d, ["valid"] = false });
            objectTrack.samples.Add(new Settings { ["time"] = .2d, ["valid"] = true,
                ["matrix"] = new[] { 1d, 0, 34d / width, 0, 1, 0, 0, 0, 1 } });
            var selectedGuide = CompositeSubjectTrackGuide.Capture(trackDoc, objectTrack.id, footage, 10, .1f, Array.Empty<double>());
            var guided = await Task.Run(() => CompositeLearnedMatteSequence.Generate(footage, model, folder, ffmpeg, ffprobe,
                size, 0, .3, CompositeInputColor.Profile.Auto, CompositeFootageDecoder.Fields.Original,
                0, 0, null, CancellationToken.None, selectedGuide));
            try
            {
                using var firstGuided = Image.LoadFromFile(guided.Frames[0].Path);
                using var lostGuided = Image.LoadFromFile(guided.Frames[1].Path);
                using var lastGuided = Image.LoadFromFile(guided.Frames[2].Path);
                Check(guided.TrackId == objectTrack.id && guided.MissingTrackFrames == 1 &&
                    firstGuided.GetPixel(12, 20).A > .6f && firstGuided.GetPixel(46, 20).A < .01f &&
                    lostGuided.GetPixel(46, 20).A < .01f &&
                    lastGuided.GetPixel(46, 20).A > .6f && lastGuided.GetPixel(12, 20).A < .01f,
                    "Native track-guided matte follows the selected subject, writes a transparent lost frame and resumes on reacquisition");
            }
            finally { CompositeLearnedMatteSequence.Discard(guided); }

            var autonomous = await Task.Run(() => CompositeLearnedMatteSequence.Generate(footage, model, folder, ffmpeg, ffprobe,
                size, 0, .3, CompositeInputColor.Profile.Auto, CompositeFootageDecoder.Fields.Original,
                0, 0, null, CancellationToken.None, selection: new CompositeSelectedSubject.Selection(
                    new Vector2(12f / width, 20f / height), .5f, new[] { .15d })));
            try
            {
                using var selectedFirst = Image.LoadFromFile(autonomous.Frames[0].Path);
                using var selectedLast = Image.LoadFromFile(autonomous.Frames[2].Path);
                Check(autonomous.TrackId == CompositeSelectedSubject.ModeId && selectedFirst.GetPixel(12, 20).A > .6f &&
                    selectedFirst.GetPixel(46, 20).A < .01f && selectedLast.GetPixel(46, 20).A < .01f &&
                    autonomous.MissingTrackFrames >= 1, "Native model inference supports independent subject selection and stops at a shot cut");
            }
            finally { CompositeLearnedMatteSequence.Discard(autonomous); }

            if (System.Environment.GetEnvironmentVariable("KIWI_MATTE_REAL_FOOTAGE") is { Length: > 0 } real)
            {
                using var timeLimit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                var batch = await Task.Run(() => CompositeLearnedMatteSequence.Generate(real, model, folder, ffmpeg, ffprobe,
                    new Vector2I(160, 120), .1, .32, CompositeInputColor.Profile.Auto, CompositeFootageDecoder.Fields.Original,
                    0, 0, null, timeLimit.Token));
                try
                {
                    Check(batch.Frames.Count >= 2 && batch.Frames.All(f => File.Exists(f.Path)),
                        "Real outdoor footage decodes and produces a bounded editable matte sequence (inference ABI fixture, not model accuracy)");
                }
                finally { CompositeLearnedMatteSequence.Discard(batch); }
            }
        }
        finally
        {
            workspace.QueueFree();
            await Frame();
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }
}
