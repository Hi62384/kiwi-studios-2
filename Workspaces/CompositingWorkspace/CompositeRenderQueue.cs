using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

public partial class CompositingWorkspace
{
    private enum QueueStatus { Waiting, Rendering, Complete, Failed, Cancelled }

    private sealed class QueuedRender(string liveDocumentId, string sourcePath, string title, string destination,
        string format, CompositeWorkspaceExporter.RenderRange range)
    {
        internal string LiveDocumentId { get; set; } = liveDocumentId;
        internal string SourcePath { get; set; } = sourcePath;
        internal string Title { get; } = title;
        internal string Destination { get; } = destination;
        internal string Format { get; } = format;
        internal CompositeWorkspaceExporter.RenderRange Range { get; } = range;
        internal QueueStatus Status { get; set; }
        internal string Detail { get; set; } = "";
    }

    private readonly List<QueuedRender> _renderJobs = new();
    private QueuedRender? _activeRenderJob;
    private bool _runningRenderQueue;
    private bool _cancelRenderJob;
    private AcceptDialog? _renderQueueDialog;
    private ItemList? _renderQueueList;
    private Label? _renderQueueDetails;
    private Button? _startQueue, _cancelQueue, _removeJob, _retryJob, _editJob;

    private void ConnectRenderQueue()
    {
        media_exporter.progress += message =>
        {
            if (_activeRenderJob is { } active) active.Detail = message;
            RefreshQueueButtons();
        };
        media_exporter.completed += success =>
        {
            if (_sourceCaptureInvalidated) InvalidateSourceRender(rebuild: true);
            if (_activeRenderJob is { } active)
            {
                active.Status = success ? QueueStatus.Complete : _cancelRenderJob ? QueueStatus.Cancelled : QueueStatus.Failed;
                _activeRenderJob = null;
                _cancelRenderJob = false;
                RefreshQueueList(active);
            }
            RefreshQueueButtons();
            if (_runningRenderQueue) Callable.From(StartNextRenderJob).CallDeferred();
        };
    }

    public void _show_render_queue()
    {
        if (_renderQueueDialog == null) CreateRenderQueueDialog();
        RefreshQueueList();
        _renderQueueDialog!.PopupCentered(new Vector2I(760, 440));
    }

    private void CreateRenderQueueDialog()
    {
        var dialog = new AcceptDialog { Title = "Render Queue", OkButtonText = "Close" };
        _renderQueueDialog = dialog;
        AddChild(dialog);
        var content = new VBoxContainer { CustomMinimumSize = new Vector2(520, 280) };
        dialog.AddChild(content);
        var toolbar = new HBoxContainer();
        content.AddChild(toolbar);
        ActionButton(toolbar, "Add Current", () => OpenRenderJobEditor(document, ""));
        ActionButton(toolbar, "Add Saved…", PickSavedRenderSource);
        _editJob = ActionButton(toolbar, "Edit…", EditRenderJob);
        _removeJob = ActionButton(toolbar, "Remove", () =>
        {
            if (SelectedQueueJob() is { } selected && selected != _activeRenderJob) _renderJobs.Remove(selected);
            RefreshQueueList();
        });
        _retryJob = ActionButton(toolbar, "Retry", () =>
        {
            if (SelectedQueueJob() is not { Status: QueueStatus.Failed or QueueStatus.Cancelled } selected) return;
            selected.Status = QueueStatus.Waiting;
            selected.Detail = "";
            RefreshQueueList(selected);
        });
        _startQueue = ActionButton(toolbar, "Start", () =>
        {
            if (media_exporter.busy || _runningRenderQueue) return;
            _runningRenderQueue = true;
            StartNextRenderJob();
        });
        _cancelQueue = ActionButton(toolbar, "Cancel queue", CancelRenderQueue);
        var jobs = new ItemList { SizeFlagsVertical = SizeFlags.ExpandFill };
        content.AddChild(jobs);
        _renderQueueList = jobs;
        jobs.ItemSelected += _ => RefreshQueueButtons();
        var detail = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        content.AddChild(detail);
        _renderQueueDetails = detail;
    }

    private static Button ActionButton(Node parent, string caption, Action pressed)
    {
        var button = new Button { Text = caption };
        parent.AddChild(button);
        button.Pressed += pressed;
        return button;
    }

