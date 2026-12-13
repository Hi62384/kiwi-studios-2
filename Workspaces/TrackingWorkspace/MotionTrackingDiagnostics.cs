using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

internal sealed partial class MotionTrackingDiagnostics : Control
{
    internal const int LabelWidth = 58;
    private const int RowHeight = 14, Columns = 512;
    private static readonly Color ManualColor = new("#edda9c"), LostColor = new("#c34f60"),
        UncertainColor = new("#e58858"), BackgroundColor = new("#293541"),
        LowColor = new("#9e783a"), HighColor = new("#67d5ad");
    // When several frames share a display column, a lost frame must remain
    // visible even if another frame in that column has uncertain identity.
    private enum Quality { Untracked, Match, Anchor, Uncertain, Lost }
    private record struct Sample(double Time, double Value, Quality Kind);
    private record Lane(string Title, bool Error, Sample[] Samples);
    private Lane[] _lanes = Array.Empty<Lane>();
    private ImageTexture? _overview;
    private double _duration, _cursor, _halfFrame;
    internal Action<double>? Seek { get; set; }

    internal void UpdateTracks(MotionTrackingDocument document, Settings? selected, double duration, double frameRate)
    {
        _duration = duration;
        _halfFrame = .5 / (double.IsFinite(frameRate) ? Math.Clamp(frameRate, 1, 1000) : 30);
        var lanes = new List<Lane>(4);
        if (selected != null)
            Add("Point", false, MotionTrackingWorkspace.ReadSamples(selected).Select(row =>
                new Sample(row.Time, row.Quality, row.Uncertain || row.Estimated ? Quality.Uncertain : row.Lost ? Quality.Lost : row.Manual ? Quality.Anchor : Quality.Match)));
        Add("Object", false, (document.ObjectTrack()?.samples ?? document.object_samples).Select(row =>
            new Sample(row.GetValueOrDefault("time", 0.0).AsDouble(), row.GetValueOrDefault("confidence", 0.0).AsDouble(),
                row.GetValueOrDefault("identity_uncertain", false).AsBool() ? Quality.Uncertain :
                !row.GetValueOrDefault("valid", false).AsBool() ? Quality.Lost :
                row.GetValueOrDefault("manual", false).AsBool() ? Quality.Anchor : Quality.Match)));
        var planeSource = document.planar_original_samples.Count > 0 ? document.planar_original_samples : document.planar_samples;
        var cameraSource = document.camera_original_samples.Count > 0 ? document.camera_original_samples : document.camera_samples;
        // Imported/manual calibrated cameras can have a valid pose but no
        // residual measurement. Missing keys must not abort a reconstruction.
        Add(document.planar_original_samples.Count > 0 ? "Plane raw" : "Plane", true, planeSource.Select(row =>
            new Sample(row.GetValueOrDefault("time", double.NaN).AsDouble(), row.GetValueOrDefault("rms", double.NaN).AsDouble(),
                !row.GetValueOrDefault("valid", true).AsBool() ? Quality.Lost : Quality.Match)));
        Add(document.camera_original_samples.Count > 0 ? "Cam raw" : "Camera", true, cameraSource.Select(row =>
            new Sample(row.GetValueOrDefault("time", double.NaN).AsDouble(), row.GetValueOrDefault("error", double.NaN).AsDouble(),
                !row.GetValueOrDefault("valid", true).AsBool() || !row.ContainsKey("pose") ? Quality.Lost :
                row.GetValueOrDefault("anchor", false).AsBool() ? Quality.Anchor : Quality.Match)));
        _lanes = lanes.ToArray();
        Visible = _lanes.Length > 0 && double.IsFinite(duration) && duration > 0;
        CustomMinimumSize = new Vector2(0, _lanes.Length * RowHeight);

        if (Visible)
        {
            var pixels = new byte[Columns * _lanes.Length * 4];
            for (int lane = 0; lane < _lanes.Length; lane++)
            {
                var samples = new Sample[Columns];
                foreach (var sample in _lanes[lane].Samples)
                {
                    int first = Math.Clamp((int)Math.Floor((sample.Time - _halfFrame) / _duration * Columns), 0, Columns - 1);
                    int last = Math.Clamp((int)Math.Ceiling((sample.Time + _halfFrame) / _duration * Columns), first + 1, Columns);
                    for (int x = first; x < last; x++)
                    {
                        ref var current = ref samples[x];
                        if ((int)sample.Kind > (int)current.Kind || sample.Kind == current.Kind &&
                            (_lanes[lane].Error ? sample.Value > current.Value : sample.Value < current.Value))
                            current = sample;
                    }
                }
                for (int x = 0; x < Columns; x++)
                {
                    var color = ColorFor(samples[x], _lanes[lane].Error);
                    int offset = (lane * Columns + x) * 4;
                    pixels[offset] = (byte)color.R8;
                    pixels[offset + 1] = (byte)color.G8;
                    pixels[offset + 2] = (byte)color.B8;
                    pixels[offset + 3] = 255;
                }
            }
            using var image = Image.CreateFromData(Columns, _lanes.Length, false, Image.Format.Rgba8, pixels);
            if (_overview != null && _overview.GetHeight() == _lanes.Length) _overview.Update(image);
            else _overview = ImageTexture.CreateFromImage(image);
        }
        else _overview = null;
        TextureFilter = TextureFilterEnum.Nearest;
        QueueRedraw();
        return;

        void Add(string title, bool error, IEnumerable<Sample> points)
        {
            var ordered = points.Where(sample => double.IsFinite(sample.Time) && sample.Time >= 0 && sample.Time <= duration)
                .OrderBy(sample => sample.Time).ToArray();
            if (ordered.Length > 0) lanes.Add(new Lane(title, error, ordered));
        }
    }

