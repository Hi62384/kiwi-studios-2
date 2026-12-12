using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

public partial class MotionTrackingWorkspace
{
    private readonly record struct SweepFrame(double Time, Transform3D Camera);
    private enum SweepOutput { Depth, Points, ColorSurface, TexturedSurface }

    private void DepthSweepDialog()
    {
        if (_video.Count == 0) { _status.Text = FootageStatus(); return; }
        if (_work != null || document.camera_samples.Count < 3)
        {
            _status.Text = "Set footage and solve at least three views with camera motion.";
            return;
        }
        var project = document;
        long sourceSignature = ReconstructionSource(project);
        var frames = project.camera_samples.Where(row => row.GetValueOrDefault("valid", true).AsBool() &&
                row.ContainsKey("time") && row.ContainsKey("pose"))
            .Select(row => new SweepFrame(row["time"].AsDouble(), row["pose"].AsTransform3D()))
            .Where(frame => double.IsFinite(frame.Time) && FootageCameraCalibration.ValidCamera(frame.Camera)).ToArray();
        if (frames.Length < 3)
        {
            _status.Text = "At least three valid, rigid calibrated camera poses are required.";
            return;
        }
        var reference = frames.MinBy(frame => Math.Abs(frame.Time - project.cursor));
        if (Math.Abs(reference.Time - project.cursor) > 1.1 / FrameRate())
        {
            _status.Text = "Move the playhead to a solved camera frame.";
            return;
        }

        var inverse = reference.Camera.AffineInverse();
        var known = project.reconstructed_points.Select(row => -(inverse * row["position"].AsVector3()).Z)
            .Where(distance => float.IsFinite(distance) && distance > .001f).OrderBy(distance => distance).ToArray();
        var dialog = new ConfirmationDialog { Name = "DepthSweepDialog", Title = "Estimate Depth from Footage", OkButtonText = "Estimate depth" };
        AddChild(dialog);
        var form = new VBoxContainer { CustomMinimumSize = new Vector2(350, 0) };
        dialog.AddChild(form);
        form.AddChild(new Label { Text = $"Reference frame at {reference.Time:F3} s" });
        var near = new SpinBox { Name = "DepthSweepNear", MinValue = .001, MaxValue = 10000, Step = .001,
            Value = known.Length == 0 ? .5 : known[(known.Length - 1) / 10] * .65, Suffix = " units" };
        var far = new SpinBox { Name = "DepthSweepFar", MinValue = .002, MaxValue = 100000, Step = .001,
            Value = known.Length == 0 ? 40 : known[(known.Length - 1) * 9 / 10] * 1.6, Suffix = " units" };
        var size = new SpinBox { Name = "DepthSweepSize", MinValue = 64, MaxValue = 384, Step = 16, Value = 256, Suffix = " px" };
        var steps = new SpinBox { MinValue = 16, MaxValue = 96, Step = 1, Value = 64 };
        var search = new SpinBox { MinValue = .1, MaxValue = 60, Step = .1, Value = 3, Suffix = " s" };
        var confidence = new CheckButton { Text = "Include confidence in EXR", ButtonPressed = true,
            TooltipText = "Red stores scene depth. Green stores match confidence from 0 to 1." };
        var crossCheck = new CheckButton { Text = "Cross-check depth in nearby views", ButtonPressed = true,
            TooltipText = "Solves depth from two additional viewpoints to remove inconsistent surfaces." };
        var excludeMoving = new CheckButton { Text = "Exclude tracked objects and people", ButtonPressed = true,
            TooltipText = "Masks tracked object outlines and the bounds of tracked body landmarks before depth matching." };
        var output = new OptionButton { Name = "DepthSweepOutput" };
        output.AddItem("Depth map (EXR)");
        output.AddItem("Fused color point cloud");
        output.AddItem("Fused color surface mesh");
        output.AddItem("Fused textured surface mesh");
        var balance = ProjectionBalancePicker();
        var projectionInset = ProjectionInsetControl();
        var fillGaps = ProjectionGapToggle();
        balance.Disabled = fillGaps.Disabled = true;
        projectionInset.Editable = false;
        projectionInset.ValueChanged += inset => fillGaps.Disabled = balance.Disabled || inset > 0;
        var spacing = new SpinBox { Name = "DepthFusionSpacing", MinValue = .0001, MaxValue = 10000, Step = .0001,
            Value = Math.Sqrt(near.Value * far.Value) / 200, Suffix = " units", Editable = false,
            TooltipText = "Samples in the same 3D cell merge. Smaller cells retain more detail." };
        output.ItemSelected += choice =>
        {
            bool fuse = choice != 0;
            spacing.Editable = fuse;
            balance.Disabled = choice != (long)SweepOutput.TexturedSurface;
            projectionInset.Editable = !balance.Disabled;
            fillGaps.Disabled = balance.Disabled || projectionInset.Value > 0;
            confidence.Disabled = crossCheck.Disabled = fuse;
            dialog.OkButtonText = (SweepOutput)choice switch
            {
                SweepOutput.Points => "Build point cloud",
                SweepOutput.ColorSurface or SweepOutput.TexturedSurface => "Build surface mesh",
                _ => "Estimate depth"
            };
        };
        Setting(form, "Output", output);
        Setting(form, "Texture matching", balance);
        Setting(form, "Projection inset", projectionInset);
        form.AddChild(fillGaps);
        Setting(form, "Nearest depth", near);
        Setting(form, "Farthest depth", far);
        Setting(form, "Longest image side", size);
        Setting(form, "Depth samples", steps);
        Setting(form, "Nearby views within", search);
        Setting(form, "Voxel spacing", spacing);
        form.AddChild(crossCheck);
        form.AddChild(confidence);
        form.AddChild(excludeMoving);
        string maskPath = "";
        var maskControls = new HBoxContainer();
        var chooseMask = new Button { Text = "Choose Fixed Frame Mask…" };
        var clearMask = new Button { Text = "Clear", Disabled = true };
        form.AddChild(maskControls);
        maskControls.AddChild(chooseMask);
        maskControls.AddChild(clearMask);
        chooseMask.TooltipText = "White pixels are allowed in each view. Black pixels are excluded from matching.";
        chooseMask.Pressed += () =>
        {
            var picker = new FileDialog { Title = "Choose Frame Mask", Access = FileDialog.AccessEnum.Filesystem,
                FileMode = FileDialog.FileModeEnum.OpenFile };
            picker.AddFilter("*.png, *.webp, *.bmp, *.exr", "Raster mask");
            dialog.AddChild(picker);
            picker.Canceled += picker.QueueFree;
            picker.FileSelected += path =>
            {
                maskPath = path;
                chooseMask.Text = path.GetFile();
                clearMask.Disabled = false;
                picker.QueueFree();
            };
            picker.PopupCentered(new Vector2I(640, 420));
        };
        clearMask.Pressed += () => { maskPath = ""; chooseMask.Text = "Choose Fixed Frame Mask…"; clearMask.Disabled = true; };
        dialog.Canceled += dialog.QueueFree;
        dialog.Confirmed += () =>
        {
            if (project == document)
            {
                int longest = (int)size.Value, levels = (int)steps.Value;
                float minimum = (float)near.Value, maximum = (float)far.Value;
                double window = search.Value;
                bool includeConfidence = confidence.ButtonPressed;
                bool verifyMatches = crossCheck.ButtonPressed;
                bool maskMotion = excludeMoving.ButtonPressed;
                string fixedMask = maskPath;
                var kind = (SweepOutput)output.Selected;
                var matching = (FootageTextureAtlas.Balance)balance.Selected;
                bool fillTextureGaps = !fillGaps.Disabled && fillGaps.ButtonPressed;
                float frameInset = (float)projectionInset.Value / 100;
                float voxelSize = kind != SweepOutput.Depth ? (float)spacing.Value : 0;
                Callable.From(() =>
                {
                    if (GodotObject.IsInstanceValid(this) && IsInsideTree() && project == document &&
                        sourceSignature == ReconstructionSource(project))
                        _ = EstimateDepthSweep(project, frames, reference, minimum, maximum, longest, levels, window,
                            includeConfidence, verifyMatches, voxelSize, kind, matching, fillTextureGaps, frameInset, maskMotion, fixedMask);
                }).CallDeferred();
            }
            dialog.QueueFree();
        };
        dialog.PopupCentered();
    }

