using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

public partial class MotionTrackingWorkspace
{
    internal readonly record struct AlignedDepthInput(string Map, string Footage, double Time,
        Transform3D Camera, FootageCameraCalibration.Intrinsics Lens, bool SavedAsset = false, string ProjectionMask = "",
        int DepthUnits = 0);

    private void OpenAlignedDepthFusion()
    {
        if (_work != null) return;
        var project = document;
        var dialog = new ConfirmationDialog { Name = "AlignedDepthFusion", Title = "Fuse Aligned Depth Maps", OkButtonText = "Build reconstruction" };
        AddChild(dialog);
        var scroll = new ScrollContainer { CustomMinimumSize = new Vector2(600, 480),
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        dialog.AddChild(scroll);
        var form = new VBoxContainer { CustomMinimumSize = new Vector2(555, 0), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        scroll.AddChild(form);
        var rows = new VBoxContainer();
        form.AddChild(rows);
        var picks = new List<Func<AlignedDepthInput?>>();
        var add = new Button { Text = "+ Add calibrated frame",
            TooltipText = $"Add up to {FootageDepthFusion.MaxViews} aligned views. Analysis resolution is automatically bounded for memory." };
        form.AddChild(add);
        var grid = new VBoxContainer();
        form.AddChild(grid);
        var output = new OptionButton();
        output.AddItem("Textured surface");
        output.AddItem("Color surface");
        output.AddItem("Color point cloud");
        var simplify = SurfaceSimplificationControl();
        var balance = ProjectionBalancePicker();
        var projectionInset = ProjectionInsetControl();
        var fillGaps = ProjectionGapToggle();
        var maskDepth = new CheckButton { Text = "Apply view masks to depth",
            TooltipText = "Exclude black areas from fusion as well as from texture projection." };
        var preview = new CheckButton { Text = "Preview before saving", ButtonPressed = true };
        output.ItemSelected += _ => Update();
        projectionInset.ValueChanged += _ => Update();
        var spacing = new SpinBox { MinValue = .0001, MaxValue = 10000, Step = .001, Value = .06, Suffix = " units" };
        var size = new SpinBox { MinValue = 32, MaxValue = 512, Step = 16, Value = 256, Suffix = " px" };
        var cutoff = new SpinBox { MinValue = 0, MaxValue = 1, Step = .01,
            TooltipText = "Set above zero when the maps store confidence in the green channel." };
        Setting(grid, "Output", output);
        Setting(grid, "Color matching", balance);
        Setting(grid, "Projection inset", projectionInset);
        grid.AddChild(fillGaps);
        grid.AddChild(maskDepth);
        grid.AddChild(preview);
        Setting(grid, "Voxel spacing", spacing);
        Setting(grid, "Simplification error", simplify);
        Setting(grid, "Longest image side", size);
        Setting(grid, "Minimum confidence", cutoff);

        void Update()
        {
            var entries = picks.Select(read => read()).Where(value => value.HasValue).Select(value => value!.Value).ToArray();
            bool masked = entries.Any(entry => entry.ProjectionMask.Length > 0);
            maskDepth.Disabled = !masked;
            balance.Disabled = false;
            simplify.Editable = output.Selected != 2;
            projectionInset.Editable = output.Selected == 0;
            fillGaps.Disabled = output.Selected != 0 || masked || projectionInset.Value > 0;
            fillGaps.TooltipText = masked || projectionInset.Value > 0 ? "Texture gaps remain transparent when projections are masked or inset."
                : "Turn off to leave texels transparent where every view was blocked or failed the depth check.";
            dialog.GetOkButton().Disabled = entries.Select(value => (value.Footage, value.Time)).Distinct().Count() < 2 ||
                entries.Select(value => value.Camera.Origin).Distinct().Count() < 2;
            add.Disabled = picks.Count >= FootageDepthFusion.MaxViews;
        }
        void AddRow(MotionTrackingDocument? selected = null)
        {
            var line = new HBoxContainer();
            rows.AddChild(line);
            var shot = new Button { Text = "Choose tracking shot…", SizeFlagsHorizontal = SizeFlags.ExpandFill,
                TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
            var depth = new Button { Text = "Choose depth map…", SizeFlagsHorizontal = SizeFlags.ExpandFill,
                TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
            var frame = new OptionButton { CustomMinimumSize = new Vector2(100, 0) };
            var mask = new MenuButton { Text = "Mask", TooltipText = "Optional image mask. White areas keep the footage projection." };
            var remove = new Button { Text = "×", TooltipText = "Remove this frame" };
            line.AddChild(shot);
            line.AddChild(frame);
            line.AddChild(depth);
            line.AddChild(mask);
            line.AddChild(remove);
            string map = "";
            string projectionMask = "";
            AlignedDepthInput? savedView = null;
            var cameras = Array.Empty<(double Time, Transform3D Pose)>();
            void UseShot(MotionTrackingDocument? next)
            {
                selected = next;
                frame.Clear();
                cameras = next?.camera_samples.Where(row => row.GetValueOrDefault("valid", true).AsBool() &&
                        row.ContainsKey("time") && row.ContainsKey("pose"))
                    .Select(row => (Time: row["time"].AsDouble(), Pose: row["pose"].AsTransform3D()))
                    .Where(sample => double.IsFinite(sample.Time) && FootageCameraCalibration.ValidCamera(sample.Pose))
                    .ToArray() ?? Array.Empty<(double, Transform3D)>();
                if (cameras.Length > 0)
                {
                    foreach (var camera in cameras) frame.AddItem($"{camera.Time:F3} s");
                    frame.Select(Enumerable.Range(0, cameras.Length).MinBy(i => Math.Abs(cameras[i].Time - next!.cursor)));
                }
                frame.Disabled = cameras.Length == 0;
                shot.Disabled = false;
                shot.Text = next == null ? "Choose tracking shot…" : next.title;
                shot.TooltipText = next == null ? "Choose a calibrated shot in the same coordinate system." : next.footage;
                Update();
            }
            AlignedDepthInput? Read()
            {
                if (savedView.HasValue) return savedView.Value with { ProjectionMask = projectionMask };
                if (selected == null || selected.footage.Length == 0 || frame.Selected < 0 || frame.Selected >= cameras.Length || map.Length == 0)
                    return null;
                var choice = cameras[frame.Selected];
                return new AlignedDepthInput(map, ProjectSettings.GlobalizePath(selected.footage), choice.Time, choice.Pose,
                    Lens(selected), ProjectionMask: projectionMask, DepthUnits: selected.metric_scale_known ? 1 : 2);
            }
            Func<AlignedDepthInput?> provider = Read;
            picks.Add(provider);
            var maskMenu = mask.GetPopup();
            maskMenu.AddItem("Choose projection mask…", 0);
            maskMenu.AddItem("Clear projection mask", 1);
            maskMenu.AboutToPopup += () => maskMenu.SetItemDisabled(1, projectionMask.Length == 0);
            void UseMask(string path)
            {
                projectionMask = path;
                mask.Text = path.Length == 0 ? "Mask" : "Mask ✓";
                mask.TooltipText = path.Length == 0 ? "Optional image mask. White areas keep the footage projection." : path.GetFile();
                Update();
            }
            maskMenu.IdPressed += index =>
            {
                if (index == 1)
                {
                    UseMask("");
                    return;
                }
                var picker = new FileDialog { Title = "Choose a projection mask", Access = FileDialog.AccessEnum.Filesystem,
                    FileMode = FileDialog.FileModeEnum.OpenFile, Filters = new[] { "*.png, *.webp, *.jpg, *.jpeg, *.bmp ; Image masks" } };
                dialog.AddChild(picker);
                picker.Canceled += picker.QueueFree;
                picker.CloseRequested += picker.QueueFree;
                picker.FileSelected += path =>
                {
                    if (picks.Contains(provider)) UseMask(path);
                    picker.QueueFree();
                };
                picker.PopupCenteredRatio(.65f);
            };
            remove.Pressed += () => { picks.Remove(provider); line.QueueFree(); Update(); };
            frame.ItemSelected += _ => Update();
            shot.Pressed += () =>
            {
                using var descriptor = ActorProperty.create("depth_shot", "Tracking shot", "");
                descriptor.options["extensions"] = new[] { "tres", "res" };
                descriptor.options["native_resource_types"] = new[] { nameof(MotionTrackingDocument) };
                var picker = ActorProjectFilePicker.open(dialog, descriptor, "Choose an aligned tracking shot", false);
                picker.Connect(ActorProjectFilePicker.SignalName.finished, Callable.From<string>(path =>
                {
                    if (!GodotObject.IsInstanceValid(dialog) || dialog.IsQueuedForDeletion() || !picks.Contains(provider) ||
                        path.Length == 0 || path == ActorProjectFilePicker.EMPTY_RESOURCE) return;
                    if (ResourceLoader.Load<MotionTrackingDocument>(path) is { camera_samples.Count: > 0 } loaded) UseShot(loaded);
                    else _status.Text = "Choose a tracking shot with calibrated cameras.";
                }), (uint)(ConnectFlags.OneShot | ConnectFlags.Deferred));
            };
            depth.Pressed += () =>
            {
                var picker = new FileDialog { Title = "Choose a calibrated depth map", Access = FileDialog.AccessEnum.Filesystem,
                    FileMode = FileDialog.FileModeEnum.OpenFile, Filters = new[] { "*.exr, *.res, *.tres ; Calibrated depth" } };
                dialog.AddChild(picker);
                picker.Canceled += picker.QueueFree;
                picker.CloseRequested += picker.QueueFree;
                picker.FileSelected += path =>
                {
                    if (picks.Contains(provider))
                    {
                        if (path.GetExtension().Equals("exr", StringComparison.OrdinalIgnoreCase))
                        {
                            savedView = null;
                            map = path;
                            depth.Text = path.GetFile();
                            UseShot(selected);
                        }
                        else
                        {
                            using var asset = LoadAlignedDepthAsset(path);
                            if (asset != null)
                            {
                                savedView = new AlignedDepthInput(path, ProjectSettings.GlobalizePath(asset.FootagePath), asset.SourceTime,
                                    asset.CameraPose, asset.Lens, SavedAsset: true, DepthUnits: asset.DepthUnits);
                                depth.Text = path.GetFile();
                                shot.Text = "Saved camera";
                                shot.Disabled = frame.Disabled = true;
                                frame.Clear();
                                frame.AddItem($"{asset.SourceTime:F3} s");
                                frame.Select(0);
                                Update();
                            }
                            else _status.Text = "Choose a calibrated multiview depth asset or pair an EXR with a tracking frame.";
                        }
                    }
                    picker.QueueFree();
                };
                picker.PopupCenteredRatio(.65f);
            };
            UseShot(selected);
        }
        add.Pressed += () => AddRow();
        AddRow(project);
        AddRow();
        dialog.Confirmed += () =>
        {
            if (project == document)
            {
                var inputs = picks.Select(read => read()).Where(value => value.HasValue).Select(value => value!.Value)
                    .DistinctBy(value => (value.Footage, value.Time)).ToArray();
                _ = FuseAlignedDepth(project, inputs, (int)size.Value, (float)cutoff.Value, (float)spacing.Value,
                    output.Selected, (FootageTextureAtlas.Balance)balance.Selected, !fillGaps.Disabled && fillGaps.ButtonPressed,
                    (float)projectionInset.Value / 100, !maskDepth.Disabled && maskDepth.ButtonPressed, preview.ButtonPressed, simplify.Editable ? (float)simplify.Value : 0);
            }
            dialog.QueueFree();
        };
        dialog.Canceled += dialog.QueueFree;
        dialog.CloseRequested += dialog.QueueFree;
        dialog.PopupCentered();
    }

    // A calibrated raster belongs to a presentation frame, not whichever
    // frame happens to be visible after clamping a time to the clip.
    internal static double? ResolveAlignedPresentation(double[] times, double requested)
    {
        if (times.Length == 0 || !double.IsFinite(requested)) return null;
        int index = Array.BinarySearch(times, requested);
        if (index >= 0) return requested;
        int next = ~index;
        int nearest = next == 0 ? 0 : next == times.Length ? times.Length - 1 :
            requested - times[next - 1] <= times[next] - requested ? next - 1 : next;
        double at = times[nearest];
        if (!double.IsFinite(at)) return null;
        double gap = Math.Min(nearest > 0 ? at - times[nearest - 1] : double.PositiveInfinity,
            nearest + 1 < times.Length ? times[nearest + 1] - at : double.PositiveInfinity);
        // Account for rounded tracking timestamps, but never borrow the
        // adjacent source frame or accept a time far outside the recording.
        double tolerance = Math.Min(.025, gap * .25);
        if (times.Length == 1) tolerance = .001;
        return tolerance >= 0 && Math.Abs(at - requested) <= tolerance ? at : null;
    }

    internal readonly record struct AlignedSourceStamp(string Path, long Length, long ModifiedTicks)
    {
        internal static AlignedSourceStamp Capture(string path)
        {
            var file = new FileInfo(ProjectSettings.GlobalizePath(path));
            if (!file.Exists) throw new FileNotFoundException("A reconstruction source file is missing.", path);
            return new AlignedSourceStamp(file.FullName, file.Length, file.LastWriteTimeUtc.Ticks);
        }

        internal bool Current()
        {
            try
            {
                var file = new FileInfo(Path);
                return file.Exists && file.Length == Length && file.LastWriteTimeUtc.Ticks == ModifiedTicks;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    private async Task FuseAlignedDepth(MotionTrackingDocument project, AlignedDepthInput[] inputs, int longest,
        float threshold, float voxel, int output, FootageTextureAtlas.Balance balance, bool fillGaps, float frameInset,
        bool maskDepth, bool preview, float simplifyError = 0)
    {
        if (_work != null || inputs.Length < 2) return;
        long sourceSignature = ReconstructionSource(project);
        if (inputs.Length > FootageDepthFusion.MaxViews) return;
        int requested = longest;
        longest = FootageDepthFusion.BoundedSide(longest, inputs.Length);
        if (inputs.Where(input => input.DepthUnits > 0).Select(input => input.DepthUnits).Distinct().Skip(1).Any())
        {
            _status.Text = "The selected depth maps use different scales. Align or calibrate them to the same units before fusion.";
            return;
        }
        using var operation = new CancellationTokenSource();
        _work = operation;
        try
        {
            _playing = false;
            _play.Text = "Play";
            Refresh();
            _status.Text = longest < requested
                ? $"Checking {inputs.Length} aligned views at {longest}px (bounded memory)…"
                : $"Checking overlapping depth in {inputs.Length} calibrated views…";
            string decoder = ActorVideo.executable("ffmpeg"), probe = ActorVideo.executable("ffprobe");
            var stamps = inputs.SelectMany(input => new[] { input.Map, input.Footage, input.ProjectionMask })
                .Where(path => path.Length != 0).Distinct().Select(AlignedSourceStamp.Capture).ToArray();
            bool SourcesCurrent() => stamps.All(stamp => stamp.Current());
            var (result, atlas, presentationTimes, verified) = await Task.Run(async () =>
            {
                var views = new List<FootageDepthConsistency.DepthView>();
                var times = new List<double>(inputs.Length);
                foreach (var input in inputs)
                {
                    var loaded = await ReadAlignedDepth(input, decoder, probe, longest, threshold,
                        operation.Token, maskDepth).ConfigureAwait(false);
                    views.Add(loaded.View);
                    times.Add(loaded.Time);
                }
                var fused = FuseAlignedViewsWithEvidence(views.ToArray(), voxel, output != 2, output == 0, operation.Token,
                    balance, fillGaps, frameInset, simplifyError);
                return (fused.Cloud, fused.Atlas, times.ToArray(), fused.Verified);
            }, operation.Token);
            if (!IsInsideTree() || document != project || _work != operation || operation.IsCancellationRequested) return;
            if (sourceSignature != ReconstructionSource(project) || !SourcesCurrent())
            {
                _status.Text = "Reconstruction inputs changed during fusion. Rebuild the aligned depth maps.";
                return;
            }
            if (result == null)
            {
                _status.Text = "The maps have insufficient overlapping depth. Check the camera frames and shot alignment.";
                return;
            }
            if (output == 0 && atlas == null) { _status.Text = "The fused surface could not be textured."; return; }
            int primary = Array.FindIndex(verified, value => value);
            if (primary < 0) { _status.Text = "No independently verified source frame."; return; }
            var sources = AlignedFusionSources(inputs, presentationTimes, verified);
            await SaveReconstructedMesh(project, atlas?.Geometry ?? result.Geometry,
                atlas != null ? "Aligned Footage Surface" : output == 2 ? "Aligned Depth Points" : "Aligned Depth Surface",
                false, presentationTimes[primary], atlas == null ? result.Colors : null, operation.Token, atlas, preview,
                expectedSource: sourceSignature, depthUnits: AlignedFusionUnits(inputs),
                sources: sources, externalSourcesCurrent: SourcesCurrent, projectionSource: inputs[primary].Footage);
        }
        catch (OperationCanceledException)
        {
            if (!operation.IsCancellationRequested && _work == operation && IsInsideTree())
                _status.Text = "A source frame could not be decoded before the timeout.";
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

    internal static (FootageDepthFusion.Cloud? Cloud, FootageTextureAtlas.Atlas? Atlas) FuseAlignedViews(
        FootageDepthConsistency.DepthView[] views, float voxel, bool surface, bool textured, CancellationToken cancellation,
        FootageTextureAtlas.Balance balance = FootageTextureAtlas.Balance.Exposure, bool fillGaps = true, float frameInset = 0, float simplifyError = 0)
    {
        var result = FuseAlignedViewsWithEvidence(views, voxel, surface, textured, cancellation, balance,
            fillGaps, frameInset, simplifyError);
        return (result.Cloud, result.Atlas);
    }

    internal static (FootageDepthFusion.Cloud? Cloud, FootageTextureAtlas.Atlas? Atlas, bool[] Verified) FuseAlignedViewsWithEvidence(
        FootageDepthConsistency.DepthView[] views, float voxel, bool surface, bool textured, CancellationToken cancellation,
        FootageTextureAtlas.Balance balance = FootageTextureAtlas.Balance.Exposure, bool fillGaps = true, float frameInset = 0, float simplifyError = 0)
    {
        var contributors = new bool[views.Length];
        if (views.Length < 2 || views.Any(view => !view.PixelSize.HasValue || !view.Calibration.HasValue)) return (null, null, contributors);
        var dimensions = views[0].PixelSize!.Value;
        var lens = views[0].Calibration!.Value;
        var verified = FootageDepthFusion.VerifyViews(views, dimensions, lens, cancellation);
        var cloud = FootageDepthFusion.Fuse(verified, dimensions, lens, voxel, cancellation, balance: balance);
        if (cloud == null || cloud.ViewsUsed < 2) return (null, null, contributors);
        if (surface) cloud = FootageSurfaceFusion.Build(cloud, verified, dimensions, lens, voxel, cancellation);
        if (surface && cloud != null && simplifyError > 0)
            cloud = FootageSurfaceSimplifier.Simplify(cloud, simplifyError, cancellation);
        var atlas = textured && cloud != null
            ? FootageTextureAtlas.Bake(cloud, verified, dimensions, lens, voxel, cancellation, balance, fillGaps, frameInset) : null;
        if (cloud != null)
        {
            for (int i = 0; i < views.Length; i++)
                contributors[i] = verified.Any(view => ReferenceEquals(view.View, views[i].View) &&
                    view.Result.ValidPixels > 0 && view.View.Rgba?.LongLength == (long)view.PixelSize!.Value.X * view.PixelSize.Value.Y * 4);
        }
        return (cloud, atlas, contributors);
    }

    internal static int AlignedFusionUnits(AlignedDepthInput[] inputs) =>
        inputs.Any(input => input.DepthUnits == 3) ? 3 : inputs.All(input => input.DepthUnits == 1) ? 1 : 2;

    internal static Godot.Collections.Array<Godot.Collections.Dictionary> AlignedFusionSources(
        AlignedDepthInput[] inputs, double[] times, bool[] verified)
    {
        if (inputs.Length != times.Length || inputs.Length != verified.Length)
            throw new ArgumentException("Aligned source evidence does not match its inputs.");
        int primary = Array.FindIndex(verified, value => value);
        return new Godot.Collections.Array<Godot.Collections.Dictionary>(inputs.Select((input, index) =>
            new Godot.Collections.Dictionary
            {
                ["footage"] = input.Footage, ["map"] = input.Map, ["time"] = times[index],
                ["requested_time"] = input.Time, ["pose"] = input.Camera, ["depth_units"] = input.DepthUnits,
                ["projection_mask"] = input.ProjectionMask, ["verified_depth"] = verified[index], ["primary"] = index == primary,
                ["fov"] = input.Lens.VerticalFov, ["aspect"] = input.Lens.Aspect, ["principal"] = input.Lens.Principal,
                ["radial"] = new Vector2((float)input.Lens.K1, (float)input.Lens.K2),
                ["tangential"] = new Vector2((float)input.Lens.P1, (float)input.Lens.P2), ["projection"] = (int)input.Lens.Model
            }));
    }

    private static SpinBox SurfaceSimplificationControl() => new()
    {
        MinValue = 0, MaxValue = 10000, Step = .001, Value = 0, Suffix = " units",
        TooltipText = "Optional maximum vertex movement before texturing. Zero keeps the full mesh. Measured edges and holes are preserved."
    };

    private static OptionButton ProjectionBalancePicker()
    {
        var picker = new OptionButton
        {
            TooltipText = "Match brightness and optional color tint on 3D surfaces shared by different views."
        };
        picker.AddItem("Off");
        picker.AddItem("Exposure");
        picker.AddItem("Exposure and color");
        picker.Select((int)FootageTextureAtlas.Balance.Exposure);
        return picker;
    }

    private static CheckButton ProjectionGapToggle() => new()
    {
        Text = "Fill texture gaps with vertex colors",
        ButtonPressed = true,
        TooltipText = "Turn off to leave texels transparent where every view was blocked or failed the depth check."
    };

    private static SpinBox ProjectionInsetControl() => new()
    {
        MinValue = 0,
        MaxValue = 25,
        Step = .5,
        Suffix = "%",
        TooltipText = "Crop this percentage from each source frame edge. Overlapping views blend near the crop."
    };

    private static async Task<(FootageDepthConsistency.DepthView View, double Time)> ReadAlignedDepth(AlignedDepthInput input, string decoder,
        string probe, int longest, float threshold, CancellationToken cancellation, bool maskDepth = false)
    {
        cancellation.ThrowIfCancellationRequested();
        var (size, depth) = ReadInputDepth(input, longest, threshold);
        if (depth.ValidPixels == 0) throw new InvalidDataException($"{Path.GetFileName(input.Map)} has no valid depth.");
        // All color outputs (including vertex colors and point clouds) use
        // projection masks; applying them to measured geometry is optional.
        var projectionMask = input.ProjectionMask.Length > 0
            ? ReadProjectionMask(input.ProjectionMask, size, cancellation) : null;
        if (maskDepth && projectionMask != null)
        {
            int valid = depth.ValidPixels;
            for (int i = 0; i < projectionMask.Length; i++)
            {
                if (i % size.X == 0) cancellation.ThrowIfCancellationRequested();
                if (projectionMask[i] >= 128 || !(depth.Depth[i] > 0)) continue;
                depth.Depth[i] = 0;
                depth.Confidence[i] = 0;
                valid--;
            }
            if (valid == 0) throw new InvalidDataException($"{Path.GetFileName(input.Map)} has no depth inside its mask.");
            depth = depth with { ValidPixels = valid };
        }
        using var decode = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        decode.CancelAfter(TimeSpan.FromSeconds(30));
        var index = await CompositeFootageDecoder.ReadIndex(probe, input.Footage, decode.Token).ConfigureAwait(false);
        if (ResolveAlignedPresentation(index.Times, input.Time) is not { } time)
            throw new InvalidDataException($"The recorded camera time for {Path.GetFileName(input.Map)} no longer matches a source frame. Relink the original footage or select the correct frame.");
        var raw = await CompositeFootageDecoder.Decode(decoder, input.Footage, time,
            size.X, size.Y, decode.Token, index.Color).ConfigureAwait(false);
        var pixels = index.Color.LinearDecode ? LinearProjectionBytes(raw, size.X, size.Y, decode.Token) : raw;
        return (new FootageDepthConsistency.DepthView(new FootageDepthSweep.View(input.Camera, Array.Empty<byte>(), pixels),
            depth, 0, size, input.Lens, projectionMask), time);
    }

    private static byte[] ReadProjectionMask(string path, Vector2I size, CancellationToken cancellation)
    {
        using var image = Image.LoadFromFile(path);
        if (image == null || image.IsEmpty() || (long)image.GetWidth() * image.GetHeight() > 32_000_000)
            throw new InvalidDataException($"Could not read projection mask {Path.GetFileName(path)} within the pixel budget.");
        if (image.HasMipmaps()) image.ClearMipmaps();
        image.Resize(size.X, size.Y, Image.Interpolation.Bilinear);
        image.Convert(Image.Format.Rgba8);
        var pixels = image.GetData();
        var mask = new byte[size.X * size.Y];
        for (int y = 0; y < size.Y; y++)
        {
            cancellation.ThrowIfCancellationRequested();
            for (int x = 0; x < size.X; x++)
            {
                int point = y * size.X + x, at = point * 4;
                float luminance = pixels[at] * .2126f + pixels[at + 1] * .7152f + pixels[at + 2] * .0722f;
                mask[point] = (byte)Mathf.RoundToInt(luminance * pixels[at + 3] / 255);
            }
        }
        return mask;
    }

    private static KiwiFootageDepthMap? LoadAlignedDepthAsset(string path)
    {
        if (!KiwiFootageDepthMap.IsResourcePath(path) || !ResourceLoader.Exists(path)) return null;
        var resource = ResourceLoader.Load(path, cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
        if (resource is KiwiFootageDepthMap
            { IsUsable: true, HasAlignedCamera: true, LocalPairFrame: false } asset &&
            asset.SourceMethod is KiwiFootageDepthMap.Method.Multiview or KiwiFootageDepthMap.Method.Stereo &&
            asset.FootagePath.Length > 0)
            return asset;
        resource?.Dispose();
        return null;
    }

    private static (Vector2I Size, FootageDepthSweep.Result Depth) ReadInputDepth(AlignedDepthInput input, int longest, float threshold)
    {
        if (!input.SavedAsset)
        {
            using var exr = Image.LoadFromFile(input.Map);
            return ReadDepthChannels(exr, input.Map, longest, threshold, threshold > 0);
        }

        using var asset = LoadAlignedDepthAsset(input.Map);
        if (asset == null || asset.CameraPose != input.Camera || asset.SourceTime != input.Time || asset.Lens != input.Lens ||
            input.DepthUnits != 0 && asset.DepthUnits != input.DepthUnits ||
            ProjectSettings.GlobalizePath(asset.FootagePath) != input.Footage)
            throw new InvalidDataException($"The calibration for {Path.GetFileName(input.Map)} changed. Select the depth map again.");
        // IgnoreDeep opens a private asset, so resampling can reuse its image.
        using var image = asset.Samples!;
        return ReadDepthChannels(image, input.Map, longest, asset.HasConfidence ? threshold : 0, asset.HasConfidence);
    }

    internal static (Vector2I Size, FootageDepthSweep.Result Depth) ReadDepthChannels(Image? image, string path, int longest,
        float threshold, bool hasConfidence)
    {
        if (image == null || image.IsEmpty() || (long)image.GetWidth() * image.GetHeight() > 32_000_000)
            throw new InvalidDataException($"Could not read depth map {Path.GetFileName(path)} within the pixel budget.");
        if (longest is < 16 or > 512 || !float.IsFinite(threshold) || threshold is < 0 or > 1)
            throw new InvalidDataException("Depth resampling size or confidence threshold is invalid.");
        var size = image.GetSize();
        float scale = Math.Min(1, longest / (float)Math.Max(size.X, size.Y));
        size = (Vector2I)((Vector2)size * scale).Round();
        if (Math.Min(size.X, size.Y) < 16) throw new InvalidDataException("Each depth map needs at least 16 pixels on both axes.");
        if (image.HasMipmaps()) image.ClearMipmaps();
        image.Resize(size.X, size.Y, Image.Interpolation.Nearest);
        image.Convert(hasConfidence ? Image.Format.Rgbf : Image.Format.Rf);
        var raw = MemoryMarshal.Cast<byte, float>(image.GetData());
        int stride = hasConfidence ? 3 : 1;
        var depth = new float[size.X * size.Y];
        var confidence = new byte[depth.Length];
        int valid = 0;
        for (int i = 0; i < depth.Length; i++)
        {
            float value = raw[i * stride], score = hasConfidence ? raw[i * stride + 1] : 1;
            if (!float.IsFinite(value) || value <= .00001f || !float.IsFinite(score) || score <= 0 || score < threshold) continue;
            depth[i] = value;
            confidence[i] = (byte)Math.Clamp(Mathf.RoundToInt(score * 255), 1, 255);
            valid++;
        }
        return (size, new FootageDepthSweep.Result(depth, confidence, valid));
    }
}
