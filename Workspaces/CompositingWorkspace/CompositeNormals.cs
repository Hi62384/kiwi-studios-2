using Godot;
using System;
using System.Runtime.InteropServices;
using Settings = Godot.Collections.Dictionary;

public partial class CompositingEvaluator
{
    private CompositeBuffer? SceneEmission(Resource document, Settings settings, double time)
    {
        var layer = _documents.layer_resource(document, Value(settings, "layer_id", "").AsString());
        if (layer == null || SceneRenderer == null || !Value(Options(layer), "live_scene", false).AsBool())
            return Fail("Scene Emission needs a linked Kiwi scene layer.");
        string path = Text(layer, "source_path");
        if (!ResolveCgiCamera(document, settings, time, out var calibrated)) return null;
        var frame = SceneRenderer.Frame(path, source_time_for_layer(layer, time), Canvas(document),
            CompositeSceneRenderHost.Pass.Emission, quality: SceneQuality(document), calibrated: calibrated);
        if (frame.Frame == null) return Fail(frame.Error);
        var result = Buffer((Image)frame.Frame.Duplicate(), time, "scene_emission:" + path, document);
        if (calibrated is { } shot && shot.Lens.HasDistortion) result.LensMapping = (shot.Lens, false);
        return result;
    }

    private CompositeBuffer? SceneSpecular(Resource document, Settings settings, double time)
    {
        var layer = _documents.layer_resource(document, Value(settings, "layer_id", "").AsString());
        if (layer == null || SceneRenderer == null || !Value(Options(layer), "live_scene", false).AsBool())
            return Fail("Scene Specular needs a linked Kiwi scene layer.");
        string path = Text(layer, "source_path");
        var frame = SceneRenderer.Frame(path, source_time_for_layer(layer, time), Canvas(document),
            CompositeSceneRenderHost.Pass.Specular, quality: SceneQuality(document));
        if (frame.Frame == null) return Fail(frame.Error);
        return Buffer((Image)frame.Frame.Duplicate(), time, "scene_specular:" + path, document);
    }

    private CompositeBuffer? SceneMotion(Resource document, Settings settings, double time)
    {
        var layer = _documents.layer_resource(document, Value(settings, "layer_id", "").AsString());
        if (layer == null || SceneRenderer == null || !Value(Options(layer), "live_scene", false).AsBool())
            return Fail("Scene Motion needs a linked Kiwi scene layer.");
        string path = Text(layer, "source_path");
        double fps = Number(document, "frame_rate");
        if (!double.IsFinite(fps) || fps <= 0) return Fail("Scene Motion needs a valid composition frame rate.");
        double interval = Number(layer, "playback_speed") / fps;
        if (!double.IsFinite(interval) || interval <= 0) return Fail("Scene Motion needs a positive scene playback speed.");
        var frame = SceneRenderer.Frame(path, source_time_for_layer(layer, time), Canvas(document),
            CompositeSceneRenderHost.Pass.Motion, interval, quality: SceneQuality(document));
        if (frame.Frame == null) return Fail(frame.Error);
        var result = Buffer((Image)frame.Frame.Duplicate(), time, "scene_motion:" + path, document);
        result.channel_layout = "motion_xy";
        result.coordinate_domain = "canvas";
        result.color_space = "data";
        SetSceneMotionMetadata(result, fps, interval);
        return result;
    }

    private static void SetSceneMotionMetadata(CompositeBuffer result, double fps, double sourceInterval)
    {
        result.motion_units = "pixels";
        result.motion_direction = "current_to_previous";
        result.motion_interval = double.IsFinite(fps) && fps > 0 ? 1 / fps : 0;
        result.motion_source_interval = double.IsFinite(sourceInterval) && sourceInterval > 0 ? sourceInterval : 0;
    }

    private CompositeBuffer? SceneNormals(Resource document, Settings settings, double time)
    {
        var layer = _documents.layer_resource(document, Value(settings, "layer_id", "").AsString());
        if (layer == null || SceneRenderer == null || !Value(Options(layer), "live_scene", false).AsBool())
            return Fail("Scene Normals needs a linked Kiwi scene layer.");
        string path = Text(layer, "source_path");
        var frame = SceneRenderer.Frame(path, source_time_for_layer(layer, time), Canvas(document),
            CompositeSceneRenderHost.Pass.Normals, quality: SceneQuality(document));
        if (frame.Frame == null) return Fail(frame.Error);
        var result = Buffer((Image)frame.Frame.Duplicate(), time, "scene_normals:" + path, document);
        result.channel_layout = "normal_roughness";
        result.coordinate_domain = "camera_view";
        result.color_space = "data";
        return result;
    }

    private CompositeBuffer? NormalMatte(CompositeBuffer source, Settings settings)
    {
        if (source.channel_layout != "normal_roughness" || source.image is not { } image)
            return Fail("Normal Matte needs view-space normals and roughness.");
        var vector = new Vector3(Value(settings, "x", 0f).AsSingle(),
            Value(settings, "y", 0f).AsSingle(), Value(settings, "z", 1f).AsSingle());
        if (vector.IsZeroApprox() || !vector.IsFinite()) return Fail("Normal Matte needs a direction.");
        vector = vector.Normalized();
        float threshold = Math.Clamp(Value(settings, "threshold", .65f).AsSingle(), -1, 1);
        float softness = Math.Clamp(Value(settings, "softness", .1f).AsSingle(), 0, 1);
        float roughness = Math.Clamp(Value(settings, "roughness", 0f).AsSingle(), 0, 1);
        byte[] data = image.GetData();
        var pixels = MemoryMarshal.Cast<byte, float>(data);
        for (int i = 0; i < pixels.Length; i += 4)
        {
            var normal = new Vector3(pixels[i], pixels[i + 1], pixels[i + 2]);
            float match = normal.Dot(vector);
            float entry = normal.IsFinite() && pixels[i + 3] >= roughness
                ? softness > 0 ? Mathf.SmoothStep(threshold - softness, threshold + softness, match) : match >= threshold ? 1 : 0
                : 0;
            pixels[i] = pixels[i + 1] = pixels[i + 2] = entry;
            pixels[i + 3] = 1;
        }
        var result = Buffer(Image.CreateFromData(image.GetWidth(), image.GetHeight(), false, Image.Format.Rgbaf, data),
            source.frame_time, "normal_matte:" + source.source_identity);
        result.channel_layout = "mask";
        return result;
    }
}