    private async Task EstimateDepthSweep(MotionTrackingDocument project, SweepFrame[] frames, SweepFrame reference,
        float near, float far, int longest, int levels, double window, bool includeConfidence, bool verifyMatches,
        float voxelSize, SweepOutput output, FootageTextureAtlas.Balance balance, bool fillGaps, float frameInset,
        bool excludeMoving, string fixedMask)
    {
        if (_work != null) return;
        long sourceSignature = ReconstructionSource(project);
        if (far <= near) { _status.Text = "Farthest depth must exceed nearest depth."; return; }
        float typicalDepth = MathF.Sqrt(near * far);
        var supporting = new List<SweepFrame>(3);
        var suitable = frames.Where(frame => Math.Abs(frame.Time - reference.Time) is > .00001 &&
                Math.Abs(frame.Time - reference.Time) <= window && frame.Camera.Basis.Z.Dot(reference.Camera.Basis.Z) > .65f &&
                FootageShotCuts.SameShot(project.shot_cuts, reference.Time, frame.Time))
            .DistinctBy(frame => frame.Time)
            .Select(frame =>
            {
                Vector3 offset = frame.Camera.Origin - reference.Camera.Origin;
                float parallax = offset.Cross(reference.Camera.Basis.Z).Length() / typicalDepth;
                return (Frame: frame, Parallax: parallax);
            })
            .Where(item => item.Parallax is > .006f and < .6f)
            .OrderBy(item => Math.Abs(item.Parallax - .14f));
        foreach (var item in suitable)
        {
            if (supporting.Any(other => other.Camera.Origin.DistanceTo(item.Frame.Camera.Origin) < typicalDepth * .006f)) continue;
            supporting.Add(item.Frame);
            if (supporting.Count == 3) break;
        }
        if (supporting.Count < 2)
        {
            _status.Text = "Choose a range with two more solved views that overlap and have camera movement.";
            return;
        }
        int width = _video.GetValueOrDefault("width", 0).AsInt32(), height = _video.GetValueOrDefault("height", 0).AsInt32();
        if (width < 1 || height < 1) { _status.Text = "The footage stream could not be read."; return; }
        if (Math.Abs(_video.GetValueOrDefault("rotation", 0).AsInt32()) % 180 == 90) (width, height) = (height, width);
        double scale = (double)longest / Math.Max(width, height);
        var size = new Vector2I((int)Math.Round(width * scale), (int)Math.Round(height * scale));
        if (Math.Min(size.X, size.Y) < 24) { _status.Text = "Increase the analysis size to at least 24 pixels on both sides."; return; }

        using var operation = new CancellationTokenSource();
        _work = operation;
        bool surfaceMesh = output is SweepOutput.ColorSurface or SweepOutput.TexturedSurface;
        try
        {
            Refresh();
            _status.Text = "Decoding views and estimating depth…";
            string file = ProjectSettings.GlobalizePath(project.footage);
            string ffmpeg = ActorVideo.executable("ffmpeg"), ffprobe = ActorVideo.executable("ffprobe");
            var lens = Lens(project);
            double tolerance = 1.1 / FrameRate();
            var exclusions = excludeMoving ? supporting.Prepend(reference).ToDictionary(frame => frame.Time,
                frame => SweepExclusionPolygons(project, frame.Time, tolerance)) : null;
            var (result, cloud, atlas) = await Task.Run(async () =>
            {
                using var decode = CancellationTokenSource.CreateLinkedTokenSource(operation.Token);
                decode.CancelAfter(TimeSpan.FromSeconds(35));
                var index = await CompositeFootageDecoder.ReadIndex(ffprobe, file, decode.Token).ConfigureAwait(false);
                var baseMask = fixedMask.Length == 0 ? null : ReadProjectionMask(fixedMask, size, decode.Token);
                if (baseMask != null)
                    for (int i = 0; i < baseMask.Length; i++) baseMask[i] = baseMask[i] >= 128 ? byte.MaxValue : (byte)0;
                var used = new HashSet<double>();
                async Task<FootageDepthSweep.View?> Load(SweepFrame frame)
                {
                    double time = index.At(frame.Time);
                    if (!used.Add(time)) return null;
                    var decoded = await CompositeFootageDecoder.Decode(ffmpeg, file, time, size.X, size.Y,
                        decode.Token, index.Color).ConfigureAwait(false);
                    var rgba = index.Color.LinearDecode ? LinearProjectionBytes(decoded, size.X, size.Y, decode.Token) : decoded;
                    var pixels = new byte[size.X * size.Y];
                    for (int i = 0, row = 0; i < pixels.Length; i++, row += 4)
                        pixels[i] = (byte)((54 * rgba[row] + 183 * rgba[row + 1] + 19 * rgba[row + 2] + 128) >> 8);
                    byte[]? mask = exclusions != null && exclusions.TryGetValue(frame.Time, out var polygons)
                        ? RasterizeSweepExclusions(polygons, size) : null;
                    if (mask == null) mask = baseMask;
                    else if (baseMask != null)
                        for (int i = 0; i < mask.Length; i++) mask[i] = Math.Min(mask[i], baseMask[i]);
                    return new FootageDepthSweep.View(frame.Camera, pixels, voxelSize > 0 ? rgba : null, mask);
                }
                var first = await Load(reference).ConfigureAwait(false);
                if (first == null) return ((FootageDepthSweep.Result?)null, (FootageDepthFusion.Cloud?)null,
                    (FootageTextureAtlas.Atlas?)null);
                var views = new List<FootageDepthSweep.View>(3);
                foreach (var frame in supporting)
                    if (await Load(frame).ConfigureAwait(false) is { } view) views.Add(view);
                var matches = views.ToArray();
                var initial = FootageDepthSweep.Estimate(first, matches, size, lens, near, far, levels, operation.Token);
                if (voxelSize > 0 && initial != null)
                {
                    var referenceDepth = new FootageDepthConsistency.DepthView(first, initial,
                        (1 / near - 1 / far) / Math.Max(1, levels - 1), ProjectionMask: first.AnalysisMask);
                    var peers = FootageDepthConsistency.SolvePeers(first, matches, size, lens, near, far, levels, operation.Token);
                    var solvedViews = FootageDepthFusion.VerifyViews(peers.Prepend(referenceDepth).ToArray(), size, lens, operation.Token);
                    var fused = FootageDepthFusion.Fuse(solvedViews, size, lens, voxelSize, operation.Token);
                    if (surfaceMesh && fused != null)
                        fused = FootageSurfaceFusion.Build(fused, solvedViews, size, lens, voxelSize, operation.Token);
                    var texture = output == SweepOutput.TexturedSurface && fused != null
                        ? FootageTextureAtlas.Bake(fused, solvedViews, size, lens, voxelSize, operation.Token, balance, fillGaps, frameInset) : null;
                    return (initial, fused, texture);
                }
                var depth = verifyMatches && initial != null
                    ? FootageDepthConsistency.Verify(initial, first, matches, size, lens, near, far, levels, operation.Token)
                    : initial;
                return (depth, null, null);
            }, operation.Token);
            if (_work != operation || project != document || !IsInsideTree() || operation.IsCancellationRequested) return;
            if (sourceSignature != ReconstructionSource(project))
            {
                _status.Text = "Reconstruction inputs changed during processing. Estimate depth again.";
                return;
            }
            if (voxelSize > 0)
            {
                string title = surfaceMesh ? "Fused Footage Surface" : "Fused Footage Points";
                if (atlas != null) await SaveReconstructedMesh(project, atlas.Geometry, "Textured Footage Surface", false,
                    reference.Time, cancellation: operation.Token, atlas: atlas, expectedSource: sourceSignature);
                else if (cloud == null) _status.Text = "The views did not agree on enough depth for this output.";
                else await SaveReconstructedMesh(project, cloud.Geometry, title, false, reference.Time, cloud.Colors, operation.Token,
                    expectedSource: sourceSignature);
                return;
            }
            if (result == null || result.ValidPixels == 0)
            {
                _status.Text = "No reliable depth found. Check the depth range, camera poses, and scene overlap.";
                return;
            }
            float[] channels = result.Depth;
            if (includeConfidence)
            {
                channels = new float[result.Depth.Length * 3];
                for (int i = 0; i < result.Depth.Length; i++)
                {
                    channels[3 * i] = result.Depth[i];
                    channels[3 * i + 1] = result.Confidence[i] / 255f;
                }
            }
            byte[] bytes = new byte[channels.Length * sizeof(float)];
            Buffer.BlockCopy(channels, 0, bytes, 0, bytes.Length);
            using var image = Image.CreateFromData(size.X, size.Y, false, includeConfidence ? Image.Format.Rgbf : Image.Format.Rf, bytes);
            await SaveDepthMap(project, operation, image, "Footage Depth", (double)result.ValidPixels / result.Depth.Length,
                KiwiFootageDepthMap.Method.Multiview, reference.Time, reference.Camera, Lens(project), project.footage, includeConfidence,
                expectedSource: sourceSignature);
        }
        catch (OperationCanceledException)
        {
            if (!operation.IsCancellationRequested && IsInsideTree()) _status.Text = "The footage could not be decoded in time.";
        }
        catch (Exception error) { if (_work == operation && IsInsideTree()) _status.Text = error.Message; }
        finally
        {
            if (_work == operation)
            {
                _work = null;
                if (IsInsideTree()) Refresh();
            }
        }
    }

