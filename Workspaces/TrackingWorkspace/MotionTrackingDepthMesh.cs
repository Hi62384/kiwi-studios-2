using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

public partial class MotionTrackingWorkspace
{
    private void BuildDepthMeshDialog()
    {
        var project = document;
        double time = project.cursor;
        var dialog = new ConfirmationDialog { Title = "Build Mesh from Depth", OkButtonText = "Build Mesh" };
        AddChild(dialog);
        var fields = new VBoxContainer { CustomMinimumSize = new Vector2(360, 0) };
        dialog.AddChild(fields);
        string source = "";
        var texture = ProjectionOption(project);
        var choose = new Button { Text = "Choose depth image…", TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
        fields.AddChild(choose);
        choose.Pressed += () =>
        {
            var picker = new FileDialog
            {
                Title = "Choose a depth image", FileMode = FileDialog.FileModeEnum.OpenFile, Access = FileDialog.AccessEnum.Filesystem
            };
            picker.AddFilter("*.exr, *.hdr, *.png, *.res, *.tres", "Depth maps");
            dialog.AddChild(picker);
            picker.Canceled += picker.QueueFree;
            picker.FileSelected += path =>
            {
                source = path;
                choose.Text = path.GetFile();
                dialog.GetOkButton().Disabled = false;
                bool native = KiwiFootageDepthMap.IsResourcePath(path);
                texture.Disabled = !native && (project.footage.Length == 0 || !Godot.FileAccess.FileExists(project.footage));
                texture.Text = native ? "Use saved source frame or image as texture" : "Use this footage frame as the texture";
                texture.TooltipText = native ? "Uses the source and calibration recorded by the depth asset, when available." :
                    "Embeds the current footage frame in an editable material.";
                picker.QueueFree();
            };
            picker.PopupCentered(new Vector2I(650, 430));
        };
        dialog.GetOkButton().Disabled = true;
        var normalized = new CheckButton { Text = "Depth values are normalized" };
        var reverse = new CheckButton { Text = "White is near", Disabled = true };
        fields.AddChild(normalized);
        fields.AddChild(reverse);
        var convention = new OptionButton();
        convention.AddItem("Camera Z depth");
        convention.AddItem("Distance along ray");
        Setting(fields, "Imported raster convention", convention);
        var near = new SpinBox { MinValue = .001, MaxValue = 10000, Value = .1, Step = .001, Suffix = " m", Editable = false };
        var far = new SpinBox { MinValue = .01, MaxValue = 100000, Value = 20, Step = .01, Suffix = " m", Editable = false };
        Setting(fields, "Near", near);
        Setting(fields, "Far", far);
        normalized.Toggled += active => { reverse.Disabled = !active; near.Editable = far.Editable = active; };
        var density = new SpinBox { MinValue = 8, MaxValue = 512, Step = 1, Value = 160 };
        var jump = new SpinBox { MinValue = .001, MaxValue = 1000, Step = .001, Value = .25, Suffix = " m" };
        var islands = new SpinBox { MinValue = 0, MaxValue = 10000, Step = 1,
            TooltipText = "Remove isolated mesh components with fewer faces than this value. Zero keeps all components." };
        var preserveHoles = new CheckButton { Text = "Preserve narrow depth gaps", ButtonPressed = true };
        var output = new OptionButton();
        output.AddItem("Surface mesh");
        output.AddItem("Point cloud");
        Setting(fields, "Output", output);
        output.ItemSelected += selected =>
        {
            jump.Editable = islands.Editable = selected == 0;
            preserveHoles.Disabled = selected != 0;
            dialog.OkButtonText = selected == 1 ? "Build point cloud" : "Build mesh";
        };
        Setting(fields, "Maximum samples per axis", density);
        Setting(fields, "Maximum depth gap", jump);
        Setting(fields, "Minimum faces per component", islands);
        fields.AddChild(preserveHoles);
        var confidence = new SpinBox { MinValue = 0, MaxValue = 1, Step = .01,
            TooltipText = "For EXR maps with confidence in the green channel. Leave at zero for ordinary depth maps." };
        Setting(fields, "Minimum confidence", confidence);
        fields.AddChild(texture);
        var preview = new CheckButton { Text = "Preview before saving", ButtonPressed = true };
        fields.AddChild(preview);
        dialog.Confirmed += () =>
        {
            if (project == document)
                _ = BuildDepthMesh(source, project, time, normalized.ButtonPressed, reverse.ButtonPressed,
                    (float)near.Value, (float)far.Value, (int)density.Value, (float)jump.Value, texture.ButtonPressed,
                    (float)confidence.Value, output.Selected == 1, convention.Selected == 1, preview.ButtonPressed, (int)islands.Value,
                    preserveHoles.ButtonPressed);
            dialog.QueueFree();
        };
        dialog.Canceled += dialog.QueueFree;
        dialog.PopupCentered();
    }

    internal async Task BuildDepthMesh(string file, MotionTrackingDocument project, double time, bool normalized,
        bool reversed, float near, float far, int density, float jump, bool textured = false, float minimumConfidence = 0,
        bool pointCloud = false, bool rayDistance = false, bool preview = false, int minimumIslandFaces = 0,
        bool preserveNarrowHoles = false)
    {
        if (file.Length == 0 || _work != null) return;
        try
        {
            using var asset = KiwiFootageDepthMap.LoadAsset(file, ResourceLoader.CacheMode.IgnoreDeep);
            if (asset == null && KiwiFootageDepthMap.IsResourcePath(file))
            {
                _status.Text = "Choose a valid Kiwi depth resource.";
                return;
            }
            bool localPair = asset?.IsLocalStereoFrame == true;
            bool savedCamera = asset is { HasAlignedCamera: true } || localPair;
            if (savedCamera) time = asset!.SourceTime;
            Transform3D? pose = localPair ? Transform3D.Identity :
                asset is { HasAlignedCamera: true } ? asset.CameraPose : CameraAt(project, time, 1.1 / FrameRate());
            if (pose is not { } camera)
            {
                _status.Text = "Choose a map with a saved camera or move the playhead to a calibrated frame.";
                return;
            }
            if (asset != null)
            {
                normalized = false;
                rayDistance = false;
                if (!asset.HasConfidence) minimumConfidence = 0;
                if (!savedCamera && !CompositeFootageRelink.SameSource(asset.FootagePath, project.footage)) textured = false;
            }
            string projectionSource = savedCamera ? asset!.FootagePath : project.footage;
            if (!Godot.FileAccess.FileExists(projectionSource)) textured = false;
            if (normalized && far <= near) { _status.Text = "Far depth must exceed near depth."; return; }
            // The worker owns this uncached image for the duration of the solve.
            // Sample the original depth raster without expanding it to RGB float
            // or copying all its pixels into a second, managed raster.
            using var data = asset?.Samples ?? Image.LoadFromFile(file);
            if (data == null || data.IsEmpty() || data.IsCompressed())
            {
                _status.Text = "Choose a readable, uncompressed depth image.";
                return;
            }
            var size = data.GetSize();
            if ((long)size.X * size.Y > 32_000_000) { _status.Text = "Use a depth map with at most 32 million pixels."; return; }
            bool includeConfidence = pointCloud && asset?.HasConfidence == true;
            bool readConfidence = asset?.HasConfidence == true || minimumConfidence > 0;
            byte[]? provenance = asset?.Provenance is { } origins &&
                origins.GetSize() == size && origins.GetFormat() == Image.Format.L8 && !origins.HasMipmaps()
                ? origins.GetData() : null;
            var lens = asset?.Lens ?? Lens(project);
            bool approximate = asset?.SourceMethod == KiwiFootageDepthMap.Method.Monocular;
            long signature = ReconstructionSource(project);
            var fileStamp = CompositingEvaluator.TrackingFileStamp(file);
            var projectionStamp = textured ? AlignedSourceStamp.Capture(projectionSource) : (AlignedSourceStamp?)null;
            _status.Text = pointCloud ? "Building point cloud…" : "Building depth surface…";
            using var operation = new CancellationTokenSource();
            _work = operation;
            _stop.Disabled = false;
            _forward.Disabled = _backward.Disabled = true;
            try
            {
                var meshData = await Task.Run(() =>
                {
                    var raster = new FootageDepthMesher.RasterOptions(readConfidence, minimumConfidence, includeConfidence,
                        normalized, reversed, near, far, provenance, preserveNarrowHoles);
                    return FootageDepthMesher.Build(data, lens, camera, density, jump, pointCloud, rayDistance,
                        raster, minimumIslandFaces, operation.Token);
                }, operation.Token);
                if (_work != operation || project != document || signature != ReconstructionSource(project) ||
                    fileStamp != CompositingEvaluator.TrackingFileStamp(file))
                {
                    if (_work == operation && IsInsideTree() && project == document)
                        _status.Text = "The depth map or tracking data changed. Build the surface again.";
                    return;
                }
                if (!IsInsideTree() || project != document || operation.IsCancellationRequested) return;
                if (meshData == null)
                {
                    _status.Text = pointCloud ? "No usable depth points were found." : "No connected surface meets the depth gap limit.";
                    return;
                }
                string title = pointCloud ? "Depth Points" : "Depth Surface";
                if (approximate) title = "Approximate " + title;
                var sources = new Godot.Collections.Array<Godot.Collections.Dictionary>
                {
                    new Godot.Collections.Dictionary
                    {
                        ["map"] = file, ["footage"] = asset?.FootagePath ?? project.footage,
                        ["time"] = time, ["pose"] = camera, ["depth_units"] = approximate ? 3 : asset?.DepthUnits ?? 0,
                        ["local_pair_frame"] = localPair
                    }
                };
                await SaveReconstructedMesh(project, meshData, title, textured, time, preview: preview,
                    expectedSource: signature, depthUnits: approximate ? 3 : asset?.DepthUnits ?? 0, sources: sources,
                    externalSourcesCurrent: () => fileStamp == CompositingEvaluator.TrackingFileStamp(file) &&
                        (!projectionStamp.HasValue || projectionStamp.Value.Current()), projectionSource: projectionSource, projectionExact: savedCamera,
                    cancellation: operation.Token);
            }
            finally
            {
                if (_work == operation) { _work = null; if (IsInsideTree()) Refresh(); }
            }
        }
        catch (OperationCanceledException) { if (IsInsideTree() && project == document) _status.Text = "Depth mesh creation stopped."; }
        catch (Exception error) { if (IsInsideTree() && project == document) _status.Text = error.Message; }
    }

    private void BuildSparseMeshDialog()
    {
        if (_work != null) return;
        var project = document;
        long signature = ReconstructionSource(project);
        double time = project.cursor;
        if (CameraAt(project, time, 1.1 / FrameRate()) is not { } camera || project.reconstructed_points.Count < 3)
        {
            _status.Text = "Choose a solved frame with at least three reconstructed points.";
            return;
        }
        var points = project.reconstructed_points.Select(row => row["position"].AsVector3()).Where(point => point.IsFinite()).ToArray();
        if (points.Length < 3) return;
        var distances = points.Take(128).Select(point => points.Where(next => next != point)
            .Select(next => next.DistanceTo(point)).DefaultIfEmpty(0).Min()).OrderBy(distance => distance).ToArray();
        double spacing = Math.Clamp(distances[distances.Length / 2], .001, 100000);
        var dialog = new ConfirmationDialog { Name = "BuildSparseMesh", Title = "Build Mesh from 3D Points", OkButtonText = "Build mesh" };
        AddChild(dialog);
        var fields = new VBoxContainer { CustomMinimumSize = new Vector2(360, 0) };
        dialog.AddChild(fields);
        var edge = new SpinBox { MinValue = .001, MaxValue = 1e6, Step = .001, Value = 3 * spacing, Suffix = " units" };
        var gap = new SpinBox { MinValue = .001, MaxValue = 1e6, Step = .001, Value = 2 * spacing, Suffix = " units" };
        Setting(fields, "Maximum triangle edge", edge);
        Setting(fields, "Maximum depth gap", gap);
        var texture = ProjectionOption(project);
        fields.AddChild(texture);
        var lens = Lens(project);
        dialog.Canceled += dialog.QueueFree;
        dialog.Confirmed += () =>
        {
            float maximum = (float)edge.Value, depthGap = (float)gap.Value;
            bool textured = texture.ButtonPressed;
            _ = BuildSparseMesh(project, signature, points, lens, camera, maximum, depthGap, textured, time);
            dialog.QueueFree();
        };
        dialog.PopupCentered();
    }

    private async Task BuildSparseMesh(MotionTrackingDocument project, long signature, Vector3[] points,
        FootageCameraCalibration.Intrinsics lens, Transform3D camera, float maximum, float depthGap,
        bool textured, double time)
    {
        if (!IsInsideTree() || project != document || _work != null || signature != ReconstructionSource(project)) return;
        using var operation = new CancellationTokenSource();
        _work = operation;
        _stop.Disabled = false;
        _forward.Disabled = _backward.Disabled = true;
        _status.Text = "Building tracked surface…";
        FootageDepthMesher.Geometry? geometry;
        try
        {
            geometry = await Task.Run(() => FootageDepthMesher.BuildSparse(points, lens, camera, maximum, depthGap,
                operation.Token), operation.Token);
            if (_work != operation || !IsInsideTree() || project != document || signature != ReconstructionSource(project)) return;
            // Keep ownership of the operation through texture decode and
            // save dialog; a second job must not race a pending mesh save.
            if (geometry == null)
                _status.Text = "No surface fits those limits. Choose a wider view or increase the edge and depth limits.";
            else await SaveReconstructedMesh(project, geometry, "Tracked Surface", textured, time, cancellation: operation.Token, expectedSource: signature);
        }
        catch (OperationCanceledException)
        {
            if (IsInsideTree() && project == document) _status.Text = "Tracked surface creation stopped.";
            return;
        }
        catch (Exception error)
        {
            if (IsInsideTree() && project == document) _status.Text = error.Message;
            return;
        }
        finally
        {
            if (_work == operation)
            {
                _work = null;
                if (GodotObject.IsInstanceValid(this) && IsInsideTree()) Refresh();
            }
        }
    }

    private void FitPlaneProxyDialog()
    {
        var project = document;
        double time = project.cursor;
        if (CameraAt(project, time, 1.1 / FrameRate()) is not { } camera)
        {
            _status.Text = "Choose a solved frame to place a planar proxy.";
            return;
        }
        var points = project.reconstructed_points.Select(row => row["position"].AsVector3()).ToArray();
        var lens = Lens(project);
        var dialog = new ConfirmationDialog { Name = "FitPlaneProxy", Title = "Fit Planar Proxy", OkButtonText = "Save plane" };
        AddChild(dialog);
        var form = new VBoxContainer { CustomMinimumSize = new Vector2(360, 0) };
        dialog.AddChild(form);
        var gap = new SpinBox { Name = "ProxyPlaneTolerance", MinValue = .000001, MaxValue = 1000, Step = .000001,
            Value = .025, Suffix = " units" };
        var proxyKind = new OptionButton();
        string[] kinds = ["Floor", "Wall", "Table", "Building", "Foreground Object", "Terrain", "Static Prop"];
        foreach (var kind in kinds) proxyKind.AddItem(kind);
        proxyKind.Select(2);
        Setting(form, "Surface type", proxyKind);
        var proxyRole = new OptionButton();
        string[] roles = ["Reference Only", "Render Geometry", "Occlusion Proxy", "Collision Proxy"];
        foreach (var role in roles) proxyRole.AddItem(role);
        proxyRole.Select(0);
        Setting(form, "Intended use", proxyRole);
        var padding = new SpinBox { MinValue = 0, MaxValue = 50, Step = 1, Value = 8, Suffix = "%" };
        Setting(form, "Maximum point distance", gap);
        Setting(form, "Extend around fitted points", padding);
        var manual = new CheckButton { Text = "Place manually", ButtonPressed = points.Length < 4 };
        form.AddChild(manual);
        var manualDepth = new SpinBox { MinValue = .01, MaxValue = 10000, Step = .01, Value = 3,
            TooltipText = "Distance from the camera to the plane along its normal." };
        Setting(form, "Manual plane distance", manualDepth);
        var orientation = new OptionButton();
        orientation.AddItem("Any surface");
        orientation.AddItem("Floor · nearly horizontal");
        orientation.AddItem("Wall · nearly vertical");
        Setting(form, "Alignment", orientation);
        var status = new Label { Name = "ProxyPlaneFit", AutowrapMode = TextServer.AutowrapMode.WordSmart };
        Rect2? region = null;
        Rect2? opening = null;
        bool selectingOpening = false;
        Action? updateRegion = null;
        var polygon = new List<Vector2>();
        int movingCorner = -1;
        bool usePolygon = false;
        MotionTrackCanvas? regionView = null;
        OptionButton? boundaryTool = null;
        if (_canvas.Frame is { } frame)
        {
            regionView = new MotionTrackCanvas { Frame = frame, CustomMinimumSize = new Vector2(460, 220) };
            form.AddChild(regionView);
            var select = new Button { Text = "Select Surface Region" };
            var clear = new Button { Text = "Use Full Frame" };
            var controls = new HBoxContainer();
            form.AddChild(controls);
            controls.AddChild(select);
            controls.AddChild(clear);
            var boundary = new OptionButton();
            boundaryTool = boundary;
            foreach (string mode in new[] { "Fit rectangle", "Add corner", "Move corner", "Delete corner", "Split edge" })
                boundary.AddItem(mode);
            controls.AddChild(boundary);
            var clearBoundary = new Button { Text = "Clear Boundary" };
            controls.AddChild(clearBoundary);
            var cut = new Button { Text = "Cut Opening" };
            var clearOpening = new Button { Text = "Clear Opening" };
            var openings = new HBoxContainer();
            form.AddChild(openings);
            openings.AddChild(cut);
            openings.AddChild(clearOpening);
            cut.Pressed += () =>
            {
                selectingOpening = true;
                regionView.DrawObjectRegion = true;
                status.Text = "Drag a rectangle over the opening in the frame.";
            };
            clearOpening.Pressed += () => { opening = null; regionView.CancelRegion(); updateRegion?.Invoke(); };
            select.Pressed += () =>
            {
                selectingOpening = false;
                regionView.DrawObjectRegion = true;
                status.Text = "Drag a box around the surface points in the frame.";
            };
            clear.Pressed += () => { region = null; regionView.CancelRegion(); updateRegion?.Invoke(); };
            regionView.ObjectRegionSelected = box =>
            {
                if (selectingOpening) opening = box;
                else region = box;
                regionView.DrawObjectRegion = false;
                updateRegion?.Invoke();
            };
            boundary.ItemSelected += index =>
            {
                movingCorner = -1;
                usePolygon = index != 0;
                regionView.CancelRegion();
                updateRegion?.Invoke();
            };
            clearBoundary.Pressed += () =>
            {
                polygon.Clear();
                movingCorner = -1;
                usePolygon = false;
                boundary.Select(0);
                updateRegion?.Invoke();
            };
            regionView.PlacePoint = uv =>
            {
                if (!usePolygon) return;
                int closest = -1;
                float best = .055f * .055f;
                for (int i = 0; i < polygon.Count; i++)
                {
                    float distance = polygon[i].DistanceSquaredTo(uv);
                    if (distance >= best) continue;
                    closest = i;
                    best = distance;
                }
                switch (boundary.Selected)
                {
                    case 1 when polygon.Count < 128:
                        if (closest < 0) polygon.Add(uv);
                        break;
                    case 2 when movingCorner >= 0:
                        polygon[movingCorner] = uv;
                        movingCorner = -1;
                        break;
                    case 2 when closest >= 0:
                        movingCorner = closest;
                        status.Text = "Click the corner's new position.";
                        return;
                    case 3 when closest >= 0:
                        polygon.RemoveAt(closest);
                        break;
                    case 4 when polygon.Count is >= 2 and < 128:
                        int edge = 0;
                        float edgeDistance = float.PositiveInfinity;
                        for (int i = 0; i < polygon.Count; i++)
                        {
                            var start = polygon[i];
                            var line = polygon[(i + 1) % polygon.Count] - start;
                            float t = Math.Clamp((uv - start).Dot(line) / Math.Max(1e-10f, line.LengthSquared()), 0, 1);
                            float distance = (start + line * t).DistanceSquaredTo(uv);
                            if (distance >= edgeDistance) continue;
                            edge = i;
                            edgeDistance = distance;
                        }
                        polygon.Insert(edge + 1, uv);
                        break;
                }
                updateRegion?.Invoke();
            };
        }
        var adjustments = new FoldableContainer { Title = "Plane Transform", Folded = true };
        form.AddChild(adjustments);
        var transform = new VBoxContainer();
        adjustments.AddChild(transform);
        var width = TransformControl("Width scale", .01, 10, 1);
        var height = TransformControl("Height scale", .01, 10, 1);
        var x = TransformControl("Horizontal offset", -1000, 1000, 0);
        var y = TransformControl("Vertical offset", -1000, 1000, 0);
        var z = TransformControl("Normal offset", -1000, 1000, 0);
        var roll = TransformControl("In-plane rotation", -180, 180, 0);
        var thickness = TransformControl("Extrusion depth", 0, 1000, 0);
        thickness.TooltipText = "Adds a back and side faces at the specified depth.";
        adjustments.FoldingChanged += _ => dialog.ResetSize();
        var preview = new CheckButton { Text = "Preview before saving", ButtonPressed = true };
        form.AddChild(preview);
        var texture = ProjectionOption(project);
        form.AddChild(texture);
        form.AddChild(status);
        var scanOptions = new FoldableContainer { Title = "Surface Candidates", Folded = true };
        form.AddChild(scanOptions);
        var scanFields = new VBoxContainer();
        scanOptions.AddChild(scanFields);
        var minimumPoints = new SpinBox { MinValue = 4, MaxValue = 128, Step = 1, Value = 6 };
        var minimumArea = new SpinBox { MinValue = 0, MaxValue = 10000, Step = .01, Value = .1 };
        var mergeAngle = new SpinBox { MinValue = 0, MaxValue = 15, Step = .5, Suffix = "°",
            TooltipText = "Merge nearby planes whose normals are within this angle. Zero keeps candidates separate." };
        Setting(scanFields, "Minimum inliers", minimumPoints);
        Setting(scanFields, "Minimum area (square units)", minimumArea);
        Setting(scanFields, "Merge angle", mergeAngle);
        var detect = new Button { Text = "Detect Surfaces" };
        var candidate = new OptionButton();
        candidate.AddItem("Fit all eligible points");
        scanFields.AddChild(detect);
        scanFields.AddChild(candidate);
        scanOptions.FoldingChanged += _ => dialog.ResetSize();
        FootageGroundPlane.Surface[] surfaces = [];
        var keepDraft = new Button { Text = "Keep Editable Draft" };
        form.AddChild(keepDraft);
        (FootageDepthMesher.Geometry Mesh, int Inliers, double Error)? fit = null;
        var timer = new Godot.Timer { OneShot = true, WaitTime = .15 };
        form.AddChild(timer);
        timer.Timeout += Fit;
        updateRegion = Fit;
        void SaveDraft()
        {
            if (project != document) return;
            var before = project.Snapshot();
            project.planar_proxy_draft = new Godot.Collections.Dictionary
            {
                ["footage"] = project.footage, ["time"] = time, ["gap"] = gap.Value, ["padding"] = padding.Value,
                ["orientation"] = orientation.Selected, ["polygon"] = polygon.ToArray(), ["use_polygon"] = usePolygon,
                ["region"] = region ?? new Rect2(), ["opening"] = opening ?? new Rect2(),
                ["size"] = new Vector2((float)width.Value, (float)height.Value),
                ["offset"] = new Vector3((float)x.Value, (float)y.Value, (float)z.Value),
                ["roll"] = roll.Value, ["thickness"] = thickness.Value, ["texture"] = texture.ButtonPressed,
                ["manual"] = manual.ButtonPressed, ["manual_depth"] = manualDepth.Value,
                ["surface_points"] = candidate.Selected > 0 && candidate.Selected <= surfaces.Length
                    ? surfaces[candidate.Selected - 1].Points : Array.Empty<Vector3>()
            };
            Commit(before, keepSolutions: true);
        }
        keepDraft.Pressed += () => { SaveDraft(); status.Text = "Draft kept in the tracking document."; };
        void Fit()
        {
            bool isManual = manual.ButtonPressed;
            manualDepth.Editable = isManual;
            gap.Editable = padding.Editable = !isManual;
            var dimensions = new Vector2((float)width.Value, (float)height.Value);
            var offset = new Vector3((float)x.Value, (float)y.Value, (float)z.Value);
            if (isManual)
            {
                var manualSurface = FootageDepthMesher.ManualPlane(lens, camera, (float)manualDepth.Value, orientation.Selected,
                    dimensions, offset, (float)roll.Value);
                fit = manualSurface == null ? null : (manualSurface, 0, 0);
            }
            else
                fit = FootageDepthMesher.BuildPlane(candidate.Selected > 0 && candidate.Selected <= surfaces.Length
                        ? surfaces[candidate.Selected - 1].Points : points, lens, camera, (float)gap.Value, (float)padding.Value / 100, region,
                    orientation.Selected == 2 ? 75 : 0, orientation.Selected == 1 ? 15 : 90, dimensions, offset, (float)roll.Value);
            bool invalidBoundary = false;
            if (usePolygon && fit is { } basePlane)
            {
                var trimmed = FootageDepthMesher.TrimPlane(basePlane.Mesh, polygon, lens, camera);
                invalidBoundary = trimmed == null;
                fit = trimmed == null ? null : (trimmed, basePlane.Inliers, basePlane.Error);
            }
            bool invalidOpening = false;
            if (opening is { } cut && fit is { } surface)
            {
                var holed = FootageDepthMesher.CutPlaneOpening(surface.Mesh, cut, lens, camera);
                invalidOpening = holed == null;
                fit = holed == null ? null : (holed, surface.Inliers, surface.Error);
            }
            thickness.Editable = opening == null;
            thickness.TooltipText = opening == null ? "Adds a back and side faces at the specified depth."
                : "Clear the opening to extrude this surface.";
            if (regionView != null)
            {
                regionView.Plane = !usePolygon && opening == null && fit is { } sample ? sample.Mesh.UV : [];
                regionView.ProxyBoundary = usePolygon ? polygon.ToArray() : [];
                regionView.ProxyOpening = opening;
                regionView.QueueRedraw();
            }
            dialog.GetOkButton().Disabled = fit == null;
            status.Text = fit is { } plane
                ? isManual ? "Manual proxy · adjust distance, size, or boundary."
                    : $"Fits {plane.Inliers} points · RMS {plane.Error:G3} units"
                : invalidOpening ? "Move or shrink the opening so part of the plane remains visible."
                : invalidBoundary ? "Draw at least three corners in order around a simple boundary."
                : isManual ? "The plane crosses the view horizon. Adjust its orientation or offset."
                : "No plane fits the visible points. Change the frame or point distance.";
        }
        SpinBox TransformControl(string label, double min, double max, double value)
        {
            var field = new SpinBox { MinValue = min, MaxValue = max, Value = value, Step = .01 };
            Setting(transform, label, field);
            return field;
        }
        foreach (var field in new[] { gap, padding, width, height, x, y, z, roll, manualDepth })
            field.ValueChanged += _ => { dialog.GetOkButton().Disabled = true; timer.Start(); };
        orientation.ItemSelected += _ => Fit();
        manual.Toggled += _ => Fit();
        candidate.ItemSelected += _ => Fit();
        detect.Pressed += Detect;

        async void Detect()
        {
            var crop = region;
            float tolerance = (float)gap.Value, area = (float)minimumArea.Value;
            float angle = (float)mergeAngle.Value;
            int alignment = orientation.Selected, count = (int)minimumPoints.Value;
            detect.Disabled = true;
            status.Text = "Looking for planar surfaces…";
            try
            {
                var found = await Task.Run(() =>
                {
                    var visible = points.Where(point =>
                    {
                        var uv = FootageCameraCalibration.Project(lens, camera, point);
                        return uv.IsFinite() && uv.X is >= 0 and <= 1 && uv.Y is >= 0 and <= 1 &&
                            (crop == null || crop.Value.HasPoint(uv));
                    }).ToArray();
                    return FootageGroundPlane.FindSurfaces(visible, tolerance, count, area,
                        alignment == 2 ? 75 : 0, alignment == 1 ? 15 : 90, angle);
                });
                if (!GodotObject.IsInstanceValid(dialog) || dialog.IsQueuedForDeletion() || project != document) return;
                if (region != crop || Math.Abs(gap.Value - tolerance) > 1e-6 || orientation.Selected != alignment)
                {
                    status.Text = "The fit settings changed. Run detection again.";
                    return;
                }
                surfaces = found;
                candidate.Clear();
                candidate.AddItem("Fit all eligible points");
                for (int i = 0; i < surfaces.Length; i++)
                {
                    var surface = surfaces[i].Fit;
                    string label = surface.Normal.Y > .965f ? "Horizontal" : surface.Normal.Y < .259f ? "Vertical" : "Sloped";
                    candidate.AddItem($"{label} {i + 1} · {surface.Inliers} points · RMS {surface.Rms:G3}");
                }
                candidate.Select(found.Length == 0 ? 0 : 1);
                if (found.Length > 0) manual.SetPressedNoSignal(false);
                Fit();
                if (found.Length == 0) status.Text = "No candidate meets the area and inlier limits.";
            }
            catch (Exception problem)
            {
                if (GodotObject.IsInstanceValid(dialog) && !dialog.IsQueuedForDeletion()) status.Text = problem.Message;
            }
            finally
            {
                if (GodotObject.IsInstanceValid(detect) && !detect.IsQueuedForDeletion()) detect.Disabled = false;
            }
        }
        long signature = ReconstructionSource(project);
        dialog.Canceled += dialog.QueueFree;
        dialog.Confirmed += () =>
        {
            bool textured = texture.ButtonPressed;
            bool showPreview = preview.ButtonPressed;
            float extrusion = opening == null ? (float)thickness.Value : 0;
            if (fit is { } plane)
            {
                string kind = kinds[proxyKind.Selected];
                string role = roles[proxyRole.Selected];
                string source = manual.ButtonPressed ? "Manual placement" : "Fitted tracked points";
                SaveDraft();
                Callable.From(() =>
                {
                    if (GodotObject.IsInstanceValid(this) && IsInsideTree() && project == document && ReconstructionSource(project) == signature)
                        _ = SaveReconstructedMesh(project, FootageDepthMesher.ExtrudePlane(plane.Mesh, extrusion),
                            kind + " Proxy", textured, time, preview: showPreview, refineProjection: extrusion == 0,
                            proxyRole: role, proxySource: source);
                }).CallDeferred();
            }
            dialog.QueueFree();
        };
        var draft = project.planar_proxy_draft;
        if (draft.GetValueOrDefault("footage", "").AsString() == project.footage &&
            Math.Abs(draft.GetValueOrDefault("time", -1d).AsDouble() - time) <= .55 / FrameRate())
        {
            gap.SetValueNoSignal(draft.GetValueOrDefault("gap", gap.Value).AsDouble());
            padding.SetValueNoSignal(draft.GetValueOrDefault("padding", padding.Value).AsDouble());
            orientation.Select(Math.Clamp(draft.GetValueOrDefault("orientation", 0).AsInt32(), 0, 2));
            polygon.AddRange(draft.GetValueOrDefault("polygon", Array.Empty<Vector2>()).AsVector2Array().Take(128));
            usePolygon = boundaryTool != null && draft.GetValueOrDefault("use_polygon", false).AsBool();
            boundaryTool?.Select(usePolygon ? 1 : 0);
            var crop = draft.GetValueOrDefault("region", new Rect2()).AsRect2();
            var cut = draft.GetValueOrDefault("opening", new Rect2()).AsRect2();
            if (crop.HasArea()) region = crop;
            if (cut.HasArea()) opening = cut;
            var dimensions = draft.GetValueOrDefault("size", Vector2.One).AsVector2();
            var translate = draft.GetValueOrDefault("offset", Vector3.Zero).AsVector3();
            width.SetValueNoSignal(dimensions.X); height.SetValueNoSignal(dimensions.Y);
            x.SetValueNoSignal(translate.X); y.SetValueNoSignal(translate.Y); z.SetValueNoSignal(translate.Z);
            roll.SetValueNoSignal(draft.GetValueOrDefault("roll", 0d).AsDouble());
            manual.SetPressedNoSignal(draft.GetValueOrDefault("manual", points.Length < 4).AsBool());
            manualDepth.SetValueNoSignal(draft.GetValueOrDefault("manual_depth", 3d).AsDouble());
            thickness.SetValueNoSignal(draft.GetValueOrDefault("thickness", 0d).AsDouble());
            texture.SetPressedNoSignal(!texture.Disabled && draft.GetValueOrDefault("texture", false).AsBool());
            var retained = draft.GetValueOrDefault("surface_points", Array.Empty<Vector3>()).AsVector3Array();
            if (retained.Length >= 4 && retained.Length <= points.Length)
            {
                var available = points.ToHashSet();
                if (retained.All(available.Contains))
                {
                    surfaces = [new FootageGroundPlane.Surface(default, retained)];
                    candidate.AddItem($"Kept surface · {retained.Length} points");
                    candidate.Select(1);
                }
            }
        }
        Fit();
        dialog.PopupCentered();
    }

    private static CheckButton ProjectionOption(MotionTrackingDocument project) => new()
    {
        Name = "FootageTexture",
        Text = "Use this footage frame as the texture",
        Disabled = project.footage.Length == 0 || !Godot.FileAccess.FileExists(project.footage),
        TooltipText = "Embeds the current frame in a material you can edit or replace."
    };

    private async Task SaveReconstructedMesh(MotionTrackingDocument project, FootageDepthMesher.Geometry geometry,
        string title, bool textured, double time, Color[]? vertexColors = null, CancellationToken cancellation = default,
        FootageTextureAtlas.Atlas? atlas = null, bool preview = false, bool refineProjection = false,
        string? proxyRole = null, string? proxySource = null, long? expectedSource = null,
        int depthUnits = 0, Godot.Collections.Array<Godot.Collections.Dictionary>? sources = null,
        Func<bool>? externalSourcesCurrent = null, string? projectionSource = null, bool projectionExact = false)
    {
        string sourceFootage = projectionSource ?? project.footage;
        bool Current()
        {
            if (!GodotObject.IsInstanceValid(this) || !IsInsideTree() || project != document ||
                cancellation.IsCancellationRequested ||
                (expectedSource.HasValue && expectedSource.Value != ReconstructionSource(project))) return false;
            if (externalSourcesCurrent == null || externalSourcesCurrent()) return true;
            _status.Text = "A reconstruction source changed. The stale mesh was not saved.";
            return false;
        }
        Image? projection = null;
        try
        {
            if (atlas != null)
                projection = Image.CreateFromData(atlas.Size, atlas.Size, false, Image.Format.Rgba8, atlas.Pixels);
            else if (textured) projection = await ReadProjectionFrame(sourceFootage, time, cancellation, projectionExact);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return;
        }
        catch (Exception error)
        {
            if (GodotObject.IsInstanceValid(this) && IsInsideTree() && project == document)
                _status.Text = "Could not read the footage texture · " + error.Message;
            return;
        }
        using var picture = projection;
        if (!Current()) return;
        if (refineProjection && picture != null && CameraAt(project, time, 1.1 / FrameRate()) is { } calibration)
        {
            var lens = Lens(project);
            var dimensions = picture.GetSize();
            geometry = await Task.Run(() => FootageDepthMesher.RefineProjection(geometry, lens, calibration, dimensions, cancellation), cancellation);
            if (!Current()) return;
        }
        Color[]? colors = vertexColors;
        if (geometry.PointCloud && picture != null)
        {
            int width = picture.GetWidth(), height = picture.GetHeight();
            colors = geometry.UV.Select(point => picture.GetPixel(
                Math.Clamp((int)(point.X * width), 0, width - 1), Math.Clamp((int)(point.Y * height), 0, height - 1))).ToArray();
        }
        using var mesh = geometry.Mesh(colors);
        mesh.ResourceName = title;
        if (proxyRole != null)
        {
            mesh.SetMeta("reconstruction_role", proxyRole);
            mesh.SetMeta("reconstruction_source", proxySource ?? "");
        }
        if (textured && atlas == null)
        {
            mesh.SetMeta("projection_footage", sourceFootage);
            mesh.SetMeta("projection_time", time);
            mesh.SetMeta("projection_method", "Calibrated source frame");
        }
        else if (atlas != null)
        {
            mesh.SetMeta("projection_method", "Depth-checked multiview atlas");
        }
        if (geometry.PointCloud || colors != null)
        {
            using var material = new StandardMaterial3D
            {
                ResourceName = geometry.PointCloud ? "Depth Points" : "Footage Color",
                UsePointSize = geometry.PointCloud,
                PointSize = 2,
                VertexColorUseAsAlbedo = colors != null,
                VertexColorIsSrgb = colors != null,
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded
            };
            if (colors != null && Array.Exists(colors, color => color.A < 1f))
            {
                material.Transparency = BaseMaterial3D.TransparencyEnum.AlphaDepthPrePass;
            }
            mesh.SurfaceSetMaterial(0, material);
        }
        else if (picture != null)
        {
            if (atlas == null) picture.GenerateMipmaps();
            using var texture = ImageTexture.CreateFromImage(picture);
            using var material = new StandardMaterial3D
            {
                ResourceName = atlas == null ? "Footage Projection" : "Footage Texture Atlas",
                AlbedoTexture = texture,
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                TextureRepeat = false,
                TextureFilter = atlas == null ? BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic
                    : BaseMaterial3D.TextureFilterEnum.Linear
            };
            if (atlas?.TransparentGaps == true)
            {
                material.Transparency = atlas.SoftMask ? BaseMaterial3D.TransparencyEnum.AlphaDepthPrePass :
                    BaseMaterial3D.TransparencyEnum.AlphaScissor;
                material.AlphaScissorThreshold = .5f;
            }
            mesh.SurfaceSetMaterial(0, material);
        }
        if (preview && !await PreviewReconstructedMesh(mesh, geometry.PointCloud, cancellation)) return;
        if (!Current()) return;
        var formats = picture != null || colors != null ? new[] { "res", "tres" } : new[] { "tres", "res" };
        var request = ActorProjectResourceSaveDialog.pick(this, "Save reconstructed mesh", title, formats[0], false, formats, mesh);
        var answer = await GodotRequest.Resolve(this, request);
        if (!Current() ||
            answer.VariantType != Variant.Type.Dictionary) return;
        using var result = answer.AsGodotDictionary();
        string path = result.GetValueOrDefault("path", "").AsString();
        if (result.GetValueOrDefault("cancelled", true).AsBool() || path.Length == 0) return;
        string assetId = project.ReconstructionAssetId(path);
        long signature = expectedSource ?? ReconstructionSource(project);
        int units = depthUnits > 0 ? depthUnits : project.metric_scale_known ? 1 : 2;
        mesh.SetMeta("reconstruction_asset_id", assetId);
        mesh.SetMeta("reconstruction_document_id", project.reconstruction_id);
        mesh.SetMeta("reconstruction_footage", sourceFootage);
        mesh.SetMeta("reconstruction_time", time);
        mesh.SetMeta("reconstruction_depth_units", units);
        if (sources != null) mesh.SetMeta("reconstruction_sources", sources);
        var saveError = ResourceSaver.Save(mesh, path);
        if (saveError == Error.Ok)
            RecordSavedReconstruction(project, assetId, path, title, proxyRole != null ? "manual_proxy" : geometry.PointCloud ? "point_cloud" : "mesh",
                time, signature, units, sources);
        int triangles = (geometry.Indices.Length > 0 ? geometry.Indices.Length : geometry.Vertices.Length) / 3;
        string count = geometry.PointCloud ? $"{geometry.Vertices.Length:N0} points" : $"{triangles:N0} triangles";
        _status.Text = saveError == Error.Ok ? $"Saved {count} · {path.GetFile()}" : "Could not save mesh · " + saveError;
        if (saveError == Error.Ok) LocalProjectFilesystem.update_root_folder();
    }

    private async Task<Image> ReadProjectionFrame(string footage, double time, CancellationToken cancellation = default, bool exactPresentation = false)
    {
        if (time == 0 && CompositeWorkspaceFiles.RasterExtensions.Contains(footage.GetExtension().ToLowerInvariant()))
        {
            cancellation.ThrowIfCancellationRequested();
            var still = Image.LoadFromFile(ProjectSettings.GlobalizePath(footage));
            if (still == null || still.IsEmpty()) { still?.Dispose(); throw new InvalidOperationException("The source image is unreadable."); }
            if ((long)still.GetWidth() * still.GetHeight() > 8_500_000)
            {
                still.Dispose();
                throw new InvalidOperationException("The source image exceeds the projection raster budget.");
            }
            still.Convert(Image.Format.Rgba8);
            return still;
        }
        using var media = ActorVideo.info(footage);
        int width = media.GetValueOrDefault("width", 0).AsInt32(), height = media.GetValueOrDefault("height", 0).AsInt32();
        if (Math.Abs(media.GetValueOrDefault("rotation", 0).AsInt32()) % 180 == 90) (width, height) = (height, width);
        if (width <= 0 || height <= 0) throw new InvalidOperationException("The footage has no readable video stream.");
        double scale = Math.Min(1.0, Math.Sqrt(8_500_000.0 / ((long)width * height)));
        width = Math.Max(1, (int)(width * scale));
        height = Math.Max(1, (int)(height * scale));
        string source = ProjectSettings.GlobalizePath(footage);
        string probe = ActorVideo.executable("ffprobe"), decoder = ActorVideo.executable("ffmpeg");
        _status.Text = "Reading the footage frame…";
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        var index = await CompositeFootageDecoder.ReadIndex(probe, source, limit.Token);
        double frameTime = exactPresentation
            ? ResolveAlignedPresentation(index.Times, time) ?? throw new InvalidOperationException("The saved camera time does not match a source frame.")
            : index.At(time);
        var bytes = await CompositeFootageDecoder.Decode(decoder, source, frameTime, width, height, limit.Token, index.Color);
        if (!index.Color.LinearDecode) return Image.CreateFromData(width, height, false, Image.Format.Rgba8, bytes);
        var imageBytes = await Task.Run(() => LinearProjectionBytes(bytes, width, height, limit.Token), limit.Token);
        return Image.CreateFromData(width, height, false, Image.Format.Rgba8, imageBytes);
    }

    internal static byte[] LinearProjectionBytes(byte[] bytes, int width, int height, CancellationToken cancellation)
    {
        var linear = MemoryMarshal.Cast<byte, Half>(bytes);
        var rgba = new byte[width * height * 4];
        for (int output = 0; output < rgba.Length; output += 4)
        {
            if (output % (width * 4) == 0) cancellation.ThrowIfCancellationRequested();
            float r = (float)linear[output], g = (float)linear[output + 1], b = (float)linear[output + 2];
            float white = Math.Max(1, Math.Max(r, Math.Max(g, b)));
            var encoded = new Color(r / white, g / white, b / white, (float)linear[output + 3]).LinearToSrgb();
            rgba[output] = (byte)Mathf.Round(255 * Math.Clamp(encoded.R, 0, 1));
            rgba[output + 1] = (byte)Mathf.Round(255 * Math.Clamp(encoded.G, 0, 1));
            rgba[output + 2] = (byte)Mathf.Round(255 * Math.Clamp(encoded.B, 0, 1));
            rgba[output + 3] = (byte)Mathf.Round(255 * Math.Clamp(encoded.A, 0, 1));
        }
        return rgba;
    }
}
