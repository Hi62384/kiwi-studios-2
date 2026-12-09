using Godot;
using System;
using System.Linq;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

public partial class CompositingEvaluator
{
    private static readonly Vector2I[][] ApertureSamples = Enumerable.Range(0, 33).Select(radius =>
    {
        if (radius < 5)
            return Enumerable.Range(-radius, radius * 2 + 1).SelectMany(y =>
                Enumerable.Range(-radius, radius * 2 + 1).Where(x => x * x + y * y <= radius * radius)
                    .Select(x => new Vector2I(x, y))).ToArray();
        const int count = 48;
        var offsets = new Vector2I[count + 1];
        for (int i = 0; i < count; i++)
        {
            double angle = i * 2.3999632297, distance = radius * Math.Sqrt((i + .5) / count);
            offsets[i + 1] = new Vector2I((int)Math.Round(Math.Cos(angle) * distance), (int)Math.Round(Math.Sin(angle) * distance));
        }
        return offsets.Distinct().ToArray();
    }).ToArray();
    private static readonly Vector2I[][] HexagonSamples = PolygonSamples(6);
    private static readonly Vector2I[][] OctagonSamples = PolygonSamples(8);
    private static readonly Vector2I[][] TriangleSamples = PolygonSamples(3);
    private static readonly Vector2I[][] SquareSamples = PolygonSamples(4);
    private static readonly Vector2I[][] PentagonSamples = PolygonSamples(5);

    private static Vector2I[][] PolygonSamples(int blades) => ApertureSamples.Select(ring =>
    {
        float sector = Mathf.Tau / blades;
        return ring.Select(offset =>
        {
            float angle = Mathf.PosMod(((Vector2)offset).Angle(), sector) - sector * .5f;
            float scale = Mathf.Cos(sector * .5f) / Mathf.Cos(angle);
            return new Vector2I(Mathf.RoundToInt(offset.X * scale), Mathf.RoundToInt(offset.Y * scale));
        }).Distinct().ToArray();
    }).ToArray();