    private static Vector2[][] SweepExclusionPolygons(MotionTrackingDocument project, double time, double tolerance)
    {
        var result = new List<Vector2[]>();
        foreach (var track in project.object_tracks) AddObject(track.region, track.samples, track.reference_time);
        if (project.object_tracks.Count == 0) AddObject(project.object_region, project.object_samples, project.object_reference_time);
        var people = new Dictionary<string, List<Vector2>>();
        foreach (var track in project.tracks)
        {
            string group = track.GetValueOrDefault("body_group", "").AsString();
            if (group.Length == 0) continue;
            var samples = ReadSamples(track);
            if (samples.Count == 0) continue;
            var sample = samples.MinBy(row => Math.Abs(row.Time - time));
            if (sample.Lost || !sample.Point.IsFinite() || Math.Abs(sample.Time - time) > tolerance ||
                !FootageShotCuts.SameShot(project.shot_cuts, sample.Time, time)) continue;
            if (!people.TryGetValue(group, out var points)) people[group] = points = new List<Vector2>();
            points.Add(sample.Point);
        }
        foreach (var person in people.Values)
        {
            if (person.Count < 3) continue;
            var min = person.Aggregate(Vector2.One, (corner, point) => corner.Min(point));
            var max = person.Aggregate(Vector2.Zero, (corner, point) => corner.Max(point));
            var margin = ((max - min) * .15f).Max(Vector2.One * .01f);
            min -= margin;
            max += margin;
            result.Add([min, new Vector2(max.X, min.Y), max, new Vector2(min.X, max.Y)]);
        }
        return result.ToArray();

        void AddObject(Rect2 region, Godot.Collections.Array<Godot.Collections.Dictionary> samples, double reference)
        {
            if (!region.HasArea()) return;
            var row = ObjectObservationAt(samples, project.shot_cuts, time, tolerance);
            if (row != null && row.GetValueOrDefault("valid", false).AsBool() &&
                !row.GetValueOrDefault("identity_uncertain", false).AsBool() &&
                time - row.GetValueOrDefault("time", double.NegativeInfinity).AsDouble() <= tolerance)
            {
                var polygon = ObjectCorners(region, row.GetValueOrDefault("matrix", Array.Empty<double>()).AsFloat64Array());
                if (polygon.Length == 4 && polygon.All(point => point.IsFinite())) result.Add(polygon);
            }
            else if (Math.Abs(reference - time) <= tolerance * .5)
                result.Add([region.Position, new Vector2(region.End.X, region.Position.Y), region.End,
                    new Vector2(region.Position.X, region.End.Y)]);
        }
    }

