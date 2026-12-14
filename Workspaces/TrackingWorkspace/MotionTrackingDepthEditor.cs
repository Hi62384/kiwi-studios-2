using Godot;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Edits = FootageDepthEdits;

public partial class MotionTrackingWorkspace
{
    private void ChooseDepthMapToEdit()
    {
        var picker = new FileDialog
        {
            Title = "Choose a Kiwi Depth Map", Access = FileDialog.AccessEnum.Resources,
            FileMode = FileDialog.FileModeEnum.OpenFile
        };
        picker.AddFilter("*.res, *.tres", "Kiwi depth resources");
        AddChild(picker);
        picker.Canceled += picker.QueueFree;
        picker.FileSelected += path =>
        {
            picker.QueueFree();
            if (KiwiFootageDepthMap.LoadAsset(path) is { } asset) OpenDepthEditor(path, asset);
            else _status.Text = "Choose a valid Kiwi depth map.";
        };
        picker.PopupCentered(new Vector2I(650, 430));
    }

    private void OpenDepthEditor(string path, KiwiFootageDepthMap asset)
    {
        var project = document;
        string originalPath = asset.OriginalDepthPath.Length == 0 ? path : asset.OriginalDepthPath;
        var original = originalPath == path ? asset : KiwiFootageDepthMap.LoadAsset(originalPath);
        if (original?.Samples is not { } source)
        {
            _status.Text = "Restore the original depth resource before editing this copy.";
            return;
        }
        var recipe = Edits.Recipe.Read(asset.Corrections);
        var strokes = new List<Edits.Stroke>(recipe.Strokes);
        var plane = recipe.Plane;
        var anchors = new List<Vector2>(3);
        var lens = original.Lens;
        var redo = new Stack<Edits.Stroke>();
        var dialog = new AcceptDialog { Title = "Edit Depth Map", OkButtonText = "Close" };
        var panel = new VBoxContainer { CustomMinimumSize = new Vector2(640, 510) };
        var fields = new HBoxContainer();
        dialog.AddChild(panel);
        var view = new TextureRect
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            SizeFlagsVertical = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, 300)
        };
        var status = new Label();
        var display = new OptionButton();
        foreach (string label in new[] { "Edited depth", "Original depth", "Provenance", "Confidence", "Depth edges" }) display.AddItem(label);
        display.SetItemDisabled(3, !original.HasConfidence);
        panel.AddChild(fields);
        var gain = Number(fields, "Scale", recipe.Scale, .001, 1000, .01);
        var offset = Number(fields, "Offset", recipe.Offset, -10000, 10000, .01);
        var repair = new HBoxContainer();
        panel.AddChild(repair);
        var smooth = Number(repair, "Smooth radius", recipe.SmoothRadius, 0, 8, 1);
        var holes = Number(repair, "Fill holes", recipe.HoleRadius, 0, 12, 1);
        var gap = Number(repair, "Edge limit", recipe.EdgeGap, .001, 1000, .01);
        var toolbar = new HBoxContainer();
        panel.AddChild(toolbar);
        toolbar.AddChild(display);
        var brush = new OptionButton();
        foreach (string label in new[] { "Inspect", "Erase depth", "Restore validity", "Place reference plane" }) brush.AddItem(label);
        toolbar.AddChild(brush);
        var radius = Number(toolbar, "Brush", 18, 1, 100, 1);
        var undo = new Button { Text = "Undo Stroke" };
        var redoButton = new Button { Text = "Redo Stroke" };
        var save = new Button { Text = "Save Copy…" };
        toolbar.AddChild(undo);
        toolbar.AddChild(redoButton);
        toolbar.AddChild(save);
        var planeTools = new HBoxContainer();
        var holesOnly = new CheckButton { Text = "Plane fills missing depth only", ButtonPressed = recipe.PlaneHolesOnly };
        var clearPlane = new Button { Text = "Clear Plane" };
        panel.AddChild(planeTools);
        planeTools.AddChild(holesOnly);
        planeTools.AddChild(clearPlane);
        panel.AddChild(view);
        panel.AddChild(status);
        var size = source.GetSize();
        float ratio = Math.Min(1, 448f / Math.Max(size.X, size.Y));
        var previewSize = new Vector2I(Math.Max(1, Mathf.RoundToInt(size.X * ratio)), Math.Max(1, Mathf.RoundToInt(size.Y * ratio)));
        var preview = ReadRaster(source, previewSize, original.HasConfidence);
        var pendingPoints = new List<Vector2>();
        bool drawing = false, saving = false;
        var cancellation = new CancellationTokenSource();
        var refreshTimer = new Godot.Timer { OneShot = true, WaitTime = .12 };
        panel.AddChild(refreshTimer);
        refreshTimer.Timeout += Refresh;
        foreach (var number in new[] { gain, offset, smooth, holes, gap }) number.ValueChanged += _ => refreshTimer.Start();
        display.ItemSelected += _ => Refresh();
        holesOnly.Toggled += _ => Refresh();
        clearPlane.Pressed += () => { anchors.Clear(); plane = null; Refresh(); };
        brush.ItemSelected += index =>
        {
            anchors.Clear();
            view.QueueRedraw();
            if (index == 3) status.Text = "Click three source points on the same surface to define the plane.";
        };
        undo.Pressed += () =>
        {
            if (strokes.Count == 0) return;
            redo.Push(strokes[^1]);
            strokes.RemoveAt(strokes.Count - 1);
            Refresh();
        };
        redoButton.Pressed += () => { if (redo.TryPop(out var stroke)) { strokes.Add(stroke); Refresh(); } };
        save.Pressed += Save;
        view.GuiInput += Paint;
        view.MouseExited += FinishStroke;
        view.Draw += () =>
        {
            var rect = ImageBounds();
            Vector2 ToCanvas(Vector2 uv) => rect.Position + uv * rect.Size;
            if (plane is { } active)
                view.DrawPolyline([ToCanvas(active.A), ToCanvas(active.B), ToCanvas(active.C), ToCanvas(active.A)],
                    new Color("ffbd72"), 2, true);
            foreach (var point in anchors) view.DrawCircle(ToCanvas(point), 4, new Color("ffbd72"));
        };
        dialog.Confirmed += dialog.QueueFree;
        dialog.Canceled += dialog.QueueFree;
        dialog.TreeExiting += () =>
        {
            cancellation.Cancel();
            var texture = view.Texture;
            view.Texture = null;
            texture?.Dispose();
            if (!saving) cancellation.Dispose();
        };
        AddChild(dialog);
        dialog.PopupCentered();
        Refresh();

        SpinBox Number(Control parent, string label, double value, double min, double max, double step)
        {
            var field = new SpinBox { MinValue = min, MaxValue = max, Step = step, Value = value };
            parent.AddChild(new Label { Text = label });
            parent.AddChild(field);
            return field;
        }

        Edits.Stroke PendingStroke() => new(pendingPoints.ToArray(),
            Math.Clamp((float)radius.Value / Math.Max(previewSize.X, previewSize.Y), .001f, .25f), brush.Selected == 2);

        Edits.Recipe Current()
        {
            var recipeStrokes = strokes.ToArray();
            if (drawing && pendingPoints.Count > 0)
            {
                Array.Resize(ref recipeStrokes, recipeStrokes.Length + 1);
                recipeStrokes[^1] = PendingStroke();
            }
            return new Edits.Recipe((float)gain.Value, (float)offset.Value, (int)smooth.Value,
                (int)holes.Value, (float)gap.Value, recipeStrokes, plane, holesOnly.ButtonPressed);
        }

        void Refresh()
        {
            if (saving) return;
            var edited = Edits.Evaluate(preview, display.Selected == 1 ? new Edits.Recipe(1, 0, 0, 0, 1, []) : Current(),
                ratio, CancellationToken.None, lens);
            using var rendered = DepthPreview(edited, display.Selected, (float)gap.Value);
            var old = view.Texture;
            view.Texture = ImageTexture.CreateFromImage(rendered);
            old?.Dispose();
            undo.Disabled = strokes.Count == 0;
            redoButton.Disabled = redo.Count == 0;
            clearPlane.Disabled = plane == null && anchors.Count == 0;
            view.QueueRedraw();
            string units = asset.DepthUnits switch { 1 => "meters", 2 => "relative scale", 3 => "approximate", _ => "units unspecified" };
            status.Text = display.Selected == 2 ? "Black · Invalid   Cyan · Source   Gold · Filled   Purple · Adjusted   Orange · Plane"
                : $"{edited.Coverage:P0} valid depth · {asset.SourceMethod} · {units}";
        }

        Rect2 ImageBounds()
        {
            float scale = Math.Min(view.Size.X / previewSize.X, view.Size.Y / previewSize.Y);
            var extent = (Vector2)previewSize * scale;
            return new Rect2((view.Size - extent) * .5f, extent);
        }

        void Paint(InputEvent input)
        {
            if (brush.Selected == 0 || saving) return;
            var rect = ImageBounds();
            var extent = rect.Size;
            if (extent.X <= 0 || extent.Y <= 0) return;
            if (brush.Selected == 3)
            {
                if (input is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true } anchor && rect.HasPoint(anchor.Position))
                {
                    PlacePlaneAnchor((anchor.Position - rect.Position) / extent);
                    view.AcceptEvent();
                }
                return;
            }
            if (input is InputEventMouseButton { ButtonIndex: MouseButton.Left } click)
            {
                if (!click.Pressed) { FinishStroke(); return; }
                if (!rect.HasPoint(click.Position) || strokes.Count >= 256) return;
                pendingPoints.Clear();
                drawing = true;
                pendingPoints.Add((click.Position - rect.Position) / extent);
                if (display.Selected == 1) display.Select(0);
                Refresh();
                view.AcceptEvent();
            }
            else if (drawing && pendingPoints.Count < 4096 && input is InputEventMouseMotion motion)
            {
                pendingPoints.Add(((motion.Position - rect.Position) / extent).Clamp(Vector2.Zero, Vector2.One));
                if (refreshTimer.IsStopped()) refreshTimer.Start();
                view.AcceptEvent();
            }
        }

        void PlacePlaneAnchor(Vector2 point)
        {
            (Vector2 Pixel, Vector3 Position)? Sample(Vector2 uv)
            {
                int x = Math.Clamp((int)(uv.X * size.X), 0, size.X - 1);
                int y = Math.Clamp((int)(uv.Y * size.Y), 0, size.Y - 1);
                var pixel = new Vector2((x + .5f) / size.X, (y + .5f) / size.Y);
                var sample = source.GetPixel(x, y);
                float z = sample.R;
                if (original.HasConfidence && (!float.IsFinite(sample.G) || sample.G <= 0)) return null;
                var ray = FootageCameraCalibration.WorldRay(lens, Transform3D.Identity, pixel);
                if (!float.IsFinite(z) || z <= 0 || !ray.IsFinite() || ray.Z >= -1e-6f) return null;
                return (pixel, ray * (-z / ray.Z));
            }
            if (Sample(point) is not { } measured)
            {
                status.Text = "Choose a point with valid source depth.";
                return;
            }
            anchors.Add(measured.Pixel);
            clearPlane.Disabled = false;
            view.QueueRedraw();
            if (anchors.Count < 3)
            {
                status.Text = $"Reference plane · {anchors.Count}/3 anchors";
                return;
            }
            var a = Sample(anchors[0])!.Value.Position;
            var b = Sample(anchors[1])!.Value.Position;
            var normal = (b - a).Cross(measured.Position - a).Normalized();
            var fitted = new Edits.ReferencePlane(anchors[0], anchors[1], anchors[2], normal, normal.Dot(a));
            anchors.Clear();
            if (fitted.Valid && Math.Abs(fitted.Distance) > 1e-6f)
            {
                plane = fitted;
                if (display.Selected == 1) display.Select(0);
                Refresh();
            }
            else status.Text = "Use three points that form a wider triangle.";
        }

        void FinishStroke()
        {
            if (!drawing) return;
            drawing = false;
            strokes.Add(PendingStroke());
            redo.Clear();
            Refresh();
        }

        async void Save()
        {
            if (saving) return;
            if ((long)size.X * size.Y > Edits.MaxEditPixels)
            {
                status.Text = "This map exceeds the full-resolution editing budget. Use a depth raster of 8.5 million pixels or less.";
                return;
            }
            FinishStroke();
            var settings = Current();
            saving = true;
            save.Disabled = true;
            try
            {
                var answer = await GodotRequest.Resolve(dialog, ActorProjectResourceSaveDialog.pick(dialog, "Save Edited Depth Map",
                    path.GetFile().GetBaseName() + " Edited", "res", false, new[] { "res", "tres" }, asset));
                if (cancellation.IsCancellationRequested || answer.VariantType != Variant.Type.Dictionary) return;
                using var choice = answer.AsGodotDictionary();
                string destination = choice.GetValueOrDefault("path", "").AsString();
                if (choice.GetValueOrDefault("cancelled", true).AsBool() || destination.Length == 0) return;
                if (Godot.FileAccess.FileExists(destination) || ResourceLoader.Exists(destination))
                {
                    status.Text = "Choose a new file name for the edited copy.";
                    return;
                }
                status.Text = "Applying corrections at full resolution…";
                var full = ReadRaster(source, size, original.HasConfidence);
                var result = await Task.Run(() => Edits.Evaluate(full, settings, 1, cancellation.Token, lens), cancellation.Token);
                if (cancellation.IsCancellationRequested || dialog.IsQueuedForDeletion()) return;
                if (Godot.FileAccess.FileExists(destination) || ResourceLoader.Exists(destination))
                {
                    status.Text = "The destination now exists. Choose a new file name.";
                    return;
                }
                using var copy = (KiwiFootageDepthMap)asset.Duplicate(false);
                using var pixels = Image.CreateFromData(size.X, size.Y, false, result.HasConfidence ? Image.Format.Rgbf : Image.Format.Rf, result.Samples);
                using var provenance = Image.CreateFromData(size.X, size.Y, false, Image.Format.L8, result.Provenance);
                using var corrections = settings.Save();
                copy.Samples = pixels;
                copy.Provenance = provenance;
                copy.Corrections = corrections;
                copy.OriginalDepthPath = originalPath;
                copy.ValidFraction = result.Coverage;
                copy.HasConfidence = result.HasConfidence;
                string id = project.ReconstructionAssetId(destination);
                project.AssignEditedDepthIdentity(copy, asset, id);
                var error = ResourceSaver.Save(copy, destination, ResourceSaver.SaverFlags.Compress);
                status.Text = error == Error.Ok ? "Saved " + destination.GetFile() : $"Could not save ({error}).";
                if (error == Error.Ok)
                {
                    FileOperationsNative.UpdateDepthThumbnail(destination, copy);
                    if (document == project && IsInsideTree())
                    {
                        var before = project.Snapshot();
                        project.RecordEditedDepthAsset(id, destination, path, copy);
                        Commit(before, true);
                    }
                    LocalProjectFilesystem.update_root_folder();
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                if (!cancellation.IsCancellationRequested && !dialog.IsQueuedForDeletion()) status.Text = error.Message;
            }
            finally
            {
                saving = false;
                if (cancellation.IsCancellationRequested) cancellation.Dispose();
                else save.Disabled = false;
            }
        }
    }

    private static Edits.Raster ReadRaster(Image source, Vector2I size, bool confidence)
    {
        var format = confidence ? Image.Format.Rgbf : Image.Format.Rf;
        if (source.GetSize() != size)
        {
            int stride = confidence ? 3 : 1;
            int width = source.GetWidth(), height = source.GetHeight();
            var data = new byte[checked(size.X * size.Y * stride * sizeof(float))];
            var samples = MemoryMarshal.Cast<byte, float>(data);
            for (int y = 0; y < size.Y; y++)
            for (int x = 0; x < size.X; x++)
            {
                var pixel = source.GetPixel((int)((x + .5) * width / size.X), (int)((y + .5) * height / size.Y));
                int at = (y * size.X + x) * stride;
                samples[at] = pixel.R;
                if (!confidence) continue;
                samples[at + 1] = pixel.G;
                samples[at + 2] = pixel.B;
            }
            return new Edits.Raster(size, data, confidence);
        }
        if (source.GetSize() == size && source.GetFormat() == format && !source.HasMipmaps())
            return new Edits.Raster(size, source.GetData(), confidence);
        using var image = (Image)source.Duplicate();
        if (image.HasMipmaps()) image.ClearMipmaps();
        image.Convert(format);
        return new Edits.Raster(size, image.GetData(), confidence);
    }

    private static Image DepthPreview(Edits.Result raster, int mode, float edgeGap)
    {
        var depths = MemoryMarshal.Cast<byte, float>(raster.Samples);
        int stride = raster.HasConfidence ? 3 : 1;
        float near = float.PositiveInfinity, far = 0;
        for (int i = 0; i < raster.Provenance.Length; i++)
            if (raster.Provenance[i] != Edits.Invalid)
            {
                near = Math.Min(near, depths[i * stride]);
                far = Math.Max(far, depths[i * stride]);
            }
        var colors = new byte[raster.Provenance.Length * 3];
        for (int i = 0; i < raster.Provenance.Length; i++)
        {
            byte origin = raster.Provenance[i];
            if (origin == Edits.Invalid) continue;
            if (mode == 4)
            {
                int width = raster.Size.X, x = i % width, y = i / width;
                float z = depths[i * stride];
                var neighbors = new Vector2I(x, y);
                if (IsDepthEdge(depths, raster.Provenance, raster.Size, stride, neighbors, z, edgeGap))
                {
                    colors[i * 3] = 255;
                    colors[i * 3 + 1] = 166;
                    colors[i * 3 + 2] = 89;
                }
                else
                {
                    colors[i * 3] = 28;
                    colors[i * 3 + 1] = 44;
                    colors[i * 3 + 2] = 56;
                }
                continue;
            }
            float value = mode == 3 && raster.HasConfidence ? depths[i * stride + 1] :
                1 - (depths[i * stride] - near) / Math.Max(.0001f, far - near);
            byte intensity = (byte)(32 + 223 * (float.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0));
            var (r, g, b) = mode == 2 ? origin switch
            {
                Edits.Interpolated => ((byte)255, (byte)194, (byte)79),
                Edits.Adjusted => ((byte)187, (byte)122, (byte)244),
                Edits.Authored => ((byte)255, (byte)126, (byte)62),
                _ => ((byte)82, (byte)216, (byte)217)
            } : (intensity, intensity, intensity);
            colors[i * 3] = r;
            colors[i * 3 + 1] = g;
            colors[i * 3 + 2] = b;
        }
        return Image.CreateFromData(raster.Size.X, raster.Size.Y, false, Image.Format.Rgb8, colors);
    }

    private static bool IsDepthEdge(ReadOnlySpan<float> depth, byte[] provenance, Vector2I size, int stride,
        Vector2I pixel, float z, float gap)
    {
        int i = pixel.Y * size.X + pixel.X;
        return (pixel.X > 0 && IsBoundary(depth, provenance, i - 1, stride, z, gap)) ||
            (pixel.X + 1 < size.X && IsBoundary(depth, provenance, i + 1, stride, z, gap)) ||
            (pixel.Y > 0 && IsBoundary(depth, provenance, i - size.X, stride, z, gap)) ||
            (pixel.Y + 1 < size.Y && IsBoundary(depth, provenance, i + size.X, stride, z, gap));
    }

    private static bool IsBoundary(ReadOnlySpan<float> depth, byte[] provenance, int i, int stride, float z, float gap) =>
        provenance[i] == Edits.Invalid || Math.Abs(depth[i * stride] - z) >= gap;
}