    private QueuedRender? SelectedQueueJob()
    {
        int[]? indices = _renderQueueList?.GetSelectedItems();
        return indices is { Length: > 0 } && indices[0] < _renderJobs.Count ? _renderJobs[indices[0]] : null;
    }

    private void RefreshQueueList(QueuedRender? preferred = null)
    {
        if (_renderQueueList is not { } list) return;
        int selected = preferred == null ? list.GetSelectedItems().FirstOrDefault() : _renderJobs.IndexOf(preferred);
        list.Clear();
        foreach (var job in _renderJobs)
        {
            var range = job.Range;
            list.AddItem($"{job.Status}   {job.Title}   ·   {job.Format.ToUpperInvariant()}   ·   {range.Start:0.###}–{range.End:0.###} s");
            list.SetItemTooltip(list.ItemCount - 1, job.Destination);
        }
        if (list.ItemCount > 0) list.Select(Math.Clamp(selected, 0, list.ItemCount - 1));
        RefreshQueueButtons();
    }

    private void RefreshQueueButtons()
    {
        if (_renderQueueDetails == null) return;
        var selected = SelectedQueueJob();
        _startQueue!.Disabled = _runningRenderQueue || media_exporter.busy ||
            !_renderJobs.Any(job => job.Status == QueueStatus.Waiting);
        _cancelQueue!.Disabled = !_runningRenderQueue && _activeRenderJob == null;
        _removeJob!.Disabled = selected == null || selected == _activeRenderJob;
        bool hasSource = selected != null && (selected.LiveDocumentId.Length > 0 || selected.SourcePath.Length > 0);
        _retryJob!.Disabled = !hasSource || selected is not { Status: QueueStatus.Failed or QueueStatus.Cancelled };
        _editJob!.Disabled = !hasSource || _runningRenderQueue || selected is not
            { Status: QueueStatus.Waiting or QueueStatus.Failed or QueueStatus.Cancelled };
        if (selected == null)
        {
            _renderQueueDetails.Text = "Add the current composition or choose a saved composition.";
            return;
        }
        var range = selected.Range;
        string resolution = range.MaxAxis > 0 ? $"Long edge up to {range.MaxAxis} px" : "Original resolution";
        string rate = range.FrameRate > 0 ? $"{range.FrameRate:G5} fps" : "Composition frame rate";
        string videoQuality = selected.Format == "mp4" ? " · " + QualityLabel(range.VideoQuality) : "";
        _renderQueueDetails.Text = resolution + " · " + rate + videoQuality + "\n" + selected.Destination +
            (selected.Detail.Length > 0 ? "\n" + selected.Detail : "");
    }

    private void PickSavedRenderSource()
    {
        var picker = new FileDialog
        {
            Title = "Choose a Composition", Access = FileDialog.AccessEnum.Filesystem, FileMode = FileDialog.FileModeEnum.OpenFile,
            CurrentDir = ProjectAssetReference.Root()
        };
        picker.AddFilter("*.tres, *.res", "Compositing Document");
        (_renderQueueDialog as Node ?? this).AddChild(picker);
        picker.Canceled += picker.QueueFree;
        picker.FileSelected += path =>
        {
            picker.QueueFree();
            using var file = ResourceLoader.Load(path, "", ResourceLoader.CacheMode.Ignore);
            if (file is CompositingDocument composition) OpenRenderJobEditor(composition, path);
            else if (_renderQueueDetails is { } detail) detail.Text = "Choose a saved compositing document.";
        };
        picker.PopupCenteredRatio(.7f);
    }

    private void EditRenderJob()
    {
        if (_runningRenderQueue || SelectedQueueJob() is not
            { Status: QueueStatus.Waiting or QueueStatus.Failed or QueueStatus.Cancelled } job) return;
        var live = QueueLiveDocument(job);
        using var asset = live == null && job.SourcePath.Length > 0 && ResourceLoader.Exists(job.SourcePath)
            ? ResourceLoader.Load(job.SourcePath, "", ResourceLoader.CacheMode.Ignore) : null;
        if ((live ?? asset) is CompositingDocument composition)
            OpenRenderJobEditor(composition, live == null ? job.SourcePath : "", job);
        else if (_renderQueueDetails is { } detail) detail.Text = "The source composition is missing or unreadable.";
    }

