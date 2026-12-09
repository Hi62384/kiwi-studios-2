using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

public partial class MotionTrackingWorkspace
{
    private void ChoosePointCloud()
    {
        var picker = new FileDialog { Title = "Open Point Cloud", Access = FileDialog.AccessEnum.Resources,
            FileMode = FileDialog.FileModeEnum.OpenFile };
        picker.AddFilter("*.res, *.tres", "Point-cloud mesh resources");
        AddChild(picker);
        picker.Canceled += picker.QueueFree;
        picker.FileSelected += path =>
        {
            picker.QueueFree();
            using var resource = ResourceLoader.Load(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            if (resource is not ArrayMesh mesh || mesh.GetSurfaceCount() != 1 ||
                mesh.SurfaceGetPrimitiveType(0) != Mesh.PrimitiveType.Points)
            {
                _status.Text = "Choose a point-cloud mesh made from depth or reconstruction.";
                return;
            }
            using var arrays = mesh.SurfaceGetArrays(0);
            var points = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var color = arrays[(int)Mesh.ArrayType.Color];
            var scores = mesh.HasMeta(FootageDepthMesher.ConfidenceMetadata)
                ? mesh.GetMeta(FootageDepthMesher.ConfidenceMetadata) : default;
            OpenPointCloud(path.GetFile(), points, color.VariantType == Variant.Type.PackedColorArray ? color.AsColorArray() : [],
                confidence: scores.VariantType == Variant.Type.PackedByteArray ? scores.AsByteArray() : null);
        };
        picker.PopupCentered(new Vector2I(650, 440));
    }

    private void InspectSolvedPoints()
    {
        var points = document.reconstructed_points.Select(row => row["position"].AsVector3()).ToArray();
        var errors = document.reconstructed_points.Select(row => row.GetValueOrDefault("error", -1f).AsSingle()).ToArray();
        OpenPointCloud("Solved Points", points, [], errors);
    }

    private void OpenPointCloud(string title, Vector3[] points, Color[] colors, float[]? errors = null, byte[]? confidence = null)
    {
        bool found = false;
        Vector3 min = default, max = default;
        foreach (var point in points)
        {
            if (!point.IsFinite()) continue;
            min = found ? min.Min(point) : point;
            max = found ? max.Max(point) : point;
            found = true;
        }
        if (!found) { _status.Text = "The point cloud has no finite positions."; return; }
        var dialog = new AcceptDialog { Title = title, OkButtonText = "Close" };
        var column = new VBoxContainer { CustomMinimumSize = new Vector2(735, 460) };
        dialog.AddChild(column);
        var toolbar = new HBoxContainer();
        column.AddChild(toolbar);
        var bounds = new HBoxContainer();
        column.AddChild(bounds);
        var view = new SubViewportContainer { Stretch = true, SizeFlagsVertical = SizeFlags.ExpandFill,
            TooltipText = "Right-drag to orbit, middle-drag to pan, scroll to zoom, click to inspect a point." };
        column.AddChild(view);
        var viewport = new SubViewport { OwnWorld3D = true, RenderTargetUpdateMode = SubViewport.UpdateMode.Once };
        view.AddChild(viewport);
        var camera = new Camera3D();
        viewport.AddChild(camera);
        var cloud = new MeshInstance3D();
        viewport.AddChild(cloud);
        var material = new StandardMaterial3D { UsePointSize = true, PointSize = 3, VertexColorUseAsAlbedo = true,
            VertexColorIsSrgb = true, Transparency = BaseMaterial3D.TransparencyEnum.AlphaDepthPrePass,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded };
        cloud.MaterialOverride = material;
        var info = new Label();
        column.AddChild(info);
        var actions = new HBoxContainer();
        column.AddChild(actions);
        var marker = new Control { MouseFilter = MouseFilterEnum.Ignore };
        view.AddChild(marker);
        var exclude = new Button { Text = "Hide Selected Point", Disabled = true };
        var restore = new Button { Text = "Restore Hidden Points", Disabled = true };
        var save = new Button { Text = "Save Displayed Points…", Disabled = true };
        actions.AddChild(exclude);
        actions.AddChild(restore);
        actions.AddChild(save);
        var pointSize = Field("Point size", 1, 12, 3, 1);
        var density = Field("Density %", 1, 100, 100, 1);
        var low = new SpinBox[3];
        var high = new SpinBox[3];
        for (int axis = 0; axis < 3; axis++)
        {
            low[axis] = Field("XYZ"[axis] + " %", 0, 100, 0, 1, bounds);
            high[axis] = Field("to", 0, 100, 100, 1, bounds);
        }
        var color = new OptionButton();
        color.AddItem("Source color");
        color.AddItem("Height");
        color.AddItem("Solid");
        bool hasErrors = errors?.Length == points.Length, hasConfidence = confidence?.Length == points.Length;
        var confidenceCutoff = hasConfidence ? Field("Min. confidence %", 0, 100, 0, 1, actions) : null;
        var errorCutoff = hasErrors ? Field("Max. error %", 0, 100, 100, .01, actions) : null;
        if (hasErrors) color.AddItem("Reprojection error", 3);
        if (hasConfidence) color.AddItem("Depth confidence", 4);
        color.SetItemDisabled(0, colors.Length != points.Length);
        color.Select(colors.Length == points.Length ? 0 : 1);
        toolbar.AddChild(color);
        var show = new CheckButton { Text = "Visible", ButtonPressed = true };
        var fit = new Button { Text = "Fit" };
        toolbar.AddChild(show);
        toolbar.AddChild(fit);
        var center = min + (max - min) * .5f;
        float extent = Math.Max(.01f, (max - min).Length());
        float yaw = .58f, pitch = .38f, distance = extent * 1.3f;
        Vector3 target = center;
        var visible = new List<Vector3>();
        var indices = new List<int>();
        var hidden = new HashSet<int>();
        int selectedSource = -1;
        bool saving = false;
        var update = new Godot.Timer { OneShot = true, WaitTime = .12 };
        column.AddChild(update);
        update.Timeout += Rebuild;
        foreach (var field in low.Concat(high).Append(density)) field.ValueChanged += _ => update.Start();
        if (confidenceCutoff != null) confidenceCutoff.ValueChanged += _ => update.Start();
        if (errorCutoff != null) errorCutoff.ValueChanged += _ => update.Start();
        color.ItemSelected += _ => Rebuild();
        pointSize.ValueChanged += value => { material.PointSize = (float)value; Redraw(); };
        show.Toggled += value => { cloud.Visible = value; Redraw(); };
        fit.Pressed += () => { target = center; distance = extent * 1.3f; PositionCamera(); };
        exclude.Pressed += () =>
        {
            if (selectedSource < 0) return;
            hidden.Add(selectedSource);
            Rebuild();
        };
        restore.Pressed += () => { hidden.Clear(); Rebuild(); };
        save.Pressed += SaveDisplayed;
        view.Resized += Redraw;
        marker.Draw += () =>
        {
            if (selectedSource < 0 || !cloud.Visible || camera.IsPositionBehind(points[selectedSource])) return;
            var at = camera.UnprojectPosition(points[selectedSource]);
            marker.DrawArc(at, 9, 0, Mathf.Tau, 24, new Color("ffd387"), 2, true);
        };
        view.GuiInput += Navigate;
        dialog.Confirmed += dialog.QueueFree;
        dialog.Canceled += dialog.QueueFree;
        dialog.TreeExiting += () =>
        {
            var mesh = cloud.Mesh;
            cloud.Mesh = null;
            mesh?.Dispose();
            cloud.MaterialOverride = null;
            material.Dispose();
        };
        AddChild(dialog);
        dialog.PopupCentered();
        camera.MakeCurrent();
        PositionCamera();
        Rebuild();

        SpinBox Field(string label, double minValue, double maxValue, double value, double step, Control? parent = null)
        {
            parent ??= toolbar;
            parent.AddChild(new Label { Text = label });
            var field = new SpinBox { MinValue = minValue, MaxValue = maxValue, Value = value, Step = step };
            parent.AddChild(field);
            return field;
        }

        void Redraw()
        {
            viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
            marker.QueueRedraw();
        }

        void Rebuild()
        {
            const int budget = 100_000;
            Vector3 start = min, end = max;
            for (int axis = 0; axis < 3; axis++)
            {
                start[axis] = Mathf.Lerp(min[axis], max[axis], (float)low[axis].Value / 100);
                end[axis] = Mathf.Lerp(min[axis], max[axis], (float)high[axis].Value / 100);
            }
            visible.Clear();
            indices.Clear();
            var paint = new List<Color>();
            double minimumConfidence = (confidenceCutoff?.Value ?? 0) * 2.55;
            double maximumError = (errorCutoff?.Value ?? 100) / 100;
            bool InBounds(int index)
            {
                var point = points[index];
                return !hidden.Contains(index) && point.IsFinite() && point.X >= start.X && point.X <= end.X &&
                    point.Y >= start.Y && point.Y <= end.Y && point.Z >= start.Z && point.Z <= end.Z &&
                    (color.GetSelectedId() != 0 || colors.Length != points.Length || colors[index].A > 0) &&
                    (!hasConfidence || confidence![index] + .0001 >= minimumConfidence) &&
                    (!hasErrors || maximumError >= 1 || (float.IsFinite(errors![index]) && errors[index] >= 0 && errors[index] <= maximumError));
            }
            int eligible = 0;
            for (int i = 0; i < points.Length; i++)
                if (InBounds(i)) eligible++;
            int displayed = Math.Clamp((int)Math.Ceiling(eligible * density.Value / 100), 0, budget);
            long credit = eligible;
            for (int i = 0; displayed != 0 && i < points.Length && visible.Count < displayed; i++)
            {
                var point = points[i];
                if (!InBounds(i)) continue;
                if (credit < eligible) { credit += displayed; continue; }
                credit += displayed - eligible;
                visible.Add(point);
                indices.Add(i);
                float height = Math.Clamp((point.Y - min.Y) / Math.Max(.00001f, max.Y - min.Y), 0, 1);
                paint.Add(color.GetSelectedId() switch
                {
                    0 when colors.Length == points.Length => colors[i],
                    1 => new Color("4283d1").Lerp(new Color("f5bd68"), height),
                    3 when hasErrors && float.IsFinite(errors![i]) && errors[i] >= 0 =>
                        new Color("75d4bd").Lerp(new Color("f07b62"), Math.Clamp(errors[i] / .015f, 0, 1)),
                    4 when hasConfidence => new Color("544265").Lerp(new Color("7ce5c1"), confidence![i] / 255f),
                    _ => new Color("8ce3ce")
                });
            }
            var old = cloud.Mesh;
            if (visible.Count > 0)
            {
                using var arrays = new Godot.Collections.Array();
                arrays.Resize((int)Mesh.ArrayType.Max);
                arrays[(int)Mesh.ArrayType.Vertex] = visible.ToArray();
                arrays[(int)Mesh.ArrayType.Color] = paint.ToArray();
                var mesh = new ArrayMesh();
                mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Points, arrays);
                cloud.Mesh = mesh;
            }
            else cloud.Mesh = null;
            old?.Dispose();
            selectedSource = -1;
            exclude.Disabled = true;
            restore.Disabled = hidden.Count == 0;
            save.Disabled = saving || visible.Count == 0;
            info.Text = $"{visible.Count:N0} displayed · {points.Length:N0} source points";
            Redraw();
        }

        void PositionCamera()
        {
            camera.Position = target + new Vector3(Mathf.Sin(yaw) * Mathf.Cos(pitch), Mathf.Sin(pitch),
                Mathf.Cos(yaw) * Mathf.Cos(pitch)) * distance;
            camera.Near = Math.Max(.001f, extent * .0001f);
            camera.Far = Math.Max(10, extent * 100);
            camera.LookAt(target);
            Redraw();
        }

        void Navigate(InputEvent input)
        {
            if (input is InputEventMouseMotion motion)
            {
                if ((motion.ButtonMask & MouseButtonMask.Right) != 0)
                {
                    yaw -= motion.Relative.X * .009f;
                    pitch = Math.Clamp(pitch + motion.Relative.Y * .009f, -1.5f, 1.5f);
                }
                else if ((motion.ButtonMask & MouseButtonMask.Middle) != 0)
                    target += (camera.Basis.Y * motion.Relative.Y - camera.Basis.X * motion.Relative.X) * (distance * .002f);
                else return;
                PositionCamera();
            }
            else if (input is InputEventMouseButton { Pressed: true } click)
            {
                if (click.ButtonIndex is MouseButton.WheelUp or MouseButton.WheelDown)
                {
                    distance = Math.Clamp(distance * (click.ButtonIndex == MouseButton.WheelUp ? .85f : 1.18f), extent * .02f, extent * 20);
                    PositionCamera();
                }
                else if (click.ButtonIndex == MouseButton.Left && cloud.Visible)
                {
                    float best = 64;
                    int selected = -1;
                    for (int i = 0; i < visible.Count; i++)
                    {
                        var point = visible[i];
                        if (camera.IsPositionBehind(point)) continue;
                        float error = camera.UnprojectPosition(point).DistanceSquaredTo(click.Position);
                        if (error >= best) continue;
                        best = error;
                        selected = i;
                    }
                    selectedSource = selected < 0 ? -1 : indices[selected];
                    exclude.Disabled = selectedSource < 0;
                    marker.QueueRedraw();
                    if (selected < 0) { info.Text = $"{visible.Count:N0} displayed"; return; }
                    var p = visible[selected];
                    info.Text = $"Point · X {p.X:F3}   Y {p.Y:F3}   Z {p.Z:F3}";
                    if (hasErrors && float.IsFinite(errors![indices[selected]]) && errors[indices[selected]] >= 0)
                        info.Text += $" · Reprojection error {errors[indices[selected]]:P2}";
                    if (hasConfidence) info.Text += $" · Depth confidence {confidence![indices[selected]] / 255f:P0}";
                }
            }
        }

        async void SaveDisplayed()
        {
            if (saving || cloud.Mesh is not ArrayMesh source) return;
            using var copy = (ArrayMesh)source.Duplicate();
            using var displayMaterial = (StandardMaterial3D)material.Duplicate();
            copy.SurfaceSetMaterial(0, displayMaterial);
            if (hasConfidence) copy.SetMeta(FootageDepthMesher.ConfidenceMetadata, indices.Select(index => confidence![index]).ToArray());
            saving = save.Disabled = true;
            try
            {
                var answer = await GodotRequest.Resolve(dialog, ActorProjectResourceSaveDialog.pick(dialog,
                    "Save Displayed Points", title.GetBaseName() + " Filtered", "res", false, new[] { "res", "tres" }, copy));
                if (!GodotObject.IsInstanceValid(dialog) || dialog.IsQueuedForDeletion() || answer.VariantType != Variant.Type.Dictionary) return;
                using var choice = answer.AsGodotDictionary();
                string path = choice.GetValueOrDefault("path", "").AsString();
                if (choice.GetValueOrDefault("cancelled", true).AsBool() || path.Length == 0) return;
                if (Godot.FileAccess.FileExists(path) || ResourceLoader.Exists(path))
                {
                    info.Text = "Choose a new file name for the filtered cloud.";
                    return;
                }
                var result = ResourceSaver.Save(copy, path, ResourceSaver.SaverFlags.Compress);
                info.Text = result == Error.Ok ? "Saved " + path.GetFile() : $"Could not save ({result}).";
                if (result == Error.Ok) LocalProjectFilesystem.update_root_folder();
            }
            finally
            {
                saving = false;
                if (GodotObject.IsInstanceValid(save) && !save.IsQueuedForDeletion()) save.Disabled = visible.Count == 0;
            }
        }
    }
}
