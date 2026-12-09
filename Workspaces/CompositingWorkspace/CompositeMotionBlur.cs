using Godot;
using System;
using System.Runtime.InteropServices;
using Settings = Godot.Collections.Dictionary;

public partial class CompositingEvaluator
{
    private static CompositeBuffer DirectionalMotionBlur(Resource document, CompositeBuffer source, Settings settings)
    {
        if (source.image is not { } image || image.IsEmpty()) return source;
        float length = Value(settings, "direction_length", 12f).AsSingle() * PreviewRasterScale(document);
        float angle = Value(settings, "direction_angle", 0f).AsSingle();
        if (!float.IsFinite(length) || !float.IsFinite(angle) || length <= .001f) return source;
        var offset = Vector2.FromAngle(Mathf.DegToRad(angle)) * Math.Clamp(length, 0, 512);
        int limit = SceneQuality(document) switch
        {
            CompositeSceneRenderHost.Quality.Fast => 4,
            CompositeSceneRenderHost.Quality.Balanced => 8,
            _ => 16
        };
        int samples = Math.Clamp(Value(settings, "samples", 4).AsInt32(), 2, limit);
        var size = image.GetSize();
        var input = MemoryMarshal.Cast<byte, Vector4>(TemporalPixels(image));
        var bytes = new byte[checked(input.Length * 16)];
        var output = MemoryMarshal.Cast<byte, Vector4>(bytes);
        bool srgb = source.color_space == "srgb", premultiplied = source.alpha_association == "premultiplied";
        for (int y = 0; y < size.Y; y++)
        for (int x = 0; x < size.X; x++)
        {
            var point = new Vector2(x + .5f, y + .5f);
            var sum = Vector4.Zero;
            for (int index = 0; index < samples; index++)
            {
                float fraction = (index + .5f) / samples - .5f;
                var color = ReadSurfacePixel(input, size, point + offset * fraction, true, true, srgb, premultiplied);
                float alpha = Coverage(color.W);
                sum += new Vector4(color.X * alpha, color.Y * alpha, color.Z * alpha, alpha);
            }
            if (sum.W > 1e-6f)
                output[y * size.X + x] = new Vector4(sum.X / sum.W, sum.Y / sum.W, sum.Z / sum.W, sum.W / samples);
        }
        var result = ChannelResult(source, size, bytes, "RGBA");
        result.source_identity = "directional_blur:" + source.source_identity;
        return result;
    }

    private CompositeBuffer? VectorMotionBlur(Resource document, CompositeBuffer subject, CompositeBuffer motion, Settings settings)
    {
        if (motion.channel_layout != "motion_xy" || subject.image is not { } frame || motion.image is not { } field)
            return Fail("Motion Blur needs an image and a signed pixel motion pass.");
        var size = frame.GetSize();
        if (field.GetSize() != size) return Fail("Motion Blur needs a motion pass with the same size as the image.");
        if (motion.motion_units is not ("" or "pixels" or "uv"))
            return Fail("Motion Blur needs motion vectors given in pixels or UV units.");
        double fps = Number(document, "frame_rate");
        double exposure = MotionExposure(settings, fps);
        if (!double.IsFinite(exposure)) return Fail("Motion Blur needs a valid frame rate and exposure.");
        if (exposure <= .000001) return subject;
        int count = Math.Clamp(Value(settings, "samples", 4).AsInt32(), 2, MotionSampleLimit(document));

        byte[] bytes = TemporalPixels(frame);
        var source = MemoryMarshal.Cast<byte, float>(bytes);
        byte[] outputBytes = new byte[bytes.Length];
        var output = MemoryMarshal.Cast<byte, float>(outputBytes);
        var vectors = MemoryMarshal.Cast<byte, float>(TemporalPixels(field));
        bool srgb = subject.color_space == "srgb", associated = subject.alpha_association == "premultiplied";
        double interval = double.IsFinite(motion.motion_interval) && motion.motion_interval > 0
            ? motion.motion_interval : 1 / fps;
        var vectorScale = (motion.motion_units == "uv" ? (Vector2)size : Vector2.One) *
            (float)Math.Clamp(exposure / interval, 0, 16);
        for (int y = 0; y < size.Y; y++)
        for (int x = 0; x < size.X; x++)
        {
            int pixel = (y * size.X + x) * 4;
            var offset = new Vector2(vectors[pixel], vectors[pixel + 1]) * vectorScale;
            if (vectors[pixel + 3] <= .001f || !offset.IsFinite() || offset.LengthSquared() < .0625f)
            {
                var color = StraightLinear(new Vector4(source[pixel], source[pixel + 1], source[pixel + 2], source[pixel + 3]), srgb, associated);
                output[pixel] = color.X;
                output[pixel + 1] = color.Y;
                output[pixel + 2] = color.Z;
                output[pixel + 3] = color.W;
                continue;
            }

            Vector4 sum = Vector4.Zero;
            for (int index = 0; index < count; index++)
            {
                float fraction = (index + .5f) / count - .5f;
                float sampleX = Math.Clamp(x + offset.X * fraction, 0, size.X - 1);
                float sampleY = Math.Clamp(y + offset.Y * fraction, 0, size.Y - 1);
                int x0 = (int)sampleX, x1 = Math.Min(size.X - 1, x0 + 1);
                int y0 = (int)sampleY, y1 = Math.Min(size.Y - 1, y0 + 1);
                var top = PremultipliedMotionPixel(source, (y0 * size.X + x0) * 4, srgb, associated).Lerp(
                    PremultipliedMotionPixel(source, (y0 * size.X + x1) * 4, srgb, associated), sampleX - x0);
                var bottom = PremultipliedMotionPixel(source, (y1 * size.X + x0) * 4, srgb, associated).Lerp(
                    PremultipliedMotionPixel(source, (y1 * size.X + x1) * 4, srgb, associated), sampleX - x0);
                sum += top.Lerp(bottom, sampleY - y0);
            }
            float inverseAlpha = sum.W > .000001f ? 1 / sum.W : 0;
            output[pixel] = sum.X * inverseAlpha;
            output[pixel + 1] = sum.Y * inverseAlpha;
            output[pixel + 2] = sum.Z * inverseAlpha;
            output[pixel + 3] = sum.W / count;
        }

        var result = Process(subject, Image.CreateFromData(size.X, size.Y, false, Image.Format.Rgbaf, outputBytes),
            "vector_motion_blur:" + subject.source_identity);
        result.color_space = "linear_srgb";
        result.alpha_association = "straight";
        result.FootagePath = "";
        result.FootageTime = double.NaN;
        return result;
    }

