using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

internal static class FootageShotDetection
{
    private const int Width = 96, Height = 54;

    internal static async Task<double[]> Scan(string decoder, string file, double duration, double frameRate,
        float sensitivity, CancellationToken cancellation)
    {
        var cuts = new List<double>();
        if (!double.IsFinite(duration) || duration <= 0) return cuts.ToArray();
        frameRate = double.IsFinite(frameRate) ? Math.Clamp(frameRate, 1, 240) : 24;
        double chunk = Math.Clamp(150 / frameRate, .5, 12);
        double from = 0;
        float threshold = Math.Clamp(1 - sensitivity, .15f, .8f);
        FootageTrackingDecode.TimedPixels? previous = null, middle = null;
        while (from < duration - .000001)
        {
            cancellation.ThrowIfCancellationRequested();
            double to = Math.Min(duration, from + chunk);
            var frames = await FootageTrackingDecode.ReadRgb(decoder, file, Width, Height, from, to, cancellation, lowResource: true)
                .ConfigureAwait(false);
            foreach (var frame in frames)
            {
                cancellation.ThrowIfCancellationRequested();
                if (middle != null && frame.Seconds <= middle.Seconds + .0000001) continue;
                if (middle != null && frame.Seconds - middle.Seconds > Math.Max(.5, 5 / frameRate)) previous = middle = null;
                if (previous != null && middle != null)
                {
                    float transition = Difference(previous.Pixels, middle.Pixels);
                    if (transition >= threshold)
                    {
                        float persisted = Difference(previous.Pixels, frame.Pixels);
                        float next = Difference(middle.Pixels, frame.Pixels);
                        if (persisted >= threshold * .8f && next < transition * .8f) cuts.Add(middle.Seconds);
                    }
                }
                previous = middle;
                middle = frame;
            }
            if (frames.Count >= FootageTrackingDecode.FrameLimit && frames[^1].Seconds > from)
                from = frames[^1].Seconds + .000001;
            else from = to;
        }
        if (previous != null && middle != null && Difference(previous.Pixels, middle.Pixels) >= threshold * 1.3f)
            cuts.Add(middle.Seconds);
        return cuts.ToArray();
    }

    private static float Difference(byte[] before, byte[] after)
    {
        // The histogram ignores layout; a coarse spatial comparison also catches cuts with similar colors.
        Span<int> histogram = stackalloc int[24];
        histogram.Clear();
        int structure = 0;
        for (int p = 0; p < before.Length; p += 3)
        {
            for (int c = 0; c < 3; c++)
            {
                int a = before[p + c], b = after[p + c];
                histogram[c * 8 + a / 32]++;
                histogram[c * 8 + b / 32]--;
                structure += Math.Abs(a - b);
            }
        }
        int difference = 0;
        foreach (int value in histogram) difference += Math.Abs(value);
        float colorDistance = (float)difference / (before.Length * 2);
        float layoutDistance = (float)structure / (before.Length * 255);
        return colorDistance * .65f + layoutDistance * .35f;
    }
}
