using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Grid = FootageCheckerboardCalibration.Grid;
using Intrinsics = FootageCameraCalibration.Intrinsics;

internal sealed partial class CameraCalibrationImageSet : AcceptDialog
{
    private sealed class Entry(string path)
    {
        internal string Path { get; } = path;
        internal List<Vector2> Anchors { get; } = new(4);
        internal Vector2[] Observed = [], Projected = [];
        internal string Result = "";
    }

    private sealed record Picture(Vector2I Original, FootageLumaFrame Luma);
    private readonly Intrinsics _seed;
    private readonly List<Entry> _files = new();
    private readonly ItemList _list = new() { CustomMinimumSize = new Vector2(195, 0) };
    private readonly MotionTrackCanvas _canvas = new() { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
    private readonly Label _status = new() { AutowrapMode = TextServer.AutowrapMode.WordSmart };
    private readonly Button _import = new() { Text = "Add Images…" }, _remove = new() { Text = "Remove" },
        _reset = new() { Text = "Reset Anchors" }, _fit = new() { Text = "Fit Lens" },
        _save = new() { Text = "Save Lens Preset…", Disabled = true };
    private readonly SpinBox _columns = new() { MinValue = 3, MaxValue = 18, Value = 9, Step = 1 },
        _rows = new() { MinValue = 3, MaxValue = 18, Value = 6, Step = 1 },
        _square = new() { MinValue = .001, MaxValue = 1, Value = .03, Step = .001, Suffix = " m" },
        _contrast = new() { MinValue = 8, MaxValue = 80, Value = 16, Step = 1 };
    private readonly CancellationTokenSource _closed = new();
    private readonly SemaphoreSlim _decode = new(1, 1);
    private readonly OptionButton _projection = new();
    private Entry? _active;
    private FootageCheckerboardCalibration.Fit? _result;
    private Vector2I _original;
    private bool _fitting;
    private int _selectionVersion;

    internal static void Open(Node owner, Intrinsics lens)
    {
        if (owner.GetNodeOrNull<CameraCalibrationImageSet>("CalibrateLensImages") is { } existing && !existing.IsQueuedForDeletion())
        {
            existing.GrabFocus();
            return;
        }
        var editor = new CameraCalibrationImageSet(lens);
        owner.AddChild(editor);
        editor.PopupCentered();
    }

    private CameraCalibrationImageSet(Intrinsics lens)
    {
        _seed = lens;
        Name = "CalibrateLensImages";
        Title = "Calibrate Lens from Images";
        OkButtonText = "Close";
        var layout = new VBoxContainer { CustomMinimumSize = new Vector2(785, 470) };
        AddChild(layout);
        var toolbar = new HBoxContainer();
        layout.AddChild(toolbar);
        foreach (var button in new[] { _import, _remove, _reset, _fit, _save }) toolbar.AddChild(button);
        var controls = new HBoxContainer();
        layout.AddChild(controls);
        AddSetting("Corners across", _columns);
        AddSetting("Corners down", _rows);
        AddSetting("Square size", _square);
        AddSetting("Contrast", _contrast);
        _projection.AddItem("Rectilinear");
        _projection.AddItem("Fisheye");
        _projection.Select(Math.Clamp((int)lens.Model, 0, 1));
        controls.AddChild(_projection);
        _projection.ItemSelected += _ => InvalidateFit();
        var content = new HBoxContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        layout.AddChild(content);
        content.AddChild(_list);
        content.AddChild(_canvas);
        layout.AddChild(_status);
        _status.Text = "Add five or more checkerboard images from the same lens at different angles.";
        _canvas.PlacePoint = PlaceAnchor;
        _list.ItemSelected += row => Select((int)row);
        _import.Pressed += Import;
        _remove.Pressed += Remove;
        _reset.Pressed += () =>
        {
            if (_active == null) return;
            _active.Anchors.Clear();
            InvalidateFit();
            RefreshMarkers();
        };
        _fit.Pressed += () => _ = FitLens();
        _save.Pressed += () => _ = SavePreset();
        Confirmed += QueueFree;
        Canceled += QueueFree;
        TreeExiting += () =>
        {
            _closed.Cancel();
            _canvas.Frame?.Dispose();
            _canvas.Frame = null;
        };
        RefreshButtons();

        void AddSetting(string title, SpinBox field)
        {
            controls.AddChild(new Label { Text = title });
            controls.AddChild(field);
            field.ValueChanged += _ => InvalidateFit();
        }
    }

    private void Import()
    {
        var dialog = new FileDialog
        {
            Title = "Choose Checkerboard Images", Access = FileDialog.AccessEnum.Filesystem,
            FileMode = FileDialog.FileModeEnum.OpenFiles
        };
        dialog.AddFilter("*.png, *.jpg, *.jpeg, *.webp, *.bmp", "Calibration images");
        AddChild(dialog);
        dialog.Canceled += dialog.QueueFree;
        dialog.FilesSelected += paths =>
        {
            dialog.QueueFree();
            foreach (string path in paths)
            {
                if (_files.Count >= 16) break;
                if (_files.Any(entry => string.Equals(entry.Path, path, OperatingSystem.IsWindows()
                    ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))) continue;
                _files.Add(new Entry(path));
            }
            InvalidateFit();
            if (_files.Count > 0) Select(Math.Max(0, _files.IndexOf(_active!)));
        };
        dialog.PopupCentered(new Vector2I(700, 490));
    }

    private void Remove()
    {
        if (_active == null) return;
        int index = _files.IndexOf(_active);
        if (index >= 0) _files.RemoveAt(index);
        InvalidateFit();
        Select(Math.Min(index, _files.Count - 1));
    }

    private async void Select(int index)
    {
        if (_fitting) return;
        int serial = ++_selectionVersion;
        var entry = index >= 0 && index < _files.Count ? _files[index] : null;
        _active = entry;
        var previous = _canvas.Frame;
        _canvas.Frame = null;
        previous?.Dispose();
        RefreshRows();
        RefreshMarkers();
        RefreshButtons();
        if (entry == null) return;
        _status.Text = "Opening " + entry.Path.GetFile() + "…";
        try
        {
            var picture = await ReadOne(entry.Path, _closed.Token);
            if (serial != _selectionVersion || _closed.IsCancellationRequested || !IsInsideTree()) return;
            if (picture == null) { _status.Text = "The image could not be read."; return; }
            using var image = Image.CreateFromData(picture.Luma.Width, picture.Luma.Height, false, Image.Format.L8, picture.Luma.Pixels);
            _canvas.Frame = ImageTexture.CreateFromImage(image);
            RefreshMarkers();
        }
        catch (OperationCanceledException) { }
        catch (Exception problem) when (problem is ArgumentException or System.IO.IOException or InvalidOperationException)
        {
            if (serial == _selectionVersion && !_closed.IsCancellationRequested) _status.Text = "The image could not be read.";
        }
    }

    private async Task<Picture?> ReadOne(string path, CancellationToken token)
    {
        await _decode.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                using var image = Image.LoadFromFile(path);
                if (image == null || image.IsEmpty()) return null;
                var original = image.GetSize();
                float scale = Math.Min(1, 720f / Math.Max(original.X, original.Y));
                var size = new Vector2I(Math.Max(11, Mathf.RoundToInt(original.X * scale)), Math.Max(11, Mathf.RoundToInt(original.Y * scale)));
                if (size != original) image.Resize(size.X, size.Y, Image.Interpolation.Lanczos);
                image.Convert(Image.Format.L8);
                return new Picture(original, new FootageLumaFrame(size.X, size.Y, image.GetData()));
            }, token).ConfigureAwait(false);
        }
        finally { _decode.Release(); }
    }

    private void PlaceAnchor(Vector2 point)
    {
        if (_fitting || _canvas.Frame == null || _active is not { Anchors.Count: < 4 } entry) return;
        entry.Anchors.Add(point);
        InvalidateFit();
        RefreshMarkers();
    }

    private void RefreshMarkers()
    {
        _canvas.Markers = _active is { } frame
            ? frame.Anchors.Select(point => (point, true, false)).Concat(frame.Observed.Select(point => (point, false, false))).ToArray()
            : [];
        _canvas.Reconstructed = _active is { } selected
            ? selected.Observed.Zip(selected.Projected, (observed, projected) => new MotionTrackCanvas.Reprojection(projected, observed)).ToArray()
            : [];
        _canvas.QueueRedraw();
        if (_active == null) { _status.Text = "Choose checkerboard images to get started."; return; }
        string[] next = ["top left", "top right", "bottom right", "bottom left"];
        _status.Text = _active.Anchors.Count < 4
            ? $"Click the {next[_active.Anchors.Count]} outermost inner intersection."
            : _active.Result.Length > 0 ? _active.Result : "Anchors ready. Add more views or fit the lens.";
    }

    private void RefreshRows()
    {
        _list.Clear();
        foreach (var entry in _files)
        {
            int row = _list.AddItem(entry.Path.GetFile() + $" · {entry.Anchors.Count}/4");
            _list.SetItemTooltip(row, entry.Result.Length > 0 ? entry.Result : entry.Path);
            if (entry == _active) _list.Select(row);
        }
    }

    private void RefreshButtons()
    {
        _import.Disabled = _fitting;
        _remove.Disabled = _reset.Disabled = _fitting || _active == null;
        _fit.Disabled = _fitting || _files.Count(entry => entry.Anchors.Count == 4) < 5;
        _save.Disabled = _fitting || !_result.HasValue;
        _columns.Editable = _rows.Editable = _square.Editable = _contrast.Editable = !_fitting;
        _projection.Disabled = _fitting;
        _list.MouseFilter = _fitting ? Control.MouseFilterEnum.Ignore : Control.MouseFilterEnum.Stop;
    }

    private void InvalidateFit()
    {
        _result = null;
        foreach (var entry in _files)
        {
            entry.Observed = entry.Projected = [];
            entry.Result = "";
        }
        RefreshRows();
        RefreshButtons();
        RefreshMarkers();
    }

    private async Task FitLens()
    {
        if (_fitting) return;
        var candidates = _files.Where(entry => entry.Anchors.Count == 4).ToArray();
        if (candidates.Length < 5) return;
        var grid = new Grid((int)_columns.Value, (int)_rows.Value, (float)_square.Value, (float)_contrast.Value);
        InvalidateFit();
        _fitting = true;
        RefreshButtons();
        var observations = new List<FootageCheckerboardCalibration.View>();
        Vector2I raster = default;
        _original = default;
        var projection = (FootageCameraCalibration.ProjectionModel)_projection.Selected;
        var seed = _seed.Model == projection ? _seed : _seed with
        {
            Model = projection, VerticalFov = projection == FootageCameraCalibration.ProjectionModel.Fisheye ? 110 : 50,
            K1 = 0, K2 = 0, P1 = 0, P2 = 0
        };
        var lens = seed;
        try
        {
            for (int i = 0; i < candidates.Length; i++)
            {
                var entry = candidates[i];
                double id = i;
                _status.Text = $"Analyzing {i + 1}/{candidates.Length} · {entry.Path.GetFile()}";
                var picture = await ReadOne(entry.Path, _closed.Token);
                if (_closed.IsCancellationRequested || !IsInsideTree()) return;
                if (picture == null) { entry.Result = "Unreadable image"; continue; }
                if (_original == Vector2I.Zero)
                {
                    _original = picture.Original;
                    raster = new Vector2I(picture.Luma.Width, picture.Luma.Height);
                    lens = seed with { Aspect = (double)_original.X / _original.Y };
                }
                if (picture.Original != _original) { entry.Result = "Different image dimensions"; continue; }
                var anchors = entry.Anchors.ToArray();
                var detected = await Task.Run(() =>
                    FootageCheckerboardCalibration.Detect(picture.Luma, id, grid, anchors, lens, _closed.Token), _closed.Token);
                if (_closed.IsCancellationRequested || !IsInsideTree()) return;
                if (detected == null) { entry.Result = "Too few grid corners detected"; continue; }
                entry.Observed = detected.Pixels;
                observations.Add(detected);
            }
            var fit = await Task.Run(() => FootageCheckerboardCalibration.Estimate(lens, grid, observations, raster, _closed.Token), _closed.Token);
            if (_closed.IsCancellationRequested || !IsInsideTree()) return;
            _result = fit;
            foreach (var view in observations)
            {
                var entry = candidates[(int)view.Time];
                if (fit is not { } solved || !solved.Frames.TryGetValue(view.Time, out var camera))
                {
                    entry.Result = "Detected corners, no accepted fit";
                    continue;
                }
                var inverse = camera.Camera.AffineInverse();
                entry.Projected = Array.ConvertAll(view.Board, point =>
                    FootageCameraCalibration.ProjectCameraSpace(solved.Lens, inverse * new Vector3(point.X, point.Y, 0)));
                entry.Result = $"Accepted · {FootageCheckerboardCalibration.FrameError(solved.Lens, camera.Camera, view, raster):F2} px";
            }
            RefreshRows();
            RefreshMarkers();
            _status.Text = fit is { } result
                ? $"{result.Frames.Count}/{candidates.Length} accepted · {result.MeanError:F2} px at {raster.X} × {raster.Y} · {result.Lens.VerticalFov:F2}° vertical FOV"
                : $"No reliable fit. Detected {observations.Count}/{candidates.Length} views. Use sharp images at several angles.";
        }
        catch (OperationCanceledException) { }
        catch (Exception problem) when (problem is ArgumentException or System.IO.IOException or InvalidOperationException)
        {
            if (!_closed.IsCancellationRequested && IsInsideTree()) _status.Text = "Could not finish lens calibration.";
        }
        finally
        {
            _fitting = false;
            if (!_closed.IsCancellationRequested && IsInsideTree()) RefreshButtons();
        }
    }

    private async Task SavePreset()
    {
        if (_result is not { } result) return;
        var lens = result.Lens;
        using var preset = new KiwiCameraCalibrationPreset
        {
            ResourceName = "Checkerboard Calibration", FrameSize = _original, FramePixelAspect = 1, VerticalFov = lens.VerticalFov,
            LensAspect = lens.Aspect, Principal = lens.Principal, Radial = new Vector2((float)lens.K1, (float)lens.K2),
            Tangential = new Vector2((float)lens.P1, (float)lens.P2), ProjectionModel = (int)lens.Model
        };
        var choice = await GodotRequest.Resolve(this, ActorProjectResourceSaveDialog.pick(this, "Save Lens Preset",
            "Checkerboard Calibration", "tres", false, new[] { "tres", "res" }, preset));
        if (_closed.IsCancellationRequested || choice.VariantType != Variant.Type.Dictionary) return;
        using var options = choice.AsGodotDictionary();
        string path = options.GetValueOrDefault("path", "").AsString();
        if (path.Length == 0 || options.GetValueOrDefault("cancelled", true).AsBool()) return;
        var error = ResourceSaver.Save(preset, path);
        _status.Text = error == Error.Ok ? "Lens preset saved." : $"Could not save lens preset ({error}).";
        if (error == Error.Ok) LocalProjectFilesystem.update_root_folder();
    }
}