    private static Vector4 PremultipliedMotionPixel(ReadOnlySpan<float> pixels, int index, bool srgb, bool associated)
    {
        var color = StraightLinear(new Vector4(pixels[index], pixels[index + 1], pixels[index + 2], pixels[index + 3]), srgb, associated);
        float a = Coverage(color.W);
        return new Vector4(color.X * a, color.Y * a, color.Z * a, a);
    }

    private static int MotionSampleLimit(Resource document) => SceneQuality(document) switch
    {
        CompositeSceneRenderHost.Quality.Fast => 3,
        CompositeSceneRenderHost.Quality.Balanced => 5,
        _ => 8
    };

    private static double MotionExposure(Settings settings, double fps)
    {
        if (!double.IsFinite(fps) || fps <= 0) return double.NaN;
        double exposure = Value(settings, "exposure_mode", 0).AsInt32() == 1
            ? Math.Clamp(Value(settings, "exposure_seconds", .02083333).AsDouble(), 0, 1)
            : Math.Clamp(Value(settings, "shutter", 180.0).AsDouble(), 0, 360) / (360 * fps);
        return exposure * Math.Clamp(Value(settings, "blur_strength", 1.0).AsDouble(), 0, 1);
    }

    private CompositeBuffer? MotionBlur(Resource document, Resource graph, double time, Settings settings, Func<double, CompositeBuffer?> sample)
    {
        double fps = Number(document, "frame_rate");
        double span = MotionExposure(settings, fps);
        double center = Math.Clamp(Value(settings, "shutter_center", 0.0).AsDouble(), -.5, .5);
        int count = Math.Clamp(Value(settings, "samples", 4).AsInt32(), 2, MotionSampleLimit(document));
        if (!double.IsFinite(span) || !double.IsFinite(center)) return Fail("Motion Blur needs a valid frame rate and exposure.");
        if (span <= .000001) return sample(time);
        if (_temporalDepth >= 2) return Fail("The graph nests too many temporal effects.");
        if (_temporalDepth > 0) count = Math.Min(count, 4);
        var (start, end, _) = TemporalClipBounds(document, graph, time, settings);
        byte[]? bytes = null;
        Vector2I extent = Vector2I.Zero;
        CompositeBuffer? first = null;
        _temporalDepth++;
        try
        {
            for (int i = 0; i < count; i++)
            {
                double timestamp = Math.Clamp(time + ((i + .5) / count - .5 + center) * span, start, Math.Max(start, end));
                var buffer = sample(timestamp);
                if (buffer?.image is not { } frame) return null;
                first ??= buffer;
                var size = frame.GetSize();
                if (extent == Vector2I.Zero) extent = size;
                if (extent != size) return Fail("Motion Blur requires frames of the same size.");
                using var normalized = StraightLinearCopy(buffer, frame);
                byte[] data = TemporalPixels(normalized ?? frame);
                bytes ??= new byte[data.Length];
                var weight = 1f / count;
                var input = MemoryMarshal.Cast<byte, float>(data);
                var output = MemoryMarshal.Cast<byte, float>(bytes);
                for (int p = 0; p < input.Length; p += 4)
                {
                    float alpha = Math.Clamp(input[p + 3], 0, 1) * weight;
                    var color = new Color(input[p], input[p + 1], input[p + 2]);
                    output[p] += color.R * alpha;
                    output[p + 1] += color.G * alpha;
                    output[p + 2] += color.B * alpha;
                    output[p + 3] += alpha;
                }
            }
            if (first == null || bytes == null) return null;
            var pixels = MemoryMarshal.Cast<byte, float>(bytes);
            for (int p = 0; p < pixels.Length; p += 4)
            {
                if (pixels[p + 3] <= .000001f) continue;
                float inverse = 1 / pixels[p + 3];
                pixels[p] *= inverse;
                pixels[p + 1] *= inverse;
                pixels[p + 2] *= inverse;
            }
            var result = ProcessStraightColor(first, Image.CreateFromData(extent.X, extent.Y, false, Image.Format.Rgbaf, bytes), "motion_blur:" + first.source_identity);
            result.frame_time = time;
            result.color_space = "linear_srgb";
            return result;
        }
        finally { _temporalDepth--; }
    }