    internal CompositeBuffer? Defocus(CompositeBuffer subject, CompositeBuffer depth, Settings settings,
        float rasterScale = 1, bool draft = false)
    {
        if (subject.image is not { } image || depth.image is not { } zmap || image.IsEmpty() || zmap.IsEmpty())
            return null;
        if (depth.depth_convention != "view_z" || depth.depth_units != "meters")
            return Fail("Depth of Field requires camera-space depth in meters.");
        float focus = Math.Max(.001f, Value(settings, "focus", 3f).AsSingle());
        float aperture = Math.Clamp(Value(settings, "aperture", 2f).AsSingle(), 0, 8);
        float boundary = Math.Max(.001f, Value(settings, "boundary", .12f).AsSingle());
        int limit = Math.Clamp(Mathf.RoundToInt(Math.Clamp(Value(settings, "radius", 16).AsInt32(), 0, 32) * rasterScale), 0, 32);
        float nearBlur = Math.Clamp(Value(settings, "foreground_blur", 1f).AsSingle(), 0, 4);
        float farBlur = Math.Clamp(Value(settings, "background_blur", 1f).AsSingle(), 0, 4);
        float halfRange = Math.Clamp(Value(settings, "focus_range", 0f).AsSingle(), 0, 10000) * .5f;
        bool optical = Value(settings, "aperture_mode", 0).AsInt32() == 1;
        float focal = Math.Clamp(Value(settings, "focal_mm", 50f).AsSingle(), 1, 1200);
        float fNumber = Math.Clamp(Value(settings, "f_number", 2.8f).AsSingle(), .5f, 64);
        float sensor = Math.Clamp(Value(settings, "sensor_mm", 36f).AsSingle(), 1, 100);
        int blades = Value(settings, "bokeh_shape", 0).AsInt32() switch { 1 => 6, 2 => 8, 3 => 3, 4 => 4, 5 => 5, _ => 0 };
        float angleDegrees = Value(settings, "bokeh_rotation", 0f).AsSingle();
        float angle = float.IsFinite(angleDegrees) ? Mathf.DegToRad(angleDegrees % 360) : 0;
        float cosine = Mathf.Cos(angle), sine = Mathf.Sin(angle);
        if (optical && (!float.IsFinite(focal + fNumber + sensor) || focus * 1000 <= focal))
            return Fail("Depth of Field needs a focus distance beyond the focal length and finite lens settings.");
        int budget = Value(settings, "quality", 2).AsInt32() switch { 0 => 12, 1 => 28, _ => int.MaxValue };
        if (draft) budget = Math.Min(12, budget);
        if ((!optical && aperture <= 0) || limit == 0 || !float.IsFinite(focus + aperture + boundary + nearBlur + farBlur + halfRange))
            return subject;
        var sampleTable = blades switch { 3 => TriangleSamples, 4 => SquareSamples, 5 => PentagonSamples,
            6 => HexagonSamples, 8 => OctagonSamples, _ => ApertureSamples };

        using var linear = _pixels.normalize(image, subject.color_space == "srgb", subject.alpha_association == "premultiplied");
        var extent = linear.GetSize();
        float opticalRadius = optical ? focal * focal * extent.X / (2 * sensor * fNumber * (focus * 1000 - focal)) : 0;
        var zsize = zmap.GetSize();
        float[] meters = ValidDepthPixels(depth);
        byte[] data = linear.GetData();
        var input = new float[data.Length / sizeof(float)];
        System.Buffer.BlockCopy(data, 0, input, 0, data.Length);
        var output = (float[])input.Clone();
        float DepthAt(int x, int y) => meters[(y * zsize.Y / extent.Y) * zsize.X + x * zsize.X / extent.X];
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = Math.Min(4, System.Environment.ProcessorCount) };
        Parallel.For(0, extent.Y, parallel, y =>
        {
            for (int x = 0; x < extent.X; x++)
            {
                float z = DepthAt(x, y);
                if (z <= 0 || !float.IsFinite(z)) continue;
                float defocus = Math.Max(0, Math.Abs(z - focus) - halfRange) / z;
                float maxBlur = optical ? opticalRadius : limit * aperture;
                int size = Mathf.RoundToInt(Math.Clamp(maxBlur * defocus * (z < focus ? nearBlur : farBlur), 0, limit));
                if (size < 1) continue;
                var sum = Vector3.Zero;
                float alpha = 0;
                int valid = 0;
                var offsets = sampleTable[size];
                int taps = Math.Min(budget, offsets.Length);
                for (int tap = 0; tap < taps; tap++)
                {
                    var offset = offsets[tap * offsets.Length / taps];
                    if (blades != 0 && angle != 0)
                        offset = new Vector2I(Mathf.RoundToInt(offset.X * cosine - offset.Y * sine),
                            Mathf.RoundToInt(offset.X * sine + offset.Y * cosine));
                    int col = x + offset.X, row = y + offset.Y;
                    if (col < 0 || row < 0 || col >= extent.X || row >= extent.Y) continue;
                    float neighborDepth = DepthAt(col, row);
                    if (neighborDepth <= 0 || !float.IsFinite(neighborDepth) || Math.Abs(neighborDepth - z) > boundary) continue;
                    int sample = (row * extent.X + col) * 4;
                    float coverage = input[sample + 3];
                    var color = new Vector3(input[sample], input[sample + 1], input[sample + 2]);
                    if (!float.IsFinite(coverage) || !color.IsFinite()) continue;
                    coverage = Math.Clamp(coverage, 0, 1);
                    sum += color * coverage;
                    alpha += coverage;
                    valid++;
                }
                if (valid == 0) continue;
                int at = (y * extent.X + x) * 4;
                if (alpha > .000001f)
                {
                    output[at] = sum.X / alpha;
                    output[at + 1] = sum.Y / alpha;
                    output[at + 2] = sum.Z / alpha;
                }
                output[at + 3] = alpha / valid;
            }
        });
        var result = Process(subject, FloatImage(extent, output, Image.Format.Rgbaf), "defocus:" + subject.source_identity);
        result.color_space = "linear_srgb";
        result.alpha_association = "straight";
        return result;
    }
}
