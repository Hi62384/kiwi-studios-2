using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

internal partial class CompositeKeyframeStrip : Control
{
    private const float Inset = 7;
    private double[] _times = [];
    private double _duration = 1;
    private double _playhead;
    private readonly Vector2[] _diamond = new Vector2[4];
    private static readonly Color TrackColor = new("#324450");
    private static readonly Color PlayheadColor = new("#f2cb85");
    private static readonly Color MarkerColor = new("#71d4bf");
    private static readonly Color ActiveMarkerColor = new("#ffe8b5");
    internal event Action<double>? Seek;

    internal void Populate(double duration, double[] times)
    {
        _duration = double.IsFinite(duration) && duration > 0 ? duration : 1;
        _times = times;
        Visible = _times.Length > 0;
        QueueRedraw();
    }

    internal void SetPlayhead(double value)
    {
        if (value == _playhead) return;
        _playhead = value;
        if (Visible) QueueRedraw();
    }

    private float Span => Math.Max(1, Size.X - Inset * 2);
    private float X(double time) => Inset + (float)Math.Clamp(time / _duration, 0, 1) * Span;

    public override void _Draw()
    {
        float middle = Size.Y / 2;
        DrawLine(new Vector2(Inset, middle), new Vector2(Size.X - Inset, middle), TrackColor);
        DrawLine(new Vector2(X(_playhead), 0), new Vector2(X(_playhead), Size.Y), PlayheadColor);
        float last = -20;
        foreach (double time in _times)
        {
            float x = X(time);
            if (x - last < 3) continue;
            last = x;
            _diamond[0] = new Vector2(x - 4, middle);
            _diamond[1] = new Vector2(x, middle - 4);
            _diamond[2] = new Vector2(x + 4, middle);
            _diamond[3] = new Vector2(x, middle + 4);
            DrawColoredPolygon(_diamond, Math.Abs(time - _playhead) < .00001 ? ActiveMarkerColor : MarkerColor);
        }
    }

    public override void _GuiInput(InputEvent input)
    {
        if (input is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click || _times.Length == 0) return;
        double time = Math.Clamp((click.Position.X - Inset) / Span, 0, 1) * _duration;
        int index = Array.BinarySearch(_times, time);
        if (index < 0)
        {
            int next = ~index;
            index = Math.Min(next, _times.Length - 1);
            if (next > 0 && time - _times[next - 1] < _times[index] - time) index = next - 1;
        }
        Seek?.Invoke(Math.Abs(X(_times[index]) - click.Position.X) <= 7 ? _times[index] : time);
        AcceptEvent();
    }
}

public partial class CompositingWorkspace
{
    private CompositeKeyframeStrip? _keyframeStrip;

    internal void AddKeyframeStrip(Control parent)
    {
        var strip = new CompositeKeyframeStrip
        {
            Name = "CompositionKeyframes", Visible = false, CustomMinimumSize = new Vector2(0, 15),
            TooltipText = "Click a keyframe to seek to its time."
        };
        parent.AddChild(strip);
        strip.Resized += strip.QueueRedraw;
        strip.Seek += time =>
        {
            play_timer.Stop();
            _time_changed(time);
        };
        _keyframeStrip = strip;
    }

    private void RefreshKeyframeStrip()
    {
        if (_keyframeStrip == null) return;
        double duration = document.Get("duration").AsDouble();
        var times = new SortedSet<double>();
        void Include(Variant array)
        {
            if (array.VariantType != Variant.Type.Array) return;
            using var keys = array.AsGodotArray();
            foreach (Variant row in keys)
            {
                if (row.VariantType != Variant.Type.Dictionary) continue;
                using Settings key = row.AsGodotDictionary();
                double time = key.GetValueOrDefault("time", double.NaN).AsDouble();
                if (double.IsFinite(time) && time >= 0 && time <= duration) times.Add(time);
            }
        }
        if (mode == 1 && _selectedCommentId.Length == 0 && selected_graph_node_id.Length > 0)
        {
            if (_graph_by_id(Text(document, "active_graph_id")) is CompositeGraph graph &&
                graph.node(selected_graph_node_id) is CompositeGraphNode node)
                foreach (Variant track in node.parameter_tracks.Values) Include(track);
        }
        else if (selected_id.Length > 0 && mode != 1)
        {
            using var tracks = document.Get("animation").AsGodotArray();
            foreach (Variant row in tracks)
            {
                if (row.VariantType != Variant.Type.Dictionary) continue;
                using Settings track = row.AsGodotDictionary();
                if (track.GetValueOrDefault("layer_id", "").AsString() == selected_id)
                    Include(track.GetValueOrDefault("keys", default(Variant)));
            }
        }
        var sorted = new double[times.Count];
        times.CopyTo(sorted);
        _keyframeStrip.Populate(duration, sorted);
    }
}