    private static byte[]? RasterizeSweepExclusions(Vector2[][] polygons, Vector2I size)
    {
        if (polygons.Length == 0) return null;
        var mask = new byte[size.X * size.Y];
        Array.Fill(mask, byte.MaxValue);
        foreach (var polygon in polygons)
        {
            var min = polygon.Aggregate(Vector2.One, (corner, point) => corner.Min(point)).Clamp(Vector2.Zero, Vector2.One);
            var max = polygon.Aggregate(Vector2.Zero, (corner, point) => corner.Max(point)).Clamp(Vector2.Zero, Vector2.One);
            for (int y = (int)(min.Y * size.Y); y < Math.Min(size.Y, Mathf.CeilToInt(max.Y * size.Y)); y++)
            for (int x = (int)(min.X * size.X); x < Math.Min(size.X, Mathf.CeilToInt(max.X * size.X)); x++)
            {
                var at = new Vector2((x + .5f) / size.X, (y + .5f) / size.Y);
                bool inside = false;
                for (int i = 0, previous = polygon.Length - 1; i < polygon.Length; previous = i++)
                {
                    var a = polygon[previous];
                    var b = polygon[i];
                    if ((a.Y > at.Y) == (b.Y > at.Y)) continue;
                    if (at.X < a.X + (b.X - a.X) * (at.Y - a.Y) / (b.Y - a.Y)) inside = !inside;
                }
                if (inside) mask[y * size.X + x] = 0;
            }
        }
        return mask;
    }

