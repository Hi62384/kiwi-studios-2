using Godot;
using System;
using System.Runtime.InteropServices;
using Vector4 = System.Numerics.Vector4;

public partial class CompositePixelFilters : RefCounted
{
    public Image normalize(Image source, bool sourceIsSrgb, bool premultiplied)
    {
        byte[] bytes = FloatRaster(source);
        var pixels = MemoryMarshal.Cast<byte, float>(bytes.AsSpan());
        for (int i = 0; i < pixels.Length; i += 4)
        {
            var color = new Color(pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]);
            if (premultiplied)
            {
                float inverseAlpha = color.A > .000001f ? 1f / color.A : 0;
                color.R *= inverseAlpha; color.G *= inverseAlpha; color.B *= inverseAlpha;
            }
            if (sourceIsSrgb) color = color.SrgbToLinear();
            pixels[i] = color.R; pixels[i + 1] = color.G; pixels[i + 2] = color.B;
        }
        return Image.CreateFromData(source.GetWidth(), source.GetHeight(), false, Image.Format.Rgbaf, bytes);
    }

    public Image transform(Image source, Vector2I canvas, Vector2 position, float rotation, Vector2 scale, Vector2 anchor,
        bool sourceIsSrgb) => Transform(source, canvas, position, rotation, scale, anchor, sourceIsSrgb, null);

    internal readonly record struct BorderFrame(byte[] Raster, int Width, int Height, double[] Projection, bool Srgb)
    {
        internal ReadOnlySpan<float> Pixels => MemoryMarshal.Cast<byte, float>(Raster.AsSpan());

        internal static BorderFrame From(Image source, double[] projection) =>
            new(FloatRaster(source), source.GetWidth(), source.GetHeight(), projection, source.GetFormat() != Image.Format.Rgbah);
    }

    internal Image Transform(Image source, Vector2I canvas, Vector2 position, float rotation, Vector2 scale, Vector2 anchor,
        bool sourceIsSrgb, double[]? inverseProjection = null, Func<Vector2, Vector2>? field = null, Rect2I? crop = null,
        float mirrorBorder = 0, System.Collections.Generic.IReadOnlyList<BorderFrame>? borderFrames = null)
    {
        var pixels = MemoryMarshal.Cast<byte, float>(FloatRaster(source).AsSpan());
        int width = source.GetWidth(), height = source.GetHeight();
        var transform = new Transform2D(rotation, position);
        transform.X *= scale.X; transform.Y *= scale.Y;
        var inverse = transform.AffineInverse(); var pivot = new Vector2(width, height) * anchor;
        var region = crop ?? new Rect2I(Vector2I.Zero, canvas);
        var size = region.Size;
        bool useFrameCoordinates = inverseProjection != null || borderFrames != null;
        byte[] bytes = new byte[checked(size.X * size.Y * 4 * sizeof(float))];
        var output = MemoryMarshal.Cast<byte, float>(bytes.AsSpan());
        for (int y = 0; y < size.Y; y++) for (int x = 0; x < size.X; x++)
        {
            var destination = new Vector2(x + .5f + region.Position.X, y + .5f + region.Position.Y);
            if (field != null)
            {
                destination = field(destination / (Vector2)canvas) * (Vector2)canvas;
                if (!destination.IsFinite()) continue;
            }
            var framePoint = useFrameCoordinates ? destination / (Vector2)canvas : Vector2.Zero;
            if (inverseProjection != null)
            {
                destination = FootagePlanarSolver.Map(inverseProjection, framePoint) * (Vector2)canvas;
                if (!destination.IsFinite()) continue;
            }
            Vector2 point = inverse * destination + pivot;
            if (!point.IsFinite()) continue;
            int outputIndex = (y * size.X + x) * 4;
            if (!InsideFrame(point, width, height))
            {
                bool filled = false;
                if (borderFrames != null && InsideFrame(inverse * (framePoint * (Vector2)canvas) + pivot, width, height))
                {
                    for (int frame = 0; frame < borderFrames.Count; frame++)
                    {
                        var neighbor = borderFrames[frame];
                        var projected = FootagePlanarSolver.Map(neighbor.Projection, framePoint) * (Vector2)canvas;
                        var local = inverse * projected + pivot;
                        if (!InsideFrame(local, width, height)) continue;
                        local *= new Vector2(neighbor.Width / (float)width, neighbor.Height / (float)height);
                        var restored = SampleFrame(neighbor.Pixels, neighbor.Width, neighbor.Height, local, neighbor.Srgb);
                        if (restored.A <= .001f) continue;
                        PutColor(output, outputIndex, restored);
                        filled = true;
                        break;
                    }
                }
                if (filled) continue;
                if (mirrorBorder <= 0 || point.X < -width * mirrorBorder || point.Y < -height * mirrorBorder ||
                    point.X > width * (1 + mirrorBorder) || point.Y > height * (1 + mirrorBorder))
                    continue;
                point.X = point.X < 0 ? -point.X : point.X >= width ? 2 * width - point.X : point.X;
                point.Y = point.Y < 0 ? -point.Y : point.Y >= height ? 2 * height - point.Y : point.Y;
            }
            PutColor(output, outputIndex, SampleFrame(pixels, width, height, point, sourceIsSrgb));
        }
        return Image.CreateFromData(size.X, size.Y, false, Image.Format.Rgbaf, bytes);
    }

    private static bool InsideFrame(Vector2 point, int width, int height) =>
        point.X >= 0 && point.Y >= 0 && point.X < width && point.Y < height;

    private static void PutColor(Span<float> output, int at, Color color)
    {
        output[at] = color.R;
        output[at + 1] = color.G;
        output[at + 2] = color.B;
        output[at + 3] = color.A;
    }

    private static Color SampleFrame(ReadOnlySpan<float> pixels, int width, int height, Vector2 point, bool srgb)
    {
        float u = Math.Clamp(point.X - .5f, 0, width - 1), v = Math.Clamp(point.Y - .5f, 0, height - 1);
        int x = (int)u, y = (int)v;
        float tx = u - x, ty = v - y;
        static Color Read(ReadOnlySpan<float> raster, int at, bool decodeSrgb)
        {
            var sample = new Color(raster[at], raster[at + 1], raster[at + 2], raster[at + 3]);
            return decodeSrgb ? sample.SrgbToLinear() : sample;
        }
        int top = y * width * 4;
        var color = Read(pixels, top + x * 4, srgb);
        if (tx <= .000001f && ty <= .000001f) return color;
        int right = Math.Min(width - 1, x + 1) * 4, bottom = Math.Min(height - 1, y + 1) * width * 4;
        static Color Premultiply(Color value) => new(value.R * value.A, value.G * value.A, value.B * value.A, value.A);
        var blended = Premultiply(color).Lerp(Premultiply(Read(pixels, top + right, srgb)), tx)
            .Lerp(Premultiply(Read(pixels, bottom + x * 4, srgb))
                .Lerp(Premultiply(Read(pixels, bottom + right, srgb)), tx), ty);
        return blended.A > .000001f ? new Color(blended.R / blended.A, blended.G / blended.A, blended.B / blended.A, blended.A)
            : Colors.Transparent;
    }

    public Image opacity(Image source, float amount)
    {
        byte[] bytes = FloatRaster(source);
        var pixels = MemoryMarshal.Cast<byte, float>(bytes.AsSpan());
        for (int i = 3; i < pixels.Length; i += 4) pixels[i] *= amount;
        return Image.CreateFromData(source.GetWidth(), source.GetHeight(), false, Image.Format.Rgbaf, bytes);
    }

    public Image shape(Vector2I size, string kind, Color color, Vector2[] points)
    {
        int width = Math.Clamp(size.X, 1, 4096), height = Math.Clamp(size.Y, 1, 4096);
        byte[] pixels = new byte[checked(width * height * 4)];
        for (int y = 0; y < height; y++) for (int x = 0; x < width; x++)
        {
            bool inside = true;
            if (kind == "ellipse")
            {
                float dx = (x + .5f) / width * 2 - 1, dy = (y + .5f) / height * 2 - 1;
                inside = dx * dx + dy * dy <= 1;
            }
            else if (kind == "triangle") inside = y >= MathF.Abs(x - width * .5f) * height / Math.Max(1, width * .5f);
            else if (kind == "polygon") inside = points.Length >= 3 && Geometry2D.IsPointInPolygon(new Vector2(x + .5f, y + .5f), points);
            if (!inside) continue;
            int index = (y * width + x) * 4;
            pixels[index] = (byte)color.R8; pixels[index + 1] = (byte)color.G8; pixels[index + 2] = (byte)color.B8; pixels[index + 3] = (byte)color.A8;
        }
        return Image.CreateFromData(width, height, false, Image.Format.Rgba8, pixels);
    }

    public Color composite_pixel(Color background, Color foreground, int mode)
    {
        if (mode == (int)CompositeLayer.Blend.Crossfade) return Crossfade(background, foreground, 1);
        if (mode == 1) return composite_pixel(foreground, background, 0);
        float ab = Math.Clamp(background.A, 0, 1), af = Math.Clamp(foreground.A, 0, 1);
        var cb = new Godot.Vector3(background.R, background.G, background.B);
        var cf = new Godot.Vector3(foreground.R, foreground.G, foreground.B);
        if (mode == 2) { float a = af * ab; return new Color(cf.X, cf.Y, cf.Z, a); }
        if (mode == 3) return new Color(cf.X, cf.Y, cf.Z, af * (1 - ab));
        if (mode == 4)
        {
            var color = ab > .000001f ? (cf * af * ab + cb * ab * (1 - af)) / ab : Godot.Vector3.Zero;
            return new Color(color.X, color.Y, color.Z, ab);
        }
        var blend = mode switch
        {
            5 => cf + cb, 6 => cb - cf, 7 => cf * cb,
            8 => Godot.Vector3.One - (Godot.Vector3.One - cf) * (Godot.Vector3.One - cb),
            9 => (cf - cb).Abs(),
            10 => new Godot.Vector3(Math.Min(cf.X, cb.X), Math.Min(cf.Y, cb.Y), Math.Min(cf.Z, cb.Z)),
            11 => new Godot.Vector3(Math.Max(cf.X, cb.X), Math.Max(cf.Y, cb.Y), Math.Max(cf.Z, cb.Z)),
            _ => cf
        };
        float alpha = af + ab * (1 - af);
        var premultiplied = mode == 0 ? cf * af + cb * ab * (1 - af)
            : cf * af * (1 - ab) + cb * ab * (1 - af) + blend * af * ab;
        var rgb = alpha > .000001f ? premultiplied / alpha : Godot.Vector3.Zero;
        return new Color(rgb.X, rgb.Y, rgb.Z, alpha);
    }

    public Image blend(Image backdrop, Image source, int mode, float opacity, Image? matte, bool sourceIsSrgb)
    {
        byte[] bytes = FloatRaster(backdrop);
        var pixels = MemoryMarshal.Cast<byte, float>(bytes.AsSpan());
        var foreground = MemoryMarshal.Cast<byte, float>(FloatRaster(source).AsSpan());
        var mask = matte != null && !matte.IsEmpty()
            ? MemoryMarshal.Cast<byte, float>(FloatRaster(matte).AsSpan()) : default;
        int width = backdrop.GetWidth(), height = backdrop.GetHeight();
        int inputWidth = source.GetWidth(), inputHeight = source.GetHeight();
        int maskWidth = matte?.GetWidth() ?? 0, maskHeight = matte?.GetHeight() ?? 0;
        opacity = Math.Clamp(opacity, 0, 1);
        for (int y = 0; y < height; y++) for (int x = 0; x < width; x++)
        {
            int index = (y * width + x) * 4;
            Color front = Colors.Transparent;
            if (x < inputWidth && y < inputHeight)
            {
                int fi = (y * inputWidth + x) * 4;
                front = new Color(foreground[fi], foreground[fi + 1], foreground[fi + 2], foreground[fi + 3]);
                if (sourceIsSrgb) front = front.SrgbToLinear();
            }
            float weight = opacity;
            if (!mask.IsEmpty)
            {
                if (x >= maskWidth || y >= maskHeight) weight = 0;
                else
                {
                    int mi = (y * maskWidth + x) * 4;
                    float coverage = mask[mi + 3] * (mask[mi] * .2126f + mask[mi + 1] * .7152f + mask[mi + 2] * .0722f);
                    weight *= float.IsFinite(coverage) ? Math.Clamp(coverage, 0, 1) : 0;
                }
            }
            var back = new Color(pixels[index], pixels[index + 1], pixels[index + 2], pixels[index + 3]);
            Color result;
            if (mode == (int)CompositeLayer.Blend.Crossfade) result = Crossfade(back, front, weight);
            else
            {
                front.A *= weight;
                result = composite_pixel(back, front, mode);
            }
            pixels[index] = result.R; pixels[index + 1] = result.G; pixels[index + 2] = result.B; pixels[index + 3] = result.A;
        }
        return Image.CreateFromData(width, height, false, Image.Format.Rgbaf, bytes);
    }

    private static Color Crossfade(Color backdrop, Color foreground, float weight)
    {
        float back = Math.Clamp(backdrop.A, 0, 1) * (1 - weight);
        float front = Math.Clamp(foreground.A, 0, 1) * weight;
        float alpha = back + front;
        if (alpha <= 1e-6f) return Colors.Transparent;
        return new Color((backdrop.R * back + foreground.R * front) / alpha,
            (backdrop.G * back + foreground.G * front) / alpha,
            (backdrop.B * back + foreground.B * front) / alpha, alpha);
    }

    public Image alpha_extract(Image source, int width, int height) =>
        ExtractMatte(source, width, height, 0, false, false);

    internal Image ExtractMatte(Image source, int width, int height, int channel, bool srgb, bool premultiplied)
    {
        var input = MemoryMarshal.Cast<byte, float>(FloatRaster(source).AsSpan());
        byte[] bytes = new byte[checked(width * height * 4 * sizeof(float))];
        var output = MemoryMarshal.Cast<byte, float>(bytes.AsSpan());
        int sourceWidth = source.GetWidth(), sourceHeight = source.GetHeight();
        for (int y = 0; y < height; y++) for (int x = 0; x < width; x++)
        {
            int index = (y * width + x) * 4;
            float alpha = 0;
            if (x < sourceWidth && y < sourceHeight)
            {
                int p = (y * sourceWidth + x) * 4;
                float coverage = Unit(input[p + 3]);
                alpha = coverage;
                if (coverage > 0 && channel is >= 1 and <= 4)
                {
                    float divisor = premultiplied ? coverage : 1;
                    var rgb = new Color(input[p] / divisor, input[p + 1] / divisor, input[p + 2] / divisor);
                    if (srgb) rgb = rgb.SrgbToLinear();
                    alpha = Unit(channel switch
                    {
                        2 => rgb.R, 3 => rgb.G, 4 => rgb.B, _ => rgb.Luminance
                    }) * coverage;
                }
            }
            output[index] = output[index + 1] = output[index + 2] = alpha; output[index + 3] = 1;
        }
        return Image.CreateFromData(width, height, false, Image.Format.Rgbaf, bytes);

        static float Unit(float value) => float.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;
    }

    public Image apply_matte(Image source, Image matte) => ApplyMatte(source, matte, replace: false);

    internal Image ApplyMatte(Image source, Image matte, bool replace, Color? background = null, float cleanup = 0, bool mattePremultiplied = false)
    {
        float[] pixels = ReadPixels(source, out var image, out var bytes);
        float[] mask = ReadPixels(matte, out var maskImage, out _);
        int width = image.GetWidth(), maskWidth = maskImage.GetWidth();
        var plate = background?.SrgbToLinear() ?? Colors.Black;
        bool cleanEdges = background.HasValue && float.IsFinite(cleanup) && cleanup > 0 &&
            float.IsFinite(plate.R) && float.IsFinite(plate.G) && float.IsFinite(plate.B);
        float strength = cleanEdges ? Math.Clamp(cleanup, 0, 1) : 0;
        for (int y = 0; y < image.GetHeight(); y++) for (int x = 0; x < width; x++)
        {
            int index = (y * width + x) * 4;
            int mi = (y * maskWidth + x) * 4;
            float coverage = x < maskWidth && y < maskImage.GetHeight() ? mask[mi] * (mattePremultiplied ? 1 : mask[mi + 3]) : 0;
            coverage = float.IsFinite(coverage) ? Math.Clamp(coverage, 0, 1) : 0;
            if (cleanEdges && coverage is > .01f and < 1 && pixels[index + 3] > 0)
            {
                // Estimate how much of the sampled background remains in the
                // original edge. Dampen the correction near transparent pixels.
                float gain = (1 - coverage) / Math.Max(.15f, coverage) *
                    Mathf.SmoothStep(.01f, .2f, coverage) * strength;
                for (int channel = 0; channel < 3; channel++)
                {
                    float original = pixels[index + channel];
                    float restored = original + (original - plate[channel]) * gain;
                    pixels[index + channel] = Math.Max(Math.Min(0, original), restored);
                }
            }
            pixels[index + 3] = replace ? Math.Clamp(coverage, 0, 1) : pixels[index + 3] * coverage;
        }
        using (maskImage)
        using (image) return WritePixels(image, bytes, pixels);
    }

    public Image mix_adjustment(Image source, Image adjusted, float opacity, Image? matte)
    {
        byte[] bytes = FloatRaster(source);
        var pixels = MemoryMarshal.Cast<byte, float>(bytes.AsSpan());
        var changed = MemoryMarshal.Cast<byte, float>(FloatRaster(adjusted).AsSpan());
        var mask = matte != null && !matte.IsEmpty()
            ? MemoryMarshal.Cast<byte, float>(FloatRaster(matte).AsSpan()) : default;
        int width = source.GetWidth(), height = source.GetHeight();
        int maskWidth = matte?.GetWidth() ?? 0, maskHeight = matte?.GetHeight() ?? 0;
        opacity = Math.Clamp(opacity, 0, 1);
        for (int y = 0; y < height; y++) for (int x = 0; x < width; x++)
        {
            int index = (y * width + x) * 4; float weight = opacity;
            if (!mask.IsEmpty)
            {
                if (x >= maskWidth || y >= maskHeight) weight = 0;
                else
                {
                    int mi = (y * maskWidth + x) * 4;
                    weight *= Math.Clamp(mask[mi + 3] * (mask[mi] * .2126f + mask[mi + 1] * .7152f + mask[mi + 2] * .0722f), 0, 1);
                }
            }
            if (!(weight > 0)) continue;
            float originalCoverage = pixels[index + 3] * (1 - weight);
            float changedCoverage = changed[index + 3] * weight;
            float combined = originalCoverage + changedCoverage;
            for (int component = 0; component < 3; component++)
                pixels[index + component] = combined > 1e-7f
                    ? (pixels[index + component] * originalCoverage + changed[index + component] * changedCoverage) / combined
                    : 0;
            pixels[index + 3] = combined;
        }
        return Image.CreateFromData(width, height, false, Image.Format.Rgbaf, bytes);
    }

    private static float Number(Godot.Collections.Dictionary settings, string key, float fallback)
    {
        if (!settings.TryGetValue(key, out Variant value) ||
            value.VariantType is not (Variant.Type.Int or Variant.Type.Float)) return fallback;
        double number = value.AsDouble();
        return double.IsFinite(number) && number >= -float.MaxValue && number <= float.MaxValue ? (float)number : fallback;
    }

    private static float[] ReadPixels(Image source, out Image image, out byte[] bytes)
    {
        image = (Image)source.Duplicate();
        if (image.HasMipmaps()) image.ClearMipmaps();
        image.Convert(Image.Format.Rgbaf); bytes = image.GetData();
        var pixels = new float[bytes.Length / sizeof(float)]; Buffer.BlockCopy(bytes, 0, pixels, 0, bytes.Length); return pixels;
    }

    private static byte[] FloatRaster(Image source)
    {
        if (source.GetFormat() == Image.Format.Rgbaf && !source.HasMipmaps()) return source.GetData();
        using var image = (Image)source.Duplicate();
        if (image.HasMipmaps()) image.ClearMipmaps();
        image.Convert(Image.Format.Rgbaf);
        return image.GetData();
    }

    private static Image WritePixels(Image image, byte[] bytes, float[] pixels)
    {
        Buffer.BlockCopy(pixels, 0, bytes, 0, bytes.Length);
        return Image.CreateFromData(image.GetWidth(), image.GetHeight(), false, Image.Format.Rgbaf, bytes);
    }

    public float curve_sample(Godot.Collections.Array points, float value)
    {
        if (points.Count < 2) return value;
        var sorted = new Godot.Vector2[points.Count];
        for (int i = 0; i < points.Count; i++) sorted[i] = points[i].AsVector2();
        Array.Sort(sorted, (a, b) => a.X.CompareTo(b.X));
        return SampleSorted(sorted, value);
    }

    private static float SampleSorted(Godot.Vector2[] points, float value)
    {
        if (points.Length < 2) return value;
        if (value <= points[0].X) return points[0].Y;
        for (int i = 1; i < points.Length; i++)
        {
            if (value > points[i].X) continue;
            float width = points[i].X - points[i - 1].X;
            if (width <= 0.000001f) return points[i].Y;
            return Mathf.Lerp(points[i - 1].Y, points[i].Y, (value - points[i - 1].X) / width);
        }
        return points[^1].Y;
    }

    public Image grade(Image source, Godot.Collections.Dictionary settings) => Grade(source, settings, null);

    internal Image Grade(Image source, Godot.Collections.Dictionary settings, Image? matte)
    {
        int width = source.GetWidth(), height = source.GetHeight();
        byte[] bytes = FloatRaster(source);
        var pixels = MemoryMarshal.Cast<byte, float>(bytes.AsSpan());
        Span<float> mask = default;
        if (matte != null && !matte.IsEmpty())
        {
            using var fitted = matte.GetSize() == source.GetSize() ? null : (Image)matte.Duplicate();
            fitted?.Resize(width, height, Image.Interpolation.Bilinear);
            mask = MemoryMarshal.Cast<byte, float>(FloatRaster(fitted ?? matte).AsSpan());
        }
        float gain = MathF.Pow(2f, Number(settings, "exposure", 0));
        var tone = CompositeToneGrade.Read(settings);
        var colorGain = WhiteBalance(settings) * (gain * tone.InputScale);
        var levelOffset = Vector3.One * tone.Lift - colorGain * tone.InputBlack;
        bool tonalColor = tone.HasBias;
        float brightness = Number(settings, "brightness", 0), contrast = Number(settings, "contrast", 1);
        float saturation = Number(settings, "saturation", 1), temperature = Number(settings, "temperature", 0), tint = Number(settings, "tint", 0);
        float pivot = Math.Clamp(Number(settings, "contrast_pivot", .18f), 0, 1);
        float vibrance = Math.Clamp(Number(settings, "vibrance", 0), -1, 1);
        float hue = Math.Clamp(Number(settings, "hue_rotation", 0), -180, 180);
        float cosine = MathF.Cos(Mathf.DegToRad(hue)), sine = MathF.Sin(Mathf.DegToRad(hue));
        float gamma = Math.Clamp(Number(settings, "gamma", 1), .1f, 5);
        float gammaExponent = 1 / gamma;
        float luminanceOffset = Number(settings, "luminance", 0);
        var range = CompositeGradeRange.Read(settings);
        using var curves = settings.TryGetValue("curves", out var curveValue) ? curveValue.AsGodotDictionary() : new Godot.Collections.Dictionary();
        string[] names = { "master", "red", "green", "blue", "luminance", "alpha", "hue_saturation" };
        var channels = new Godot.Vector2[names.Length][];
        for (int channel = 0; channel < names.Length; channel++)
        {
            using var points = curves.TryGetValue(names[channel], out var value) ? value.AsGodotArray() : new Godot.Collections.Array();
            channels[channel] = new Godot.Vector2[points.Count];
            for (int i = 0; i < points.Count; i++) channels[channel][i] = points[i].AsVector2();
            Array.Sort(channels[channel], (a, b) => a.X.CompareTo(b.X));
        }
        for (int i = 0; i < pixels.Length; i += 4)
        {
            float weight = range.Mode == 0 ? 1 : range.Coverage(pixels[i], pixels[i + 1], pixels[i + 2]);
            if (!mask.IsEmpty)
                weight *= Math.Clamp(mask[i + 3] * (mask[i] * .2126f + mask[i + 1] * .7152f + mask[i + 2] * .0722f), 0, 1);
            if (!(weight > 0)) continue;
            float r = pixels[i] * colorGain.X + levelOffset.X + brightness + temperature * .1f - tint * .03f;
            float g = pixels[i + 1] * colorGain.Y + levelOffset.Y + brightness + tint * .05f;
            float b = pixels[i + 2] * colorGain.Z + levelOffset.Z + brightness - temperature * .1f - tint * .03f;
            r = (r - pivot) * contrast + pivot; g = (g - pivot) * contrast + pivot; b = (b - pivot) * contrast + pivot;
            float luminance = r * .2126f + g * .7152f + b * .0722f;
            if (tonalColor && float.IsFinite(luminance))
            {
                var bias = tone.Bias(Math.Clamp(luminance, 0, 1));
                r += bias.X; g += bias.Y; b += bias.Z;
                luminance = r * .2126f + g * .7152f + b * .0722f;
            }
            float colorStrength = saturation;
            if (channels[6].Length >= 2 && GradeHue(r, g, b) is { } hueAt)
                colorStrength *= 2 * SampleSorted(channels[6], hueAt);
            if (vibrance != 0)
            {
                float peak = Math.Max(r, Math.Max(g, b));
                float muted = peak <= .000001f ? 0 : Math.Clamp(Math.Min(r, Math.Min(g, b)) / peak, 0, 1);
                colorStrength *= 1 + vibrance * muted;
            }
            r = luminance + (r - luminance) * colorStrength;
            g = luminance + (g - luminance) * colorStrength;
            b = luminance + (b - luminance) * colorStrength;
            if (hue != 0)
            {
                // Rotate chroma around the neutral axis while retaining Rec. 709 luminance.
                const float redScale = 2 * (1 - .2126f), blueScale = 2 * (1 - .0722f);
                float u = (b - luminance) / blueScale, v = (r - luminance) / redScale;
                b = luminance + blueScale * (u * cosine - v * sine);
                r = luminance + redScale * (u * sine + v * cosine);
                g = (luminance - .2126f * r - .0722f * b) / .7152f;
            }
            if (gamma != 1)
            {
                r = MathF.CopySign(MathF.Pow(Math.Abs(r), gammaExponent), r);
                g = MathF.CopySign(MathF.Pow(Math.Abs(g), gammaExponent), g);
                b = MathF.CopySign(MathF.Pow(Math.Abs(b), gammaExponent), b);
            }
            r += luminanceOffset;
            g += luminanceOffset;
            b += luminanceOffset;
            if (channels[4].Length >= 2)
            {
                float luma = r * .2126f + g * .7152f + b * .0722f;
                float delta = GradeCurve(channels[4], luma) - luma;
                r += delta; g += delta; b += delta;
            }
            if (channels[5].Length >= 2 && float.IsFinite(pixels[i + 3]))
            {
                float originalAlpha = Math.Clamp(pixels[i + 3], 0, 1);
                float changedAlpha = Math.Clamp(SampleSorted(channels[5], originalAlpha), 0, 1);
                float mixedAlpha = Mathf.Lerp(originalAlpha, changedAlpha, weight);
                pixels[i + 3] = mixedAlpha;
                weight = mixedAlpha > 1e-7f ? changedAlpha * weight / mixedAlpha : 0;
            }
            float gradedRed = GradeCurve(channels[1], GradeCurve(channels[0], r));
            float gradedGreen = GradeCurve(channels[2], GradeCurve(channels[0], g));
            float gradedBlue = GradeCurve(channels[3], GradeCurve(channels[0], b));
            pixels[i] = weight == 1 ? gradedRed : Mathf.Lerp(pixels[i], gradedRed, weight);
            pixels[i + 1] = weight == 1 ? gradedGreen : Mathf.Lerp(pixels[i + 1], gradedGreen, weight);
            pixels[i + 2] = weight == 1 ? gradedBlue : Mathf.Lerp(pixels[i + 2], gradedBlue, weight);
        }
        return Image.CreateFromData(width, height, false, Image.Format.Rgbaf, bytes);
    }

    private static float? GradeHue(float r, float g, float b)
    {
        float high = Math.Max(r, Math.Max(g, b)), low = Math.Min(r, Math.Min(g, b));
        float delta = high - low;
        if (!float.IsFinite(delta) || delta <= 1e-6f) return null;
        float hue = (high == r ? (g - b) / delta : high == g ? 2 + (b - r) / delta : 4 + (r - g) / delta) / 6;
        return hue < 0 ? hue + 1 : hue;
    }

    private static float GradeCurve(Godot.Vector2[] points, float value)
    {
        if (points.Length < 2 || !float.IsFinite(value)) return value;
        // Continue the input values outside the curve domain while keeping the endpoint's offset.
        if (value < points[0].X) return value + (points[0].Y - points[0].X);
        if (value > points[^1].X) return value + (points[^1].Y - points[^1].X);
        return SampleSorted(points, value);
    }

    private static Vector3 WhiteBalance(Godot.Collections.Dictionary settings)
    {
        if (!settings.TryGetValue("white_reference", out var raw) || raw.VariantType != Variant.Type.Color) return Vector3.One;
        var color = raw.AsColor().SrgbToLinear();
        var sample = new Vector3(color.R, color.G, color.B);
        if (!sample.IsFinite() || Math.Min(sample.X, Math.Min(sample.Y, sample.Z)) < .002f) return Vector3.One;
        if (sample.X == sample.Y && sample.Y == sample.Z) return Vector3.One;
        float luminance = sample.Dot(new Vector3(.2126f, .7152f, .0722f));
        if (!float.IsFinite(luminance)) return Vector3.One;
        var gains = (Vector3.One * luminance / sample).Clamp(Vector3.One * .125f, Vector3.One * 8);
        float mix = Number(settings, "white_amount", 1);
        return float.IsFinite(mix) ? Vector3.One.Lerp(gains, Math.Clamp(mix, 0, 1)) : Vector3.One;
    }

    public Image chroma_key(Image source, Godot.Collections.Dictionary settings)
        => ChromaKey(source, settings, null, null);

    internal enum KeyView { Color, Distance, Spill, Uncertainty }
    internal const string ChromaSamples = "key_samples";
    internal const int MaximumChromaSamples = 8;
    private readonly record struct KeySample(Vector3 Color, Vector3 Hue, Vector3 SpillDirection, float Peak, int Primary)
    {
        internal static KeySample From(Vector3 color)
        {
            float peak = Math.Max(.00001f, Math.Max(color.X, Math.Max(color.Y, color.Z)));
            var hue = color / peak;
            int primary = hue.X > hue.Y && hue.X > hue.Z ? 0 : hue.Y > hue.Z ? 1 : 2;
            if (hue[primary] - Math.Max(hue[(primary + 1) % 3], hue[(primary + 2) % 3]) < .2f) primary = -1;
            return new(color, hue, (hue - Vector3.One * ((hue.X + hue.Y + hue.Z) / 3)).Normalized(), peak, primary);
        }

        internal float Distance(Vector3 color, Vector3 hue, float peak, float lumaWeight, float chromaWeight) =>
            SpillDirection.IsZeroApprox() ? color.DistanceTo(Color)
                : hue.DistanceTo(Hue) * chromaWeight + Math.Abs(peak - Peak) * lumaWeight;

        internal float SpillConfidence(Vector3 color, float peak, float dominance, float distance,
            float keyBoundary, float spillRange)
        {
            float match = 1 - Mathf.SmoothStep(keyBoundary, keyBoundary + spillRange, distance);
            if (match >= 1 || Primary < 0 || dominance <= 0) return match;
            float competing = Math.Max(color[(Primary + 1) % 3], color[(Primary + 2) % 3]);
            float excess = (color[Primary] - competing) / peak;
            if (excess <= 0) return match;
            // Mixed hair pixels can be far from the screen sample in saturation and brightness,
            // while the dominant color still points toward the screen in opponent color space.
            var chroma = color - Vector3.One * ((color.X + color.Y + color.Z) / 3);
            float angleDistance = 1 - Math.Clamp(dominance / Math.Max(.00001f, chroma.Length()), 0, 1);
            float hueMatch = 1 - Mathf.SmoothStep(.1f, .1f + spillRange, angleDistance);
            return Math.Max(match, hueMatch * Mathf.SmoothStep(0, .12f, excess));
        }
    }

    internal Image ChromaKey(Image source, Godot.Collections.Dictionary settings, Image? exclude, Image? protect,
        KeyView view = KeyView.Color, float rasterScale = 1)
    {
        byte[] bytes = FloatRaster(source);
        var pixels = MemoryMarshal.Cast<byte, float>(bytes.AsSpan());
        var extent = source.GetSize();
        Color key = settings.TryGetValue("key_color", out var value) ? value.AsColor() : new Color(0, 1, 0, 1);
        key = key.SrgbToLinear();
        float tolerance = Math.Clamp(Number(settings, "tolerance", .2f), 0, 2), softness = Math.Max(.0001f, Number(settings, "softness", .1f));
        float luma = Math.Clamp(Number(settings, "brightness_sensitivity", .15f), 0, 1);
        float chroma = Math.Clamp(Number(settings, "chroma_sensitivity", 1f), 0, 2);
        float spill = !settings.TryGetValue("despill_enabled", out var enabled) || enabled.AsBool()
            ? Math.Clamp(Number(settings, "spill", .5f), 0, 1) : 0;
        float spillRange = Math.Clamp(Number(settings, "spill_range", .45f), .01f, 2);
        float edgeOnly = Math.Clamp(Number(settings, "spill_edge_weight", 0), 0, 1);
        float protectWarm = Math.Clamp(Number(settings, "spill_protect_warm", 0), 0, 1);
        float tintMix = Math.Clamp(Number(settings, "spill_tint_mix", 0), 0, 1);
        var tint = settings.GetValueOrDefault("spill_tint", Colors.White).AsColor().SrgbToLinear();
        var replacement = new Vector3(tint.R, tint.G, tint.B) * tintMix;
        float[]? Coverage(Image? sourceMask)
        {
            if (sourceMask == null || sourceMask.IsEmpty()) return null;
            using var aligned = sourceMask.GetSize() != extent ? (Image)sourceMask.Duplicate() : null;
            aligned?.Resize(extent.X, extent.Y, Image.Interpolation.Bilinear);
            return CompositingEvaluator.ReadTemporalCoverage(aligned ?? sourceMask);
        }
        var holes = Coverage(exclude);
        var core = Coverage(protect);
        float expansion = Number(settings, "matte_expansion", 0);
        int radius = view == KeyView.Color && float.IsFinite(expansion) && float.IsFinite(rasterScale)
            ? Mathf.RoundToInt(Math.Clamp(expansion * rasterScale, -64, 64)) : 0;
        float feather = Number(settings, "matte_feather", 0);
        int soften = view == KeyView.Color && float.IsFinite(feather) && float.IsFinite(rasterScale)
            ? Mathf.RoundToInt(Math.Clamp(feather * rasterScale, 0, 64)) : 0;
        float[]? matte = radius == 0 && soften == 0 ? null : new float[pixels.Length / 4];
        float floor = Math.Clamp(Number(settings, "matte_black", 0), 0, .99f);
        float ceiling = Math.Clamp(Number(settings, "matte_white", 1), floor + .001f, 1);
        bool constrain = settings.GetValueOrDefault("limit_key_range", false).AsBool();
        float lowLuma = Math.Clamp(Number(settings, "key_luma_low", 0), 0, 1);
        float highLuma = Math.Clamp(Number(settings, "key_luma_high", 1), lowLuma, 1);
        float minimumChroma = Math.Clamp(Number(settings, "key_min_chroma", 0), 0, 1);
        float rangeTransition = Math.Clamp(Number(settings, "key_range_softness", .04f), .001f, .25f);
        var keyRgb = new Vector3(key.R, key.G, key.B);
        if (settings.TryGetValue("adapt_screen", out var adapt) && adapt.AsBool())
            keyRgb = AdaptScreenColor(pixels, extent, settings, keyRgb, holes, core);
        Span<KeySample> keys = stackalloc KeySample[MaximumChromaSamples];
        int count = 1;
        keys[0] = KeySample.From(keyRgb);
        if (settings.TryGetValue(ChromaSamples, out var extra) && extra.VariantType == Variant.Type.PackedColorArray)
            foreach (var color in extra.AsColorArray())
            {
                var linear = color.SrgbToLinear();
                var sample = new Vector3(linear.R, linear.G, linear.B);
                if (!sample.IsFinite()) continue;
                keys[count++] = KeySample.From(sample);
                if (count >= keys.Length) break;
            }
        for (int i = 0; i < pixels.Length; i += 4)
        {
            int pixel = i / 4;
            // Hidden RGB must not seed expansion or feathering into visible pixels.
            if (view == KeyView.Color && pixels[i + 3] <= 0) continue;
            var rgb = new Vector3(pixels[i], pixels[i + 1], pixels[i + 2]);
            float peak = Math.Max(.00001f, Math.Max(rgb.X, Math.Max(rgb.Y, rgb.Z)));
            var hue = rgb / peak;
            float distance = keys[0].Distance(rgb, hue, peak, luma, chroma);
            int nearest = 0;
            for (int index = 1; index < count; index++)
            {
                float candidate = keys[index].Distance(rgb, hue, peak, luma, chroma);
                if (candidate >= distance) continue;
                distance = candidate;
                nearest = index;
            }
            var direction = keys[nearest].SpillDirection;
            float alpha = Mathf.SmoothStep(tolerance, tolerance + softness, distance);
            alpha = Math.Clamp((alpha - floor) / (ceiling - floor), 0, 1);
            float range = 1;
            if (constrain)
            {
                float light = rgb.Dot(new Vector3(.2126f, .7152f, .0722f));
                float saturation = Math.Clamp(1 - Math.Min(hue.X, Math.Min(hue.Y, hue.Z)), 0, 1);
                if (lowLuma > 0) range *= Mathf.SmoothStep(lowLuma - rangeTransition, lowLuma, light);
                if (highLuma < 1) range *= 1 - Mathf.SmoothStep(highLuma, highLuma + rangeTransition, light);
                if (minimumChroma > 0) range *= Mathf.SmoothStep(minimumChroma - rangeTransition, minimumChroma, saturation);
                alpha = Mathf.Lerp(1, alpha, range);
            }
            float keep = core?[pixel] ?? 0;
            float available = 1 - (holes?[pixel] ?? 0);
            float dominance = Math.Max(0, rgb.Dot(direction));
            float boundary = 4 * alpha * (1 - alpha);
            float spillWeight = spill > 0 ? keys[nearest].SpillConfidence(rgb, peak, dominance, distance,
                tolerance + softness, spillRange) * (1 - keep) * range : 0;
            spillWeight *= Mathf.Lerp(1, boundary, edgeOnly);
            if (protectWarm > 0)
            {
                float warm = Mathf.SmoothStep(.02f, .24f, hue.X - hue.Z) * (1 - Mathf.SmoothStep(.02f, .24f, hue.Y - hue.X));
                spillWeight *= 1 - warm * protectWarm;
            }
            if (view != KeyView.Color)
            {
                float diagnosticValue = view switch
                {
                    KeyView.Distance => Mathf.Clamp(distance / Math.Max(.05f, tolerance + softness), 0, 1),
                    KeyView.Uncertainty => boundary * (1 - keep) * available * pixels[i + 3],
                    _ => Mathf.Clamp(dominance * spillWeight * spill, 0, 1)
                };
                pixels[i] = pixels[i + 1] = pixels[i + 2] = float.IsFinite(diagnosticValue) ? diagnosticValue : 0;
                pixels[i + 3] = 1;
                continue;
            }
            if (matte == null) pixels[i + 3] *= Math.Max(keep, alpha) * available;
            else matte[pixel] = alpha;
            if (dominance <= 0 || spillWeight <= 0 || spill <= 0) continue;
            var adjusted = (rgb + (replacement - direction) * (dominance * spillWeight * spill)).Max(Vector3.Zero);
            pixels[i] = adjusted.X;
            pixels[i + 1] = adjusted.Y;
            pixels[i + 2] = adjusted.Z;
        }
        if (matte != null)
        {
            if (radius != 0) CompositingEvaluator.FilterMatte(matte, extent, Math.Abs(radius), radius > 0 ? 2 : 3);
            if (soften > 0)
            {
                int passes = Math.Clamp((int)Number(settings, "matte_feather_passes", 1), 1, 3);
                int passRadius = Math.Max(1, (int)Math.Round(soften / Math.Sqrt(passes)));
                float detail = Math.Clamp(Number(settings, "matte_keep_detail", 0), 0, 1);
                var scratch = new float[matte.Length];
                for (int pass = 0; pass < passes; pass++)
                    CompositingEvaluator.FilterMatte(matte, extent, passRadius, 1, normalizeEdges: true,
                        preserveDetail: detail, scratch: scratch);
            }
            for (int i = 0; i < pixels.Length; i += 4)
                pixels[i + 3] *= Math.Max(core?[i / 4] ?? 0, matte[i / 4]) * (1 - (holes?[i / 4] ?? 0));
        }
        return Image.CreateFromData(extent.X, extent.Y, false, Image.Format.Rgbaf, bytes);
    }

    private static Vector3 AdaptScreenColor(ReadOnlySpan<float> pixels, Vector2I size, Godot.Collections.Dictionary settings,
        Vector3 seed, float[]? holes, float[]? core)
    {
        float amount = Math.Clamp(Number(settings, "screen_mix", .65f), 0, 1);
        if (amount <= 0 || !seed.IsFinite()) return seed;
        float peak = Math.Max(seed.X, Math.Max(seed.Y, seed.Z));
        if (peak < .00001f) return seed;
        var initialHue = seed / peak;
        if (initialHue.DistanceTo(Vector3.One) < .12f) return seed;
        float left = Math.Clamp(Number(settings, "screen_x", .02f), 0, 1);
        float top = Math.Clamp(Number(settings, "screen_y", .02f), 0, 1);
        float right = Math.Min(1, left + Math.Clamp(Number(settings, "screen_w", .22f), .01f, 1));
        float bottom = Math.Min(1, top + Math.Clamp(Number(settings, "screen_h", .2f), .01f, 1));
        var red = new float[256];
        var green = new float[256];
        var blue = new float[256];
        int count = 0;
        float hueLimit = Math.Clamp(Number(settings, "screen_hue_limit", .35f), .05f, .75f);
        for (int y = 0; y < 16; y++)
        for (int x = 0; x < 16; x++)
        {
            int px = Math.Min(size.X - 1, (int)(Mathf.Lerp(left, right, (x + .5f) / 16) * size.X));
            int py = Math.Min(size.Y - 1, (int)(Mathf.Lerp(top, bottom, (y + .5f) / 16) * size.Y));
            int p = (py * size.X + px) * 4;
            if (pixels[p + 3] < .5f || (holes?[p / 4] ?? 0) > .25f || (core?[p / 4] ?? 0) > .25f) continue;
            var candidate = new Vector3(pixels[p], pixels[p + 1], pixels[p + 2]);
            float brightest = Math.Max(candidate.X, Math.Max(candidate.Y, candidate.Z));
            if (!candidate.IsFinite() || brightest < .01f || (candidate / brightest).DistanceTo(initialHue) > hueLimit) continue;
            red[count] = candidate.X;
            green[count] = candidate.Y;
            blue[count] = candidate.Z;
            count++;
        }
        if (count < 12) return seed;
        Array.Sort(red, 0, count);
        Array.Sort(green, 0, count);
        Array.Sort(blue, 0, count);
        int middle = count / 2;
        return seed.Lerp(new Vector3(red[middle], green[middle], blue[middle]), amount);
    }

    public Image luma_key(Image source, Godot.Collections.Dictionary settings)
    {
        float[] pixels = ReadPixels(source, out var image, out var bytes);
        float low = Math.Clamp(Number(settings, "low", .1f), 0, 1), high = Math.Clamp(Number(settings, "high", .9f), 0, 1);
        if (high < low) (low, high) = (high, low);
        float softness = Math.Max(.0001f, Number(settings, "softness", .05f));
        bool invert = settings.TryGetValue("invert", out var value) && value.AsBool();
        for (int i = 0; i < pixels.Length; i += 4)
        {
            float luma = Math.Clamp(pixels[i] * .2126f + pixels[i + 1] * .7152f + pixels[i + 2] * .0722f, 0, 1);
            float matte = Mathf.SmoothStep(low - softness, low + softness, luma) * (1 - Mathf.SmoothStep(high - softness, high + softness, luma));
            pixels[i + 3] *= invert ? 1 - matte : matte;
        }
        return WritePixels(image, bytes, pixels);
    }

    public Image blur(Image source, int radius)
    {
        radius = Math.Clamp(radius, 0, 32);
        if (radius == 0)
        {
            var copy = (Image)source.Duplicate();
            if (copy.HasMipmaps()) copy.ClearMipmaps();
            copy.Convert(Image.Format.Rgbaf);
            return copy;
        }
        int width = source.GetWidth(), height = source.GetHeight();
        byte[] bytes = FloatRaster(source);
        var pixels = MemoryMarshal.Cast<byte, float>(bytes.AsSpan());
        var horizontal = new Vector4[checked(width * height)];
        static Vector4 Read(ReadOnlySpan<float> pixels, int index)
        {
            float alpha = float.IsFinite(pixels[index + 3]) ? Math.Clamp(pixels[index + 3], 0, 1) : 0;
            float red = float.IsFinite(pixels[index]) ? pixels[index] : 0;
            float green = float.IsFinite(pixels[index + 1]) ? pixels[index + 1] : 0;
            float blue = float.IsFinite(pixels[index + 2]) ? pixels[index + 2] : 0;
            return new Vector4(red * alpha, green * alpha, blue * alpha, alpha);
        }
        for (int y = 0; y < height; y++)
        {
            int row = y * width;
            Vector4 sum = Vector4.Zero;
            for (int x = 0; x < Math.Min(width, radius + 1); x++) sum += Read(pixels, (row + x) * 4);
            for (int x = 0; x < width; x++)
            {
                int count = Math.Min(width - 1, x + radius) - Math.Max(0, x - radius) + 1;
                horizontal[row + x] = sum / count;
                if (x - radius >= 0) sum -= Read(pixels, (row + x - radius) * 4);
                if (x + radius + 1 < width) sum += Read(pixels, (row + x + radius + 1) * 4);
            }
        }
        for (int x = 0; x < width; x++)
        {
            Vector4 sum = Vector4.Zero;
            for (int y = 0; y < Math.Min(height, radius + 1); y++) sum += horizontal[y * width + x];
            for (int y = 0; y < height; y++)
            {
                int count = Math.Min(height - 1, y + radius) - Math.Max(0, y - radius) + 1;
                Vector4 value = sum / count; int index = (y * width + x) * 4;
                float inverseAlpha = value.W > 0.000001f ? 1f / value.W : 0f;
                pixels[index] = value.X * inverseAlpha; pixels[index + 1] = value.Y * inverseAlpha;
                pixels[index + 2] = value.Z * inverseAlpha; pixels[index + 3] = Math.Max(0f, value.W);
                if (y - radius >= 0) sum -= horizontal[(y - radius) * width + x];
                if (y + radius + 1 < height) sum += horizontal[(y + radius + 1) * width + x];
            }
        }
        return Image.CreateFromData(width, height, false, Image.Format.Rgbaf, bytes);
    }

    internal Image BlurMasked(Image source, Image matte, int radius, out Rect2I sampled)
    {
        radius = Math.Clamp(radius, 0, 32);
        var canvas = new Rect2I(Vector2I.Zero, source.GetSize());
        var output = (Image)source.Duplicate();
        if (output.HasMipmaps()) output.ClearMipmaps();
        output.Convert(Image.Format.Rgbaf);
        sampled = default;
        if (radius == 0 || matte.IsEmpty()) return output;

        using var converted = matte.GetFormat() != Image.Format.Rgbaf ? (Image)matte.Duplicate() : null;
        converted?.Convert(Image.Format.Rgbaf);
        var mask = converted ?? matte;
        var tiles = MaskCoverageTiles(canvas.Size, mask, out var coverage);
        if (!coverage.HasArea()) return output;

        sampled = coverage.Grow(radius).Intersection(canvas);
        long tiledPixels = 0;
        foreach (var tile in tiles)
        {
            if (!tile.HasArea()) continue;
            var region = tile.Grow(radius).Intersection(canvas);
            tiledPixels += (long)region.Size.X * region.Size.Y;
        }
        long contiguousPixels = (long)sampled.Size.X * sampled.Size.Y;
        // Limit intermediate float buffers even when most of a large matte is occupied.
        const int maxContiguousPixels = 512 * 512;
        if (contiguousPixels <= maxContiguousPixels && tiledPixels >= contiguousPixels * .85)
            BlendRegion(coverage, sampled);
        else
            foreach (var tile in tiles)
                if (tile.HasArea()) BlendRegion(tile, tile.Grow(radius).Intersection(canvas));

        return output;

        void BlendRegion(Rect2I coreBounds, Rect2I sampleBounds)
        {
            // Sample the unmodified source, including the complete filter halo on each side.
            using var sourceRegion = source.GetRegion(sampleBounds);
            using var filtered = blur(sourceRegion, radius);
            using var core = source.GetRegion(coreBounds);
            using var blurredCore = filtered.GetRegion(new Rect2I(
                coreBounds.Position - sampleBounds.Position, coreBounds.Size));
            using var coreMatte = mask.GetRegion(coreBounds);
            using var blended = mix_adjustment(core, blurredCore, 1, coreMatte);
            output.BlitRect(blended, new Rect2I(Vector2I.Zero, coreBounds.Size), coreBounds.Position);
        }
    }

    internal static bool HasMaskCoverage(Image mask)
    {
        var values = MemoryMarshal.Cast<byte, float>(FloatRaster(mask).AsSpan());
        for (int i = 0; i < values.Length; i += 4)
            if (MaskWeight(values, i) > 0) return true;
        return false;
    }

    private static float MaskWeight(ReadOnlySpan<float> values, int start) =>
        values[start + 3] * (values[start] * .2126f + values[start + 1] * .7152f + values[start + 2] * .0722f);

    private static Rect2I[] MaskCoverageTiles(Vector2I canvas, Image mask, out Rect2I coverage)
    {
        const int tileSize = 128;
        int stride = mask.GetWidth(), columns = Math.Min(stride, canvas.X);
        int rows = Math.Min(mask.GetHeight(), canvas.Y);
        int tileColumns = (columns + tileSize - 1) / tileSize;
        int tileRows = (rows + tileSize - 1) / tileSize;
        var tiles = new Rect2I[tileColumns * tileRows];
        var values = MemoryMarshal.Cast<byte, float>(mask.GetData().AsSpan());
        coverage = default;
        for (int tileY = 0; tileY < tileRows; tileY++)
        for (int tileX = 0; tileX < tileColumns; tileX++)
        {
            int beginX = tileX * tileSize, endX = Math.Min(columns, beginX + tileSize);
            int beginY = tileY * tileSize, endY = Math.Min(rows, beginY + tileSize);
            int left = endX, top = endY, right = -1, bottom = -1;
            for (int y = beginY; y < endY; y++)
            for (int x = beginX; x < endX; x++)
            {
                int start = (y * stride + x) * 4;
                if (!(MaskWeight(values, start) > 0)) continue;
                left = Math.Min(left, x);
                top = Math.Min(top, y);
                right = Math.Max(right, x);
                bottom = y;
            }
            if (right < left) continue;
            var tile = new Rect2I(left, top, right - left + 1, bottom - top + 1);
            tiles[tileY * tileColumns + tileX] = tile;
            coverage = coverage.HasArea() ? coverage.Merge(tile) : tile;
        }
        return tiles;
    }
}
