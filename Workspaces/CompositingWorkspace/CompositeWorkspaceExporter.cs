using Godot;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

/// <summary>Frame rendering and media encoding. This never packages the application.</summary>
public partial class CompositeWorkspaceExporter : Node
{
    [Signal] public delegate void progressEventHandler(string message);
    [Signal] public delegate void completedEventHandler(bool success);
    public bool busy { get; private set; }
    internal CompositeSceneRenderHost? SceneRenderer { get; set; }
    private CancellationTokenSource? _cancellation;
    private CompositingEvaluator? _renderEvaluator;
    internal readonly record struct RenderRange(double Start, double End, double FrameRate, int MaxAxis, int VideoQuality);

    internal static int CountFrames(double start, double end, double rate)
    {
        double count = (end - start) * rate;
        double nearest = Math.Round(count);
        // Ranges are half-open. A boundary on the frame grid must not give the encoder
        // an extra frame when the subtraction or multiplication rounds upward.
        double tolerance = Math.Min(1e-6, 4 * (Math.BitIncrement(end) - end) * rate);
        if (Math.Abs(count - nearest) <= tolerance) count = nearest;
        return Math.Max(1, (int)Math.Ceiling(count));
    }
    public override void _ExitTree() => Cancel();
    internal void Cancel()
    {
        _cancellation?.Cancel();
        if (_renderEvaluator != null) _ = _renderEvaluator.CancelLearnedFlow();
    }

    public bool start_export(Resource document, string destination, string format, string encoder)
        => Start(document, destination, format, encoder, "", "");

    internal bool StartPass(Resource document, string destination, string graphId, string nodeId, string sourcePath = "")
        => Start(document, destination, "exr", "", graphId, nodeId, sourcePath: sourcePath);

    internal bool StartNamedPasses(Resource document, string destination, string graphId, string[] nodeIds, string sourcePath)
        => Start(document, destination, "named-exr", "", graphId, "", sourcePath: sourcePath, namedNodes: nodeIds);

    internal bool StartMatte(Resource document, string destination, string graphId, string nodeId, string layerId, string sourcePath = "")
        => Start(document, destination, "matte", "", graphId, nodeId, matteLayer: layerId, sourcePath: sourcePath);

    internal bool StartStabilization(Resource document, string destination, string layerId)
        => Start(document, destination, "stabilization", "", "", "", matteLayer: layerId);

    internal bool StartSpriteSheet(Resource document, string destination, CompositeSpriteBake.Options options)
        => Start(document, destination, "sprite", "", "", "", options);

    internal bool StartQueuedRender(Resource document, string destination, string format, string encoder, RenderRange range)
        => Start(document, destination, format, encoder, "", "", range: range);

    private bool Start(Resource document, string destination, string format, string encoder, string graphId, string nodeId,
        CompositeSpriteBake.Options? sprite = null, string matteLayer = "", string sourcePath = "", RenderRange? range = null,
        string[]? namedNodes = null)
    {
        if (busy || !IsInsideTree()) return false;
        var bakeSource = graphId.Length == 0 && format != "matte" ? new CompositeImageSequence.BakeSource("", 0, 0)
            : CompositeImageSequence.BakeSource.Capture(sourcePath.Length > 0 ? sourcePath : document.ResourcePath);
        using var preview = new CompositeWorkspacePreview();
        int maximumAxis = range is { MaxAxis: > 0 } limited ? limited.MaxAxis : int.MaxValue;
        var snapshot = preview.Prepare(document, maximumAxis, draft: false);
        busy = true; _cancellation = new CancellationTokenSource();
        _ = Run(snapshot, destination, format.ToLowerInvariant(), encoder, graphId, nodeId, sprite, matteLayer,
            bakeSource, range, namedNodes, _cancellation.Token);
        return true;
    }