    private static Color ColorFor(Sample sample, bool residual)
    {
        if (sample.Kind == Quality.Anchor) return ManualColor;
        if (sample.Kind == Quality.Lost) return LostColor;
        if (sample.Kind == Quality.Uncertain) return UncertainColor;
        if (sample.Kind == Quality.Untracked) return BackgroundColor;
        float value = double.IsFinite(sample.Value) ? (float)Math.Clamp(residual ? 1 - sample.Value * 14 : sample.Value, 0, 1) : 0;
        return LowColor.Lerp(HighColor, value);
    }

    internal void SetCursor(double cursor) { _cursor = cursor; QueueRedraw(); }

    public override void _Draw()
    {
        if (_overview == null) return;
        float width = Math.Max(1, Size.X - LabelWidth);
        DrawTextureRect(_overview, new Rect2(LabelWidth, 0, width, _lanes.Length * RowHeight), false);
        var font = GetThemeDefaultFont();
        for (int index = 0; index < _lanes.Length; index++)
        {
            int y = index * RowHeight;
            DrawString(font, new Vector2(4, y + 11), _lanes[index].Title, fontSize: 11);
            DrawLine(new Vector2(LabelWidth, y + RowHeight - 1), new Vector2(Size.X, y + RowHeight - 1), new Color("#15222d"));
        }
        float cursor = LabelWidth + width * (float)Math.Clamp(_cursor / _duration, 0, 1);
        DrawLine(new Vector2(cursor, 0), new Vector2(cursor, Size.Y), new Color("#fff1bb"));
    }

    public override void _GuiInput(InputEvent input)
    {
        if (input is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true } click && click.Position.X >= LabelWidth)
        {
            Seek?.Invoke(TimeAt(click.Position.X));
            AcceptEvent();
        }
    }

    public override string _GetTooltip(Vector2 position)
    {
        if (position.X < LabelWidth || _lanes.Length == 0) return "Tracking confidence and solve coverage";
        var lane = _lanes[Math.Clamp((int)position.Y / RowHeight, 0, _lanes.Length - 1)];
        double time = TimeAt(position.X);
        int left = 0, right = lane.Samples.Length - 1;
        while (left < right)
        {
            int middle = left + (right - left) / 2;
            if (lane.Samples[middle].Time < time) left = middle + 1;
            else right = middle;
        }
        if (left > 0 && Math.Abs(lane.Samples[left - 1].Time - time) < Math.Abs(lane.Samples[left].Time - time)) left--;
        var sample = lane.Samples[left];
        if (Math.Abs(sample.Time - time) > Math.Max(_halfFrame, _duration / Columns))
            return $"{lane.Title} at {time:0.###} s · no sample";
        string state = sample.Kind switch
        {
            Quality.Uncertain => "Identity uncertain",
            Quality.Lost => "Lost",
            Quality.Anchor when !lane.Error => "Manual key",
            Quality.Anchor => $"Solve anchor · residual {sample.Value:P2}",
            _ => lane.Error ? $"Residual {sample.Value:P2}" : $"Confidence {sample.Value:P0}"
        };
        if (lane.Error && !double.IsFinite(sample.Value) && sample.Kind != Quality.Lost)
            state = "Residual not measured";
        return $"{lane.Title} at {sample.Time:0.###} s · {state}";
    }

    private double TimeAt(float x) => _duration * Math.Clamp((x - LabelWidth) / Math.Max(1, Size.X - LabelWidth), 0, 1);
}