    private async Task SaveDepthMap(MotionTrackingDocument project, CancellationTokenSource operation, Image image,
        string title, double coverage, KiwiFootageDepthMap.Method method, double time, Transform3D? camera,
        FootageCameraCalibration.Intrinsics lens, string source, bool confidence = false, Vector2 approximateRange = default,
        string secondaryImage = "", long? expectedSource = null,
        FootageMonocularDepthCalibration.Fit? monocularCalibration = null)
    {
        int depthUnits = method == KiwiFootageDepthMap.Method.Monocular ? 3 :
            method == KiwiFootageDepthMap.Method.Stereo || project.metric_scale_known ? 1 : 2;
        var answer = await GodotRequest.Resolve(this, ActorProjectResourceSaveDialog.pick(this, "Save depth map",
            title, depthUnits == 1 ? "exr" : "res", false, new[] { "exr", "res", "tres" }, image));
        if (project != document || _work != operation || !IsInsideTree() || operation.IsCancellationRequested ||
            answer.VariantType != Variant.Type.Dictionary) return;
        if (expectedSource.HasValue && expectedSource.Value != ReconstructionSource(project))
        {
            _status.Text = "Reconstruction inputs changed. The stale depth map was not saved.";
            return;
        }
        using var result = answer.AsGodotDictionary();
        string path = result.GetValueOrDefault("path", "").AsString();
        if (result.GetValueOrDefault("cancelled", true).AsBool() || path.Length == 0) return;
        Error saved;
        if (path.GetExtension().Equals("exr", StringComparison.OrdinalIgnoreCase))
            saved = image.SaveExr(ProjectSettings.GlobalizePath(path), !confidence);
        else
        {
            using var asset = new KiwiFootageDepthMap
            {
                ResourceName = title, Samples = image, SourceMethod = method, FootagePath = source,
                SecondaryImage = secondaryImage, SourceTime = time, ValidFraction = coverage, HasConfidence = confidence,
                DepthUnits = depthUnits,
                HasAlignedCamera = camera.HasValue, CameraPose = camera ?? Transform3D.Identity,
                VerticalFov = lens.VerticalFov, LensAspect = lens.Aspect, Principal = lens.Principal,
                Radial = new Vector2((float)lens.K1, (float)lens.K2), Tangential = new Vector2((float)lens.P1, (float)lens.P2),
                ProjectionModel = (int)lens.Model,
                ApproximateRange = approximateRange,
                CalibrationAnchorCount = monocularCalibration?.Anchors ?? 0,
                CalibrationInverseFit = monocularCalibration is { } fit ? new Vector2((float)fit.Slope, (float)fit.Offset) : Vector2.Zero,
                CalibrationInverseSupport = monocularCalibration is { } support ? new Vector2(support.Minimum, support.Maximum) : Vector2.Zero,
                CalibrationRelativeRms = monocularCalibration?.RelativeRms ?? 0,
                CalibrationMetricAnchors = monocularCalibration.HasValue && project.metric_scale_known
            };
            saved = ResourceSaver.Save(asset, path, ResourceSaver.SaverFlags.Compress);
            if (saved == Error.Ok) FileOperationsNative.UpdateDepthThumbnail(path, asset);
        }
        string quality = method == KiwiFootageDepthMap.Method.Monocular ? "approximate single-frame estimate" :
            $"{coverage:P0} matched · {(depthUnits == 1 ? "meters" : "relative scale")}";
        _status.Text = saved == Error.Ok ? "Saved depth · " + quality : "Could not save depth · " + saved;
        if (saved == Error.Ok) LocalProjectFilesystem.update_root_folder();
    }
}
