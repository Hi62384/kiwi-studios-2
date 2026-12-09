using Godot;
using System;
using System.Runtime.InteropServices;

internal partial class CompositeScopes : Control
{
    internal enum Mode { Histogram, Waveform, Parade, Vectorscope, HdrVectorscope, PixelInspector, SignalChecks }
    private const int Bins = 96;
    private readonly int[,] _histogram = new int[3, Bins];
    private readonly int[,,] _wave = new int[3, Bins, Bins];
    private readonly int[,] _chroma = new int[Bins, Bins];
    private readonly Color[] _channels = { new("#ff6b75"), new("#68e1a1"), new("#8da8ff") };
    private int _columns = Bins;
    private Mode _mode;
    private bool _hdr;
    private float _referenceWhite = 203;
    private bool IsVectorscope => _mode is Mode.Vectorscope or Mode.HdrVectorscope;

    internal static Vector2 Chroma(Vector3 linear)
    {
        static float Encode(float value)
        {
            value = Math.Clamp(value, 0, 1);
            return value < .018f ? value * 4.5f : 1.099f * MathF.Pow(value, .45f) - .099f;
        }
        return ChromaEncoded(new Vector3(Encode(linear.X), Encode(linear.Y), Encode(linear.Z)));
    }

    private static Vector2 ChromaEncoded(Vector3 video)
    {
        float y = video.X * .2126f + video.Y * .7152f + video.Z * .0722f;
        return new Vector2((video.Z - y) / 1.8556f, (video.X - y) / 1.5748f);
    }

    // BT.2100 Table 7. The compositor supplies display-linear Rec.709 primaries.
    private Vector2 HdrChroma(Vector3 rec2020)
    {
        float Encode(float linear) => CompositeOutputColor.Pq(linear, _referenceWhite, 10000);
        float l = Encode((1688 * rec2020.X + 2146 * rec2020.Y + 262 * rec2020.Z) / 4096);
        float m = Encode((683 * rec2020.X + 2951 * rec2020.Y + 462 * rec2020.Z) / 4096);
        float s = Encode((99 * rec2020.X + 309 * rec2020.Y + 3688 * rec2020.Z) / 4096);
        return new Vector2((6610 * l - 13613 * m + 7003 * s) / 4096, (17933 * l - 17390 * m - 543 * s) / 4096);
    }

    internal void SetFrame(Image? source, float referenceWhite = 203, bool srgb = false, bool premultiplied = false)
    {
        _referenceWhite = float.IsFinite(referenceWhite) ? Math.Clamp(referenceWhite, 80, 500) : 203;
        Array.Clear(_histogram);
        Array.Clear(_wave);
        Array.Clear(_chroma);
        if (source == null || source.IsEmpty()) { QueueRedraw(); return; }
        using var image = (Image)source.Duplicate();
        int widthLimit = _mode == Mode.HdrVectorscope ? 192 : 384;
        int heightLimit = widthLimit * 9 / 16;
        if (image.GetWidth() > widthLimit || image.GetHeight() > heightLimit)
            image.Resize(Math.Min(widthLimit, image.GetWidth()), Math.Min(heightLimit, image.GetHeight()), Image.Interpolation.Bilinear);
        image.Convert(Image.Format.Rgbaf);
        int width = image.GetWidth(), height = image.GetHeight();
        _columns = Math.Min(Bins, width);
        var pixels = MemoryMarshal.Cast<byte, float>(image.GetData());
        float maximum = _hdr ? 4 : 1;
        int Bin(float value) => Math.Clamp((int)(value * (Bins - 1) / maximum), 0, Bins - 1);
        for (int row = 0; row < height; row++)
        for (int x = 0; x < width; x++)
        {
            int i = (row * width + x) * 4;
            if (!float.IsFinite(pixels[i + 3]) || pixels[i + 3] <= .001f) continue;
            float r = pixels[i], g = pixels[i + 1], b = pixels[i + 2];
            if (!float.IsFinite(r) || !float.IsFinite(g) || !float.IsFinite(b)) continue;
            if (premultiplied)
            {
                float inverse = 1 / pixels[i + 3];
                r *= inverse; g *= inverse; b *= inverse;
            }
            if (srgb)
            {
                var linear = new Color(r, g, b, 1).SrgbToLinear();
                r = linear.R;
                g = linear.G;
                b = linear.B;
            }
            int column = x * _columns / width;
            switch (_mode)
            {
                case Mode.Histogram:
                    _histogram[0, Bin(r)]++;
                    _histogram[1, Bin(g)]++;
                    _histogram[2, Bin(b)]++;
                    break;
                case Mode.Waveform:
                    _wave[0, column, Bin(r * .2126f + g * .7152f + b * .0722f)]++;
                    break;
                case Mode.Parade:
                    _wave[0, column, Bin(r)]++;
                    _wave[1, column, Bin(g)]++;
                    _wave[2, column, Bin(b)]++;
                    break;
                case Mode.Vectorscope:
                case Mode.HdrVectorscope:
                    var rgb = new Vector3(r, g, b);
                    var c = _mode == Mode.HdrVectorscope ? HdrChroma(CompositeOutputColor.ToRec2020(rgb)) : Chroma(rgb);
                    int u = Math.Clamp(Mathf.RoundToInt((c.X + .5f) * (Bins - 1)), 0, Bins - 1);
                    int v = Math.Clamp(Mathf.RoundToInt((c.Y + .5f) * (Bins - 1)), 0, Bins - 1);
                    _chroma[u, v]++;
                    break;
            }
        }
        QueueRedraw();
    }

    internal void Configure(Mode mode, bool hdr) { _mode = mode; _hdr = hdr; }