    private (double Start, double End, Resource? Layer) TemporalClipBounds(Resource document, Resource graph, double time, Settings settings)
    {
        double end = Number(document, "duration");
        double start = 0;
        string chosen = Value(settings, "layer_id", "").AsString();
        Resource? layer = chosen.Length > 0 ? _documents.layer_resource(document, chosen) : null;
        if (layer?.Get("kind").AsInt32() != (int)CompositeLayer.Kind.Video) layer = null;
        string graphId = Text(graph, "id");
        using var layers = document.Get("layers").AsGodotArray();
        if (layer == null)
        {
            foreach (var item in layers)
            {
                if (item.As<Resource>() is not { } owner || Text(owner, "processing_graph_id") != graphId) continue;
                // A processing graph may belong to an adjustment or mask
                // layer while sampling a video elsewhere. Keep its active
                // interval, but still discover the actual footage source.
                start = Math.Max(start, Number(owner, "start_time"));
                double ownerEnd = Number(owner, "end_time");
                if (ownerEnd >= 0) end = Math.Min(end, ownerEnd - .000001);
                if (owner.Get("kind").AsInt32() == (int)CompositeLayer.Kind.Video) layer = owner;
                break;
            }
        }
        if (layer == null)
        {
            using var nodes = graph.Get("nodes").AsGodotArray();
            foreach (var item in nodes)
            {
                if (item.As<Resource>() is not { } node || Text(node, "kind") != "Layer Source") continue;
                using var sourceSettings = Options(node);
                var source = _documents.layer_resource(document, Value(sourceSettings, "layer_id", "").AsString());
                if (source == null || source.Get("kind").AsInt32() != (int)CompositeLayer.Kind.Video) continue;
                if (layer != null && layer != source) { layer = null; break; }
                layer = source;
            }
        }
        if (layer == null) return (start, end, null);
        start = Math.Max(start, Number(layer, "start_time"));
        double clipEnd = Number(layer, "end_time");
        if (clipEnd >= 0) end = Math.Max(start, Math.Min(end, clipEnd - .000001));
        if (layer.Get("kind").AsInt32() != (int)CompositeLayer.Kind.Video) return (start, end, layer);
        double speed = Number(layer, "playback_speed");
        if (!double.IsFinite(speed) || speed <= 0) return (start, end, layer);
        double offset = Number(layer, "source_time_offset");
        double sourceTime = source_time_for_layer(layer, time);
        var (first, last) = SourceShotBounds(layer, sourceTime);
        double videoStart = Number(layer, "start_time");
        double shotStart = videoStart + (first - offset) / speed;
        double shotEnd = videoStart + (last - offset - .000001) / speed;
        return (Math.Max(start, shotStart), Math.Max(Math.Max(start, shotStart), Math.Min(end, shotEnd)), layer);
    }

    private double TemporalSampleTime(Resource? layer, double referenceTime, int offset, double fallbackFps)
    {
        var frames = FootageReader;
        if (frames == null || layer == null || layer.Get("kind").AsInt32() != (int)CompositeLayer.Kind.Video)
            return referenceTime + offset / fallbackFps;
        double speed = Number(layer, "playback_speed");
        if (!double.IsFinite(speed) || speed <= 0 ||
            !frames.TryOffset(Text(layer, "source_path"), source_time_for_layer(layer, referenceTime), offset, out double source))
            return referenceTime + offset / fallbackFps;
        return Number(layer, "start_time") + (source - Number(layer, "source_time_offset")) / speed;
    }
}
