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

    // A forward, alpha-weighted splat reconstructs the swept silhouette.
    // Gathering only at pixels with valid current-frame velocity cannot
    // produce coverage outside the current CGI silhouette.
    internal CompositeBuffer? VectorMotionBlur(Resource document, CompositeBuffer subject, CompositeBuffer motion, Settings settings)
    {
        if (motion.channel_layout != "motion_xy" || subject.image is not { } frame || motion.image is not { } field ||
            frame.IsEmpty() || field.IsEmpty())
            return Fail("Motion Blur needs an image and a signed pixel motion pass.");
        var size = frame.GetSize();
        if (field.GetSize() != size) return Fail("Motion Blur needs a motion pass with the same size as the image.");
        if (ConflictingLens(subject, motion)) return Fail("Motion Blur needs the image and motion pass in the same lens coordinates.");
        if (motion.motion_units is not ("" or "pixels" or "uv"))
            return Fail("Motion Blur needs motion vectors given in pixels or UV units.");
        double fps = Number(document, "frame_rate");
        double exposure = MotionExposure(settings, fps);
        if (!double.IsFinite(exposure)) return Fail("Motion Blur needs a valid frame rate and exposure.");
        if (exposure <= .000001) return subject;
        int count = Math.Clamp(Value(settings, "samples", 4).AsInt32(), 2, MotionSampleLimit(document));
        var source = MemoryMarshal.Cast<byte, float>(TemporalPixels(frame));
        var vectors = MemoryMarshal.Cast<byte, float>(TemporalPixels(field));
        byte[] outputBytes = new byte[checked(source.Length * sizeof(float))];
        var output = MemoryMarshal.Cast<byte, Vector4>(outputBytes);
        bool srgb = subject.color_space == "srgb", associated = subject.alpha_association == "premultiplied";
        double interval = double.IsFinite(motion.motion_interval) && motion.motion_interval > 0
            ? motion.motion_interval : 1 / fps;
        var vectorScale = (motion.motion_units == "uv" ? (Vector2)size : Vector2.One) *
            (float)Math.Clamp(exposure / interval, 0, 16);
        // Keep peak working storage independent of sample count: one color
        // accumulation raster, the source raster, and the signed vector pass.
        for (int y = 0; y < size.Y; y++)
        for (int x = 0; x < size.X; x++)
        {
            int index = y * size.X + x;
            int pixel = index * 4;
            var color = PremultipliedMotionPixel(source, pixel, srgb, associated);
            if (color.W <= .000001f) continue;
            var offset = new Vector2(vectors[pixel], vectors[pixel + 1]) * vectorScale;
            if (!float.IsFinite(vectors[pixel + 3]) || vectors[pixel + 3] <= .001f ||
                !offset.IsFinite() || offset.LengthSquared() < .0625f)
            {
                output[index] += color;
                continue;
            }
            var weighted = color / count;
            for (int sample = 0; sample < count; sample++)
            {
                float fraction = (sample + .5f) / count - .5f;
                float atX = x + offset.X * fraction, atY = y + offset.Y * fraction;
                // Do not clamp offscreen contributions onto the image border.
                if (!float.IsFinite(atX) || !float.IsFinite(atY) ||
                    atX <= -1 || atY <= -1 || atX >= size.X || atY >= size.Y) continue;
                int left = (int)MathF.Floor(atX), top = (int)MathF.Floor(atY);
                float rightWeight = atX - left, bottomWeight = atY - top;
                SplatMotion(output, size, left, top, weighted * ((1 - rightWeight) * (1 - bottomWeight)));
                SplatMotion(output, size, left + 1, top, weighted * (rightWeight * (1 - bottomWeight)));
                SplatMotion(output, size, left, top + 1, weighted * ((1 - rightWeight) * bottomWeight));
                SplatMotion(output, size, left + 1, top + 1, weighted * (rightWeight * bottomWeight));
            }
        }
        for (int index = 0; index < output.Length; index++)
        {
            var color = output[index];
            if (color.W <= .000001f) { output[index] = Vector4.Zero; continue; }
            // Intersecting motion trajectories have no depth ordering in a
            // single velocity buffer. Normalize their associated color and
            // clamp coverage instead of emitting invalid alpha.
            output[index] = new Vector4(color.X / color.W, color.Y / color.W, color.Z / color.W, Coverage(color.W));
        }

        var result = Process(subject, Image.CreateFromData(size.X, size.Y, false, Image.Format.Rgbaf, outputBytes),
            "vector_motion_blur:" + subject.source_identity);
        result.color_space = "linear_srgb";
        result.alpha_association = "straight";
        result.FootagePath = "";
        result.FootageTime = double.NaN;
        result.InputInterpretation = "Vector shutter approximation · for overlapping or disoccluded surfaces use scene subframe sampling.";
        return result;
    }

    private static void SplatMotion(Span<Vector4> output, Vector2I size, int x, int y, Vector4 color)
    {
        if ((uint)x < (uint)size.X && (uint)y < (uint)size.Y) output[y * size.X + x] += color;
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

    private bool ResolveMotionControls(Resource document, Settings settings,
        Func<string, CompositeBuffer?> input, Func<string, bool> connected)
    {
        foreach (string port in new[] { "exposure_seconds", "shutter_center", "samples" })
        {
            if (!connected(port)) continue;
            var signal = input(port);
            if (last_error.Length > 0) return false;
            if (signal == null || signal.ValueType != (port == "samples" ? "integer" : "scalar"))
            {
                Fail("Motion Blur needs a compatible value for " + port + ".");
                return false;
            }
            settings[port] = signal.Value;
            if (port == "exposure_seconds") settings["exposure_mode"] = 1;
        }
        if (!Value(settings, CompositeCgiShot.SourceShutter, false).AsBool()) return true;
        // A calibrated source exposure must remain constant when the
        // composition output frame rate changes. If the plate is retimed,
        // convert the filmed exposure interval into composition time.
        string id = Value(settings, "layer_id", "").AsString();
        if (id.Length == 0 || !CompositeRotoTiming.TryResolve(document, id, out var timing))
        {
            Fail("Calibrated motion blur needs its original footage timing layer.");
            return false;
        }
        double seconds = Value(settings, "exposure_seconds", 0.0).AsDouble();
        double span = seconds / timing.Speed;
        if (!double.IsFinite(seconds) || seconds < 0 || seconds > 1 ||
            !double.IsFinite(span) || span > 1)
        {
            Fail("Calibrated exposure must be finite and at most one second in both source and retimed composition time.");
            return false;
        }
        settings["exposure_mode"] = 1;
        settings["exposure_seconds"] = span;
        return true;
    }

    private static double MotionExposure(Settings settings, double fps)
    {
        if (!double.IsFinite(fps) || fps <= 0) return double.NaN;
        double exposure = Value(settings, "exposure_mode", 0).AsInt32() == 1
            ? Math.Clamp(Value(settings, "exposure_seconds", .02083333).AsDouble(), 0, 1)
            : Math.Clamp(Value(settings, "shutter", 180.0).AsDouble(), 0, 360) / (360 * fps);
        return exposure * Math.Clamp(Value(settings, "blur_strength", 1.0).AsDouble(), 0, 1);
    }

    private CompositeBuffer? MotionBlur(Resource document, Resource graph, double time, Settings settings, Func<double, CompositeBuffer?> sample, bool ownsSubframes = false)
    {
        double fps = Number(document, "frame_rate");
        double span = MotionExposure(settings, fps);
        double center = Math.Clamp(Value(settings, "shutter_center", 0.0).AsDouble(), -.5, .5);
        int count = Math.Clamp(Value(settings, "samples", 4).AsInt32(), 2, MotionSampleLimit(document));
        if (!double.IsFinite(span) || !double.IsFinite(center)) return Fail("Motion Blur needs a valid frame rate and exposure.");
        if (span <= .000001) return sample(time);
        if (_temporalDepth >= 2) return Fail("The graph nests too many temporal effects.");
        if (_temporalDepth > 0) count = Math.Min(count, 4);
        var (start, end, timingLayer) = TemporalClipBounds(document, graph, time, settings);
        var previousObservation = _cgiExposureObservation;
        var observation = previousObservation;
        double sampleCenter = time;
        bool calibratedShutter = Value(settings, CompositeCgiShot.SourceShutter, false).AsBool();
        if (calibratedShutter && timingLayer != null && CgiShotCalibration(timingLayer) is { } solve &&
            CompositeRotoTiming.TryResolve(document, Text(timingLayer, "id"), out var timing))
        {
            if (!timing.Contains(time)) return sample(time);
            double at = timing.SourceTime(time);
            if (FootageReader is { } reader)
            {
                string footage = Text(timingLayer, "source_path");
                if (reader.ReadyIndex(footage) is { } index) at = index.At(at);
                else
                {
                    using var options = Options(timingLayer);
                    var decoded = reader.Frame(footage, at, fields: ReadFieldMode(options),
                        inputColor: CompositeInputColor.Read(Value(options, CompositeInputColor.Property, 0)));
                    if (decoded.Image == null) return Fail(decoded.Error);
                    at = decoded.Time;
                }
            }
            if (!double.IsFinite(at) || !FootageShotCuts.SameShot(solve.shot_cuts, at, timing.SourceTime(time)))
                return Fail("Calibrated shutter cannot use a recorded frame from a different shot.");
            observation = (Text(timingLayer, "id"), at);
            sampleCenter = timing.CompositionTime(at);
        }
        byte[]? bytes = null;
        Vector2I extent = Vector2I.Zero;
        CompositeBuffer? first = null;
        _temporalDepth++;
        _cgiExposureObservation = observation;
        try
        {
            for (int i = 0; i < count; i++)
            {
                double timestamp = Math.Clamp(sampleCenter + ((i + .5) / count - .5 + center) * span, start, Math.Max(start, end));
                var buffer = sample(timestamp);
                try
                {
                if (buffer?.image is not { } frame) return null;
                first ??= buffer.WithImage(null);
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
                    float alpha = Coverage(input[p + 3]) * weight;
                    var color = new Color(input[p], input[p + 1], input[p + 2]);
                    output[p] += color.R * alpha;
                    output[p + 1] += color.G * alpha;
                    output[p + 2] += color.B * alpha;
                    output[p + 3] += alpha;
                }
                }
                finally
                {
                    if (ownsSubframes && (calibratedShutter || timestamp != time) && buffer != null) ReleaseBuffer(buffer);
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
        finally
        {
            if (first != null) ReleaseBuffer(first);
            _cgiExposureObservation = previousObservation;
            _temporalDepth--;
        }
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