    public override void _Draw()
    {
        DrawRect(new Rect2(Vector2.Zero, Size), new Color("#111b24"));
        if (IsVectorscope)
        {
            DrawVectorscope();
            return;
        }
        var plot = new Rect2(24, 6, Math.Max(1, Size.X - 30), Math.Max(1, Size.Y - 27));
        var grid = new Color("#304350");
        var font = GetThemeDefaultFont();
        for (int step = 0; step <= 4; step++)
        {
            float t = (float)step / 4;
            float x = plot.Position.X + plot.Size.X * t;
            float y = plot.End.Y - plot.Size.Y * t;
            DrawLine(new Vector2(x, plot.Position.Y), new Vector2(x, plot.End.Y), grid);
            DrawLine(new Vector2(plot.Position.X, y), new Vector2(plot.End.X, y), grid);
            if (_mode == Mode.Histogram) DrawString(font, new Vector2(Math.Min(x - 4, Size.X - 22), Size.Y - 4),
                (t * (_hdr ? 4 : 1)).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture), fontSize: 11);
            else if (step == 0 || step == 4) DrawString(font, new Vector2(3, Math.Max(11, y + 4)), step == 0 ? "0" : _hdr ? "4" : "1", fontSize: 11);
        }
        if (_mode != Mode.Histogram)
        {
            int channels = _mode == Mode.Parade ? 3 : 1;
            float width = plot.Size.X / channels;
            for (int channel = 0; channel < channels; channel++)
            {
                var start = plot.Position.X + width * channel;
                var color = channels == 3 ? _channels[channel] : new Color("#69e3c7");
                DrawWave(channel, new Rect2(start, plot.Position.Y, width, plot.Size.Y), color);
                if (channels == 3)
                {
                    DrawLine(new Vector2(start, plot.Position.Y), new Vector2(start, plot.End.Y), grid);
                    DrawString(font, new Vector2(start + width * .5f - 4, Size.Y - 4), "RGB"[channel].ToString(), fontSize: 11, modulate: color);
                }
            }
            return;
        }
        int max = 1;
        foreach (int value in _histogram) max = Math.Max(max, value);
        float logPeak = MathF.Log2(1 + max);
        for (int channel = 0; channel < 3; channel++)
        {
            var points = new Vector2[Bins];
            for (int bin = 0; bin < Bins; bin++)
                points[bin] = new Vector2(plot.Position.X + plot.Size.X * bin / (Bins - 1),
                    plot.End.Y - plot.Size.Y * MathF.Log2(1 + _histogram[channel, bin]) / logPeak);
            DrawPolyline(points, _channels[channel], 1.4f, true);
        }
    }

    private void DrawWave(int channel, Rect2 plot, Color color)
    {
        var cell = new Vector2(plot.Size.X / _columns, plot.Size.Y / Bins);
        for (int x = 0; x < _columns; x++)
        for (int y = 0; y < Bins; y++)
        {
            int count = _wave[channel, x, y];
            if (count == 0) continue;
            color.A = Math.Min(1, .2f + MathF.Log2(1 + count) * .14f);
            DrawRect(new Rect2(plot.Position.X + x * cell.X, plot.End.Y - (y + 1) * cell.Y, Math.Max(1, cell.X), Math.Max(1, cell.Y)), color);
        }
    }

    private void DrawVectorscope()
    {
        var center = Size * .5f;
        float radius = Math.Max(1, Math.Min(Size.X, Size.Y) * .5f - 11);
        float scale = radius / .65f;
        var grid = new Color("#304350");
        DrawArc(center, radius, 0, Mathf.Tau, 64, grid, 1, true);
        DrawArc(center, radius * .5f, 0, Mathf.Tau, 48, grid, 1, true);
        DrawLine(center - Vector2.Right * radius, center + Vector2.Right * radius, grid);
        DrawLine(center - Vector2.Down * radius, center + Vector2.Down * radius, grid);
        Vector2 Plot(Vector2 c) => center + new Vector2(c.X, -c.Y) * scale;
        var font = GetThemeDefaultFont();
        if (_mode == Mode.HdrVectorscope)
        {
            DrawString(font, new Vector2(6, 14), $"PQ · {_referenceWhite:0} nit white", fontSize: 11);
            DrawString(font, new Vector2(center.X + radius - 18, center.Y - 4), "Ct", fontSize: 10);
            DrawString(font, new Vector2(center.X + 4, center.Y - radius + 11), "Cp", fontSize: 10);
        }
        foreach (var (name, bars) in new[]
        {
            ("R", Colors.Red), ("G", Colors.Lime), ("B", Colors.Blue),
            ("C", Colors.Cyan), ("M", Colors.Magenta), ("Y", Colors.Yellow)
        })
        {
            var rgb = new Vector3(bars.R, bars.G, bars.B);
            var target = Plot(_mode == Mode.HdrVectorscope ? HdrChroma(rgb) : ChromaEncoded(rgb * .75f));
            DrawRect(new Rect2(target - Vector2.One * 2, Vector2.One * 4), bars.Lightened(.35f), false, 1);
            DrawString(font, target + new Vector2(4, -3), name, fontSize: 10, modulate: bars.Lightened(.4f));
        }
        float size = Math.Max(1, scale / Bins);
        for (int y = 0; y < Bins; y++)
        for (int x = 0; x < Bins; x++)
        {
            int count = _chroma[x, y];
            if (count == 0) continue;
            var point = Plot(new Vector2(x, y) / (Bins - 1) - Vector2.One * .5f);
            float alpha = Math.Min(1, .24f + MathF.Log2(1 + count) * .12f);
            DrawRect(new Rect2(point - Vector2.One * size / 2, Vector2.One * size), new Color(.69f, 1, .88f, alpha));
        }
    }
}