    private void Report(string message) { if (IsInsideTree()) EmitSignal(SignalName.progress, message); }
    private async Task Run(Resource document, string destination, string format, string encoder,
        string graphId, string nodeId, CompositeSpriteBake.Options? sprite, string matteLayer,
        CompositeImageSequence.BakeSource bakeSource, RenderRange? range, string[]? namedNodes, CancellationToken cancellation)
    {
        string? temporary = null; string? encodedFile = null; string? metadataStaging = null;
        List<string>? publishedFrames = null;
        bool success = false, includesAudio = false;
        long started = Stopwatch.GetTimestamp();
        string Elapsed() => $" · {Stopwatch.GetElapsedTime(started).TotalSeconds:F2} s";
        try
        {
            using var snapshot = document;
            // Let callers subscribe to completion before validation can fail.
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            cancellation.ThrowIfCancellationRequested();
            Report("Preparing media render…");
            if (format == "stabilization")
            {
                await SaveStabilization(document, matteLayer, destination, cancellation);
                success = true;
                Report("Saved stabilization transforms · " + destination + Elapsed());
                return;
            }
            if (format is not ("mp4" or "png" or "exr" or "named-exr" or "sprite" or "matte"))
                throw new InvalidOperationException("Choose PNG, EXR, matte PNG, MP4, or sprite sheet output.");
            bool matteOnly = format == "matte";
            bool namedExr = format == "named-exr";
            if (format == "mp4" && string.IsNullOrWhiteSpace(encoder)) throw new InvalidOperationException("Video export requires FFmpeg.");
            double rate = OutputFrameRate(document), duration = document.Get("duration").AsDouble();
            double startTime = sprite?.Start ?? range?.Start ?? 0;
            double span = duration;
            if (range is { } window)
            {
                rate = window.FrameRate > 0 ? window.FrameRate : rate;
                if (!double.IsFinite(window.Start + window.End) || window.Start < 0 ||
                    window.End > duration || !(window.End > window.Start))
                    throw new InvalidOperationException("The queued frame range is outside the composition.");
                span = window.End - window.Start;
            }
            if (!double.IsFinite(rate) || rate <= 0 || !double.IsFinite(duration) || duration < 0 || duration * rate > int.MaxValue)
                throw new InvalidOperationException("The composition duration or frame rate is invalid.");
            using var atlas = sprite == null ? null : new CompositeSpriteBake(sprite, document.Get("canvas_size").AsVector2I(), duration);
            if (sprite != null)
            {
                rate = sprite.Rate;
            }
            int frames = atlas?.Sheet.FrameCount ?? CountFrames(startTime, range?.End ?? duration, rate);
            string absolute = ProjectSettings.GlobalizePath(destination);
            string safeTitle = document.Get("title").AsString().Trim();
            foreach (char invalid in ":/\\?*\"|%<>") safeTitle = safeTitle.Replace(invalid, '_');
            string prefix = safeTitle + "_";
            if (matteOnly) prefix += "matte_";
            using var graphRules = new CompositeWorkspaceGraphEdits();
            Resource? passGraph = graphId.Length == 0 ? null : graphRules.find_graph(document, graphId);
            NamedPass[] namedPasses = [];
            if (namedExr)
            {
                if (passGraph == null) throw new InvalidOperationException("Select a graph with two or more outputs.");
                namedPasses = NamedPasses(passGraph, namedNodes);
                prefix += "passes_";
            }
            else if (graphId.Length > 0)
            {
                using var rules = new CompositeGraph();
                if (passGraph == null || rules.node_resource(passGraph, nodeId) is not { } pass)
                    throw new InvalidOperationException("Choose a render pass node first.");
                string passName = pass.Get("kind").AsString().Replace(' ', '_');
                foreach (char invalid in ":/\\?\"*|%<>") passName = passName.Replace(invalid, '_');
                prefix += passName + "_";
            }
            string directory;
            bool sequence = format != "mp4" && atlas == null;
            if (format == "mp4")
            {
                temporary = ProjectSettings.GlobalizePath("res://.godot/compositing_render_" + Guid.NewGuid().ToString("N"));
                directory = temporary; prefix = "frame_";
            }
            else if (sequence)
            {
                temporary = Path.Combine(absolute, ".kiwi_frames_" + Guid.NewGuid().ToString("N"));
                directory = temporary;
            }
            else directory = atlas == null ? absolute : Path.GetDirectoryName(absolute) ?? ".";
            Directory.CreateDirectory(directory);
            string FrameName(int index) => prefix + index.ToString("D6", CultureInfo.InvariantCulture) + "." +
                (format == "exr" || namedExr ? "exr" : "png");
            string Frame(int index) => Path.Combine(directory, FrameName(index));
            string destinationDirectory = sequence ? absolute : directory;
            string metadata = passGraph == null && !matteOnly ? "" :
                Path.Combine(destinationDirectory, prefix + (namedExr ? "frames.jsonl" : "frames.json"));
            if (metadata.Length > 0 && File.Exists(metadata)) throw new InvalidOperationException("Pass metadata already exists. Choose another directory.");
            string dependencyRoot = ProjectAssetReference.Root();
            CompositeBakeDependencies.Stamp[] capturedDependencies =
                metadata.Length > 0 ? CompositeBakeDependencies.Capture(document, SceneRenderer, dependencyRoot) : [];
            CompositeBakeDependencies.Stamp[] dependencies = capturedDependencies;
            if (capturedDependencies.Length > 0)
            {
                Report("Fingerprinting portable bake inputs…");
                dependencies = await Task.Run(() => CompositeBakeDependencies.HashContents(
                    capturedDependencies, dependencyRoot, cancellation), cancellation);
            }
            if (sequence)
                for (int i = 0; i < frames; i++)
                    if (File.Exists(Path.Combine(destinationDirectory, FrameName(i))))
                        throw new InvalidOperationException("Sequence files already exist. Choose another directory.");
            using var evaluator = new CompositingEvaluator { SceneRenderer = SceneRenderer }; using var preview = new CompositeWorkspacePreview();
            _renderEvaluator = evaluator;
            var outputColor = new CompositeOutputColor(document, format == "mp4");
            CompositeBuffer? Evaluate(double time) => passGraph != null
                ? evaluator.evaluate_node_output(document, passGraph, nodeId, time)
                : matteLayer.Length > 0 ? evaluator.evaluate_layer_preview(document, matteLayer, time)
                : evaluator.evaluate(document, time, false);
            if (namedExr)
            {
                metadataStaging = Path.Combine(directory, prefix + "frames.jsonl");
                await RenderNamedFrames(document, passGraph!, namedPasses, evaluator, metadataStaging, Frame,
                    frames, rate, startTime, bakeSource, dependencies, cancellation);
            }
            else
            {
                for (int i = 0; i < frames; i++)
                {
                    cancellation.ThrowIfCancellationRequested(); evaluator.clear_cache();
                    double time = startTime + i / rate;
                    using (var buffer = await ReadFrame(evaluator, () => Evaluate(time), i, cancellation))
                    {
                        using var frameImage = buffer.image!;
                        using var frameValidity = buffer.validity;
                        if (atlas != null) atlas.Add(buffer, preview, i);
                        else if (format == "png" || format == "mp4" || matteOnly)
                        {
                            if (matteOnly && buffer.channel_layout != "RGBA" && buffer.channel_layout != "mask" &&
                                buffer.channel_layout != "mask_coverage")
                                throw new InvalidOperationException("Choose a mask or color output for matte export.");
                            outputColor.SavePng(buffer, Frame(i), matteOnly);
                        }
                        else
                        {
                            using var converted = passGraph == null ? outputColor.PrepareExr(buffer) : null;
                            Error error = (converted ?? frameImage).SaveExr(Frame(i), buffer.channel_layout == "depth");
                            if (error != Error.Ok) throw new IOException("Could not write frame " + i + ": " + error);
                        }
                        if (i == 0 && metadata.Length > 0)
                        {
                            metadataStaging = Path.Combine(directory, prefix + "frames." + Guid.NewGuid().ToString("N") + ".tmp");
                            File.WriteAllText(metadataStaging, PassMetadata(buffer, FrameName(0), frames, rate,
                                matteOnly ? outputColor.PngBitDepth : 0, bakeSource, startTime, dependencies));
                        }
                    }
                    Report("Rendering frame " + (i + 1) + " / " + frames);
                    await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                }
            }
            evaluator.clear_cache();
            if (format == "mp4")
            {
                // Encode beside the destination; replace it only after a successful encode.
                encodedFile = absolute + "." + Guid.NewGuid().ToString("N") + ".mp4";
                var start = new ProcessStartInfo(encoder) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
                foreach (string argument in new[] { "-nostdin", "-v", "error", "-y", "-filter_threads", "2",
                    "-filter_complex_threads", "2", "-threads", "2", "-framerate", rate.ToString(CultureInfo.InvariantCulture),
                    "-start_number", "0", "-i", Path.Combine(directory, "frame_%06d.png") }) start.ArgumentList.Add(argument);
                includesAudio = CompositeAudioPlan.From(document, directory, startTime, span)
                    .Append(start.ArgumentList, frames / rate, directory);
                string pixelFormat = outputColor.HdrVideo ? "yuv420p10le" : "yuv420p";
                string matrix = outputColor.HdrVideo ? "bt2020" : "bt709";
                double pixelAspect = document.Get("pixel_aspect_ratio").AsDouble();
                pixelAspect = double.IsFinite(pixelAspect) ? Math.Clamp(pixelAspect, .01, 100) : 1;
                string sar = pixelAspect.ToString("0.########", CultureInfo.InvariantCulture);
                string filter = "pad=ceil(iw/2)*2:ceil(ih/2)*2,scale=in_range=pc:out_range=tv:out_color_matrix=" + matrix +
                    ",format=" + pixelFormat + ",setsar=sar=" + sar + ":max=10000";
                foreach (string argument in new[] { "-t", (frames / rate).ToString("R", CultureInfo.InvariantCulture),
                    "-vf", filter, "-c:v", outputColor.HdrVideo ? "libx265" : "libx264", "-threads:v", "2",
                    "-pix_fmt", pixelFormat, "-color_range", "tv",
                    "-colorspace", outputColor.HdrVideo ? "bt2020nc" : "bt709",
                    "-color_trc", outputColor.VideoTransfer, "-color_primaries", matrix })
                    start.ArgumentList.Add(argument);
                if (outputColor.HdrVideo)
                    foreach (string argument in new[] { "-profile:v", "main10", "-tag:v", "hvc1", "-crf",
                                 (range?.VideoQuality ?? 18).ToString(CultureInfo.InvariantCulture), "-x265-params",
                                 "log-level=error:pools=2:frame-threads=2:rc-lookahead=12" })
                        start.ArgumentList.Add(argument);
                else if (range is { } videoRange)
                {
                    start.ArgumentList.Add("-crf");
                    start.ArgumentList.Add(videoRange.VideoQuality.ToString(CultureInfo.InvariantCulture));
                }
                if (!outputColor.HdrVideo)
                {
                    start.ArgumentList.Add("-x264-params");
                    start.ArgumentList.Add("rc-lookahead=12");
                }
                foreach (string argument in new[] { "-movflags", "+faststart", encodedFile })
                    start.ArgumentList.Add(argument);
                Report("Encoding video…");
                using var process = Process.Start(start) ?? throw new IOException("Could not start FFmpeg.");
                using var registration = cancellation.Register(() => { try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { } });
                var stderr = process.StandardError.ReadToEndAsync(cancellation); var stdout = process.StandardOutput.ReadToEndAsync(cancellation);
                await process.WaitForExitAsync(cancellation); string errors = await stderr; await stdout;
                cancellation.ThrowIfCancellationRequested();
                if (process.ExitCode != 0 || !File.Exists(encodedFile)) throw new IOException("FFmpeg: " + errors);
                File.Move(encodedFile, absolute, true); encodedFile = null;
            }
            if (metadata.Length > 0)
            {
                if (dependencyRoot != ProjectAssetReference.Root() ||
                    !capturedDependencies.SequenceEqual(CompositeBakeDependencies.Capture(document, SceneRenderer, dependencyRoot)))
                    throw new InvalidOperationException("A tracked bake input changed while rendering. Re-render from stable sources.");
                if (dependencies.Any(stamp => stamp.Sha256.Length > 0))
                {
                    Report("Verifying bake input fingerprints…");
                    var audit = await Task.Run(() => CompositeBakeDependencies.VerifyContent(dependencies, dependencyRoot, cancellation), cancellation);
                    if (audit.Mismatch)
                        throw new InvalidOperationException("A fingerprinted input changed or became unavailable while rendering. " + audit.Summary);
                }
            }
            if (sequence)
            {
                publishedFrames = new List<string>();
                for (int i = 0; i < frames; i++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    string path = Path.Combine(destinationDirectory, FrameName(i));
                    File.Move(Frame(i), path);
                    publishedFrames.Add(path);
                }
            }
            if (metadataStaging != null)
            {
                File.Move(metadataStaging, metadata);
                metadataStaging = null;
            }
            if (atlas != null && atlas.Save(destination) != Error.Ok)
                throw new IOException("Could not save the sprite sheet.");
            success = true; Report((format == "mp4" ? (includesAudio ? "Video exported with source audio · " : "Video exported · " ) + destination :
                atlas != null ? "Saved sprite sheet · " + destination :
                "Exported " + (namedExr ? "named EXR" : format.ToUpperInvariant()) + " sequence · " + destination) + Elapsed());
        }
        catch (OperationCanceledException) { Report("Export cancelled."); }
        catch (Exception error) { Report("Export failed: " + error.Message); }
        finally
        {
            if (_renderEvaluator != null) _ = _renderEvaluator.CancelLearnedFlow();
            _renderEvaluator = null;
            // Clean staging paths owned by this job.
            try
            {
                if (!success && publishedFrames != null)
                    foreach (string path in publishedFrames) File.Delete(path);
                if (encodedFile != null && File.Exists(encodedFile)) File.Delete(encodedFile);
                if (metadataStaging != null) File.Delete(metadataStaging);
                if (temporary != null && Directory.Exists(temporary)) Directory.Delete(temporary, true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                GD.PushWarning("Could not clean temporary render files: " + error.Message);
            }
            FinishRender(success);
        }
    }

    private void FinishRender(bool success)
    {
        busy = false;
        _cancellation?.Dispose();
        _cancellation = null;
        if (IsInsideTree()) EmitSignal(SignalName.completed, success);
    }

    private async Task<CompositeBuffer> ReadFrame(CompositingEvaluator evaluator, Func<CompositeBuffer?> evaluate,
        int frame, CancellationToken cancellation)
    {
        var waiting = Stopwatch.StartNew();
        var progress = new RenderFrameWait();
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            var buffer = evaluate();
            if (buffer?.image != null) return buffer;
            buffer?.Dispose();
            string error = evaluator.last_error;
            if (!CompositeSceneRenderHost.Pending(error) || progress.Expired(error, waiting.Elapsed.TotalSeconds))
                throw new InvalidOperationException($"Render stopped at frame {frame}: " +
                    (error.Length > 0 ? error : "The selected output produced no image."));
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            evaluator.clear_cache();
        }
    }

