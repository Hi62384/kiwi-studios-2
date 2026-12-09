using Godot;
using System;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

internal partial class SceneCompositionPreview : VBoxContainer
{
    private readonly CheckButton _enable = new() { Text = "Preview Instance" };
    private readonly TextureRect _view = new()
    {
        Visible = false, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
        StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, CustomMinimumSize = new Vector2(0, 145)
    };
    private readonly Label _notice = new() { Visible = false, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
    private readonly Timer _refresh = new() { OneShot = true, WaitTime = .18 };
    private CompositeSceneRenderHost? _renderHost;
    private CompositingEvaluator? _evaluator;
    private CompositeWorkspacePreview? _display;
    private CompositingDocument? _draft, _overrideDraft;
    private Settings? _values;
    private string _path = "", _loadedPath = "";
    private (ulong Modified, long Length) _stamp;
    private double _time;
    private ulong _deadline;
    private bool _dirty;
    internal bool Enabled => _enable.ButtonPressed;

    public override void _Ready()
    {
        AddChild(_enable);
        AddChild(_view);
        AddChild(_notice);
        AddChild(_refresh);
        _refresh.Timeout += Refresh;
        _enable.Toggled += enabled =>
        {
            _view.Visible = _notice.Visible = enabled;
            if (enabled) Schedule();
            else Release();
        };
    }

    internal void SetInput(string path, Settings values, double time)
    {
        _path = path;
        _time = double.IsFinite(time) ? Math.Max(0, time) : 0;
        _values?.Dispose();
        _values = values.Duplicate(false);
        if (_path.Length == 0)
        {
            _enable.SetPressedNoSignal(false);
            _view.Visible = _notice.Visible = false;
            Release();
        }
        _enable.Disabled = _path.Length == 0;
        if (_enable.ButtonPressed) Schedule();
    }

    private void Schedule()
    {
        _dirty = true;
        _deadline = Time.GetTicksMsec() + 40000;
        if (_refresh.IsStopped()) _refresh.Start();
    }

    private void Refresh()
    {
        if (!_enable.ButtonPressed || _path.Length == 0 || _values == null) return;
        if (_renderHost == null)
        {
            _renderHost = new CompositeSceneRenderHost();
            AddChild(_renderHost);
            _evaluator = new CompositingEvaluator { SceneRenderer = _renderHost };
            _display = new CompositeWorkspacePreview();
        }
        var evaluator = _evaluator!;
        if (_dirty)
        {
            _dirty = false;
            evaluator.clear_cache();
            _overrideDraft?.Dispose();
            _overrideDraft = null;
            var stamp = CompositingEvaluator.TrackingFileStamp(_path);
            if (_loadedPath != _path || _stamp != stamp || _draft == null)
            {
                _draft?.Dispose();
                _draft = null;
                _renderHost.InvalidateSceneCaptures();
                _view.Texture = null;
                using var source = ResourceLoader.Exists(_path)
                    ? ResourceLoader.Load(_path, cacheMode: ResourceLoader.CacheMode.Ignore) : null;
                if (source is CompositingDocument native)
                {
                    _draft = (CompositingDocument)_display!.Prepare(native, 480, draft: true);
                    _draft.processing_settings["cache"] = false;
                }
                _loadedPath = _path;
                _stamp = stamp;
            }
            if (_draft != null) _overrideDraft = CompositeInstanceParameters.Apply(_draft, _values);
        }
        var document = _overrideDraft ?? _draft;
        if (document == null || !double.IsFinite(document.duration) || document.duration <= 0)
        {
            _notice.Text = "The linked composition could not be previewed.";
            return;
        }
        double time = Math.Min(_time, document.duration);
        var graph = document.workspace_state.GetValueOrDefault("mode", 0).AsInt32() == 1
            ? document.graphs.OfType<CompositeGraph>().FirstOrDefault(item => item.id == document.active_graph_id) : null;
        using var frame = graph == null ? evaluator.evaluate(document, time) : evaluator.evaluate_graph(document, graph, time);
        if (frame?.image == null)
        {
            _notice.Text = evaluator.last_error;
            if (CompositeSceneRenderHost.Pending(evaluator.last_error) && Time.GetTicksMsec() < _deadline) _refresh.Start();
            else _view.Texture = null;
            return;
        }
        using var image = frame.channel_layout.ToString() switch
        {
            "depth" => _display!.display_depth(frame.image),
            "normal_roughness" => _display!.display_normals(frame.image),
            "motion_xy" => _display!.display_motion(frame.image),
            _ => _display!.DisplayColor(frame, document)
        };
        _view.Texture = ImageTexture.CreateFromImage(image);
        _notice.Text = $"{time:0.###} s · Draft";
    }

    private void Release()
    {
        _refresh.Stop();
        _view.Texture = null;
        _evaluator?.clear_cache();
        _evaluator?.Dispose();
        _display?.Dispose();
        _overrideDraft?.Dispose();
        _draft?.Dispose();
        if (IsInstanceValid(_renderHost)) _renderHost!.QueueFree();
        _renderHost = null;
        _evaluator = null;
        _display = null;
        _overrideDraft = _draft = null;
        _loadedPath = "";
    }

    public override void _ExitTree()
    {
        Release();
        _values?.Dispose();
        _values = null;
    }
}
