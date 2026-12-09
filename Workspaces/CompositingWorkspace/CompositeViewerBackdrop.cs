using Godot;
using System;
using Backdrop = CompositePreviewNavigation.Backdrop;

public partial class CompositingWorkspace
{
    private ImageTexture? _referenceImage;
    private (string File, ulong Modified, long Length) _referenceImageStamp;
    private bool _backdropWaiting;
    private double _backdropRetry;
    private ulong _backdropRetryUntil;
    private (string Path, double Time) _backdropRequest;

    private void ChooseViewerBackdrop(Backdrop mode)
    {
        var active = document;
        if (mode == Backdrop.Custom)
        {
            var popup = new ConfirmationDialog { Title = "Preview background", OkButtonText = "Apply color" };
            AddChild(popup);
            var color = new ColorPicker { Color = _navigation.BackdropColor, EditAlpha = false };
            popup.AddChild(color);
            popup.Confirmed += () =>
            {
                if (document == active)
                {
                    _navigation.SetBackdrop(mode, color: color.Color);
                    RefreshViewerBackdrop();
                }
                popup.QueueFree();
            };
            popup.CloseRequested += popup.QueueFree;
            popup.Canceled += popup.QueueFree;
            popup.PopupCentered();
            return;
        }
        var picker = new FileDialog
        {
            Title = mode == Backdrop.Video ? "Preview against a video" : "Preview against an image",
            Access = FileDialog.AccessEnum.Filesystem, FileMode = FileDialog.FileModeEnum.OpenFile
        };
        AddChild(picker);
        picker.AddFilter(mode == Backdrop.Video ? "*.mp4, *.mov, *.webm, *.mkv, *.avi, *.m4v"
            : "*.png, *.jpg, *.jpeg, *.webp, *.bmp, *.tga", mode == Backdrop.Video ? "Videos" : "Images");
        picker.Canceled += picker.QueueFree;
        picker.FileSelected += path =>
        {
            if (document == active)
            {
                _navigation.SetBackdrop(mode, ProjectSettings.LocalizePath(path));
                RefreshViewerBackdrop();
            }
            picker.QueueFree();
        };
        picker.PopupCentered(new Vector2I(680, 420));
    }

    private void RefreshViewerBackdrop()
    {
        if (_navigation == null) return;
        _backdropWaiting = false;
        string path = CompositeSourceAssets.Resolve(_navigation.BackdropPath, ProjectAssetReference.Root());
        if (_navigation.BackdropMode == Backdrop.Image)
        {
            var (modified, length) = CompositingEvaluator.TrackingFileStamp(path);
            var stamp = (path, modified, length);
            if (_referenceImageStamp != stamp)
            {
                _referenceImageStamp = stamp;
                _navigation.SetBackdropTexture(null);
                _referenceImage?.Dispose();
                using var frame = length > 0 ? Image.LoadFromFile(ProjectSettings.GlobalizePath(path)) : null;
                if (frame is { } image && !image.IsEmpty())
                {
                    var extent = CompositeFootageGeometry.Fit(image.GetSize(), 1_048_576);
                    if (extent != image.GetSize()) image.Resize(extent.X, extent.Y, Image.Interpolation.Bilinear);
                    _referenceImage = ImageTexture.CreateFromImage(image);
                }
                else _referenceImage = null;
            }
            _navigation.SetBackdropTexture(_referenceImage);
            return;
        }
        if (_referenceImage != null)
        {
            _referenceImage.Dispose();
            _referenceImage = null;
            _referenceImageStamp = default;
        }
        if (_navigation.BackdropMode != Backdrop.Video || path.Length == 0 || !Godot.FileAccess.FileExists(path)) return;
        var requested = (path, Math.Max(0, preview_time));
        if (_backdropRequest != requested)
        {
            _backdropRequest = requested;
            _backdropRetryUntil = Time.GetTicksMsec() + 8000;
        }
        var frameTexture = ActorVideo.frame(path, requested.Item2, true);
        if (frameTexture != null) _navigation.SetBackdropTexture(frameTexture);
        else _backdropWaiting = Time.GetTicksMsec() <= _backdropRetryUntil;
    }

    private void RetryViewerBackdrop(double delta)
    {
        if (!_backdropWaiting || !IsVisibleInTree()) return;
        _backdropRetry += delta;
        if (_backdropRetry < .2) return;
        _backdropRetry = 0;
        RefreshViewerBackdrop();
    }
}