    private void OpenRenderJobEditor(Resource source, string sourcePath, QueuedRender? existing = null)
    {
        double duration = source.Get("duration").AsDouble();
        if (!double.IsFinite(duration) || duration <= 0)
        {
            if (_renderQueueDetails is { } detail) detail.Text = "The composition needs a positive duration.";
            return;
        }
        string title = Text(source, "title");
        string liveId = sourcePath.Length == 0 ? Text(source, "document_id") : "";
        string savedPath = liveId.Length == 0 ? sourcePath : existing?.SourcePath ?? path;
        var dialog = new ConfirmationDialog
        {
            Title = "Queue Render · " + title, OkButtonText = existing == null ? "Add job" : "Update job"
        };
        (_renderQueueDialog as Node ?? this).AddChild(dialog);
        var fields = new VBoxContainer { CustomMinimumSize = new Vector2(455, 0) };
        dialog.AddChild(fields);
        using var controls = new CompositeInspectorControls();
        var start = controls.number(fields, "Start (s)", existing?.Range.Start ?? 0, 0, duration, .001);
        var end = controls.number(fields, "End (s)", existing?.Range.End ?? duration, 0, duration, .001);
        var resolution = controls.number(fields, "Max size (px, 0 = original)", existing?.Range.MaxAxis ?? 0, 0, 16384, 1);
        var fps = controls.number(fields, "Frame rate (0 = source output)", existing?.Range.FrameRate ?? 0, 0, 240, .001);
        var format = new OptionButton();
        string[] types = ["mp4", "png", "exr", "matte"];
        foreach (string label in new[] { "MP4 video", "PNG sequence", "EXR sequence", "Matte PNG sequence" }) format.AddItem(label);
        format.Select(existing == null ? 0 : Math.Max(0, Array.IndexOf(types, existing.Format)));
        fields.AddChild(format);
        var qualityRow = new HBoxContainer();
        fields.AddChild(qualityRow);
        qualityRow.AddChild(new Label { Text = "Video quality", SizeFlagsHorizontal = SizeFlags.ExpandFill });
        var quality = new OptionButton();
        qualityRow.AddChild(quality);
        int[] qualities = [14, 18, 25];
        foreach (int value in qualities) quality.AddItem(QualityLabel(value));
        int qualityIndex = Array.IndexOf(qualities, existing?.Range.VideoQuality ?? 18);
        quality.Select(qualityIndex < 0 ? 1 : qualityIndex);
        qualityRow.Visible = format.Selected == 0;
        var location = new LineEdit
        {
            Text = existing?.Destination ?? "", PlaceholderText = "Destination", SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        var locationRow = new HBoxContainer();
        fields.AddChild(locationRow);
        locationRow.AddChild(location);
        var error = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        fields.AddChild(error);
        var ok = dialog.GetOkButton();
        void Validate()
        {
            bool validTime = end.Value > start.Value;
            bool validPath = !string.IsNullOrWhiteSpace(location.Text);
            error.Text = !validTime ? "End must be after Start." : "";
            ok.Disabled = !validTime || !validPath;
        }
        start.ValueChanged += _ => Validate();
        end.ValueChanged += _ => Validate();
        location.TextChanged += _ => Validate();
        format.ItemSelected += index =>
        {
            location.Text = "";
            qualityRow.Visible = index == 0;
            Validate();
        };
        ActionButton(locationRow, "Browse…", () =>
        {
            bool video = format.Selected == 0;
            var pathDialog = new FileDialog
            {
                Title = "Render Destination", Access = FileDialog.AccessEnum.Filesystem,
                FileMode = video ? FileDialog.FileModeEnum.SaveFile : FileDialog.FileModeEnum.OpenDir
            };
            if (video)
            {
                pathDialog.AddFilter("*.mp4", "MP4 video");
                pathDialog.CurrentFile = FileName(title) + ".mp4";
            }
            dialog.AddChild(pathDialog);
            pathDialog.Canceled += pathDialog.QueueFree;
            void Pick(string path)
            {
                location.Text = path;
                pathDialog.QueueFree();
                Validate();
            }
            pathDialog.FileSelected += Pick;
            pathDialog.DirSelected += Pick;
            pathDialog.PopupCenteredRatio(.7f);
        });
        dialog.Canceled += dialog.QueueFree;
        dialog.Confirmed += () =>
        {
            string destination = location.Text.Trim();
            string selected = types[format.Selected];
            if (selected == "mp4" && !destination.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) destination += ".mp4";
            var job = new QueuedRender(liveId, savedPath, title, destination, selected,
                new CompositeWorkspaceExporter.RenderRange(start.Value, end.Value, fps.Value, (int)resolution.Value, qualities[quality.Selected]));
            if (existing == null) _renderJobs.Add(job);
            else
            {
                int index = _renderJobs.IndexOf(existing);
                if (existing != _activeRenderJob && index >= 0) _renderJobs[index] = job;
            }
            RefreshQueueList(job);
            dialog.QueueFree();
        };
        Validate();
        dialog.PopupCentered();
    }

    private void StartNextRenderJob()
    {
        if (!_runningRenderQueue || media_exporter.busy || !IsInsideTree()) return;
        foreach (var job in _renderJobs.Where(job => job.Status == QueueStatus.Waiting))
        {
            var live = QueueLiveDocument(job);
            using var asset = live == null && job.SourcePath.Length > 0 && ResourceLoader.Exists(job.SourcePath)
                ? ResourceLoader.Load(job.SourcePath, "", ResourceLoader.CacheMode.Ignore) : null;
            if ((live ?? asset) is not CompositingDocument composition)
            {
                job.Status = QueueStatus.Failed;
                job.Detail = "The source composition is missing or unreadable.";
                continue;
            }
            string encoder = job.Format == "mp4" ? ActorVideo.executable("ffmpeg") : "";
            if (!media_exporter.StartQueuedRender(composition, job.Destination, job.Format, encoder, job.Range)) break;
            job.Status = QueueStatus.Rendering;
            job.Detail = "Preparing render…";
            _activeRenderJob = job;
            RefreshQueueList(job);
            return;
        }
        _runningRenderQueue = false;
        RefreshQueueList();
    }

    private void CancelRenderQueue()
    {
        _runningRenderQueue = false;
        if (_activeRenderJob != null)
        {
            _cancelRenderJob = true;
            media_exporter.Cancel();
        }
        RefreshQueueButtons();
    }

    private Resource? QueueLiveDocument(QueuedRender job)
    {
        if (job.LiveDocumentId.Length == 0 || !IsInsideTree()) return null;
        if (Text(document, "document_id") == job.LiveDocumentId) return document;
        if (GetTree().GetFirstNodeInGroup("actor_scene_tabs") is not ActorSceneTabs tabs) return null;
        foreach (var entry in tabs.documents)
        {
            if (entry.GetValueOrDefault("type", "").AsString() != "compositing" ||
                entry.GetValueOrDefault("state").VariantType != Variant.Type.Dictionary) continue;
            using var state = entry["state"].AsGodotDictionary();
            if (state.GetValueOrDefault("document").As<Resource>() is CompositingDocument candidate &&
                candidate.document_id == job.LiveDocumentId) return candidate;
        }
        return null;
    }

    private void QueueSourceSaved(string previousId, string documentId, string savedPath)
    {
        if (previousId.Length == 0) return;
        foreach (var job in _renderJobs)
        {
            if (job.LiveDocumentId != previousId) continue;
            job.LiveDocumentId = documentId;
            job.SourcePath = savedPath;
        }
    }

    private void QueueSourceClosed(Resource? closed)
    {
        if (closed is not CompositingDocument composition) return;
        foreach (var job in _renderJobs)
        {
            if (job.LiveDocumentId != composition.document_id) continue;
            job.LiveDocumentId = "";
            if (job.SourcePath.Length == 0 && job.Status == QueueStatus.Waiting)
            {
                job.Status = QueueStatus.Failed;
                job.Detail = "The source tab was closed before saving.";
            }
        }
        RefreshQueueList();
    }

    private static string QualityLabel(int value) => value switch
    {
        14 => "High detail",
        25 => "Smaller file",
        _ => "Balanced"
    };
}