    internal sealed class RenderFrameWait
    {
        private readonly HashSet<string> _dependencies = new(StringComparer.Ordinal);
        private double _lastProgress;

        internal bool Expired(string pending, double elapsed)
        {
            // One export frame can wait for several media decodes and native passes in sequence.
            // Repeated or alternating messages must not keep a stalled frame alive.
            if (_dependencies.Add(pending)) _lastProgress = elapsed;
            double stallLimit = pending.StartsWith(CompositingEvaluator.WaitingForLearnedFlow, StringComparison.Ordinal) ? 120 : 40;
            return elapsed >= 180 || elapsed - _lastProgress >= stallLimit;
        }
    }

    private static string PassMetadata(CompositeBuffer pass, string firstFrame, int frames, double rate, int matteDepth,
        CompositeImageSequence.BakeSource bakeSource, double startTime, CompositeBakeDependencies.Stamp[] dependencies)
    {
        bool matteOnly = matteDepth > 0;
        string layout = matteOnly ? "matte_grayscale" : pass.channel_layout.ToString();
        string[] channels = layout switch
        {
            "depth" => new[] { "View depth (meters, zero for missing geometry)" },
            "normal_roughness" => new[] { "Normal X", "Normal Y", "Normal Z", "Roughness (-1 for missing geometry)" },
            "motion_xy" => new[] { "Previous frame offset X (pixels)", "Previous frame offset Y (pixels)", "Unused", "Valid geometry" },
            CompositeObjectIds.Layout => new[] { "Actor ID low byte / 255", "Actor ID middle byte / 255", "Actor ID high byte / 255", "Valid geometry" },
            CompositeMaterialIds.Layout => new[] { "Material ID low byte / 255", "Material ID middle byte / 255", "Material ID high byte / 255", "Valid geometry" },
            CompositeSurfaceNodes.VolumetricLayout => new[] { "Signed red radiance change", "Signed green radiance change", "Signed blue radiance change", "Affected pixel" },
            "mask" => new[] { "Coverage", "Coverage", "Coverage", "Alpha" },
            "mask_coverage" => new[] { "Coverage", "Coverage", "Coverage", "Alpha" },
            "matte_grayscale" => new[] { "Linear coverage" },
            _ => new[] { "Red", "Green", "Blue", "Alpha" }
        };
        return JsonSerializer.Serialize(new
        {
            format = matteOnly ? "kiwi-png-matte-1" : "kiwi-exr-pass-1",
            first_frame = firstFrame,
            first_index = 0,
            frame_count = frames,
            start_seconds = startTime,
            frames_per_second = rate,
            width = pass.image!.GetWidth(),
            height = pass.image.GetHeight(),
            pixel_aspect_ratio = pass.pixel_aspect_ratio,
            channel_layout = layout,
            channels,
            color_space = matteOnly ? "linear" : pass.color_space.ToString(),
            alpha_association = matteOnly ? "straight" : pass.alpha_association.ToString(),
            source_composition = bakeSource.Path,
            source_modified = bakeSource.Modified,
            source_bytes = bakeSource.Length,
            dependencies = dependencies.Select(input => new { path = input.Path, modified = input.Modified, bytes = input.Bytes, sha256 = input.Sha256 }),
            coordinate_domain = pass.coordinate_domain.ToString(),
            precision = matteOnly ? $"{matteDepth}-bit unsigned normalized integer" : pass.precision.ToString(),
            depth_units = pass.depth_units.ToString(),
            depth_convention = pass.depth_convention.ToString(),
            camera_reference = pass.camera_reference,
            motion_units = pass.motion_units,
            motion_direction = pass.motion_direction,
            motion_interval_seconds = pass.motion_interval,
            motion_source_interval_seconds = pass.motion_source_interval,
            actor_ids = layout == CompositeObjectIds.Layout ? pass.Identities : null,
            material_ids = layout == CompositeMaterialIds.Layout ? pass.Identities : null
        }, new JsonSerializerOptions { WriteIndented = true });
    }
}
