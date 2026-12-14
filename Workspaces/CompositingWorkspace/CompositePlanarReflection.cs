using Godot;
using System;
using System.Runtime.InteropServices;
using Settings = Godot.Collections.Dictionary;

internal sealed class CompositePlanarReflection
{
    private readonly Transform3D _inversePlane;
    private readonly Vector2 _halfSize;
    private readonly Vector3 _normal, _planeOrigin, _cameraOrigin, _forward;
    private readonly Vector3 _start, _horizontal, _vertical;
    private readonly bool _orthographic;

    internal CompositePlanarReflection(Camera3D camera, MeshInstance3D receiver, PlaneMesh plane, Vector2I extent)
    {
        Transform3D surface = receiver.GlobalTransform;
        _inversePlane = surface.AffineInverse();
        _halfSize = plane.Size / 2;
        _normal = surface.Basis.Z.Cross(surface.Basis.X).Normalized();
        _planeOrigin = surface.Origin;
        Transform3D view = camera.GetCameraTransform();
        _cameraOrigin = view.Origin;
        _forward = -view.Basis.Z;
        _orthographic = camera.Projection == Camera3D.ProjectionType.Orthogonal;
        float z = _orthographic ? 0 : 1;
        _start = camera.ProjectPosition(Vector2.Zero, z);
        _horizontal = camera.ProjectPosition(new Vector2(extent.X, 0), z) - _start;
        _vertical = camera.ProjectPosition(new Vector2(0, extent.Y), z) - _start;
    }

    internal bool FacesCamera => _normal.Dot(_cameraOrigin - _planeOrigin) > .00001f;

    // Use the original camera, not the mirrored camera, for real-world holdouts.
    // Zero means unknown/outside this receiver. Multiple receivers keep the closest surface.
    internal void AccumulateReceiverDepth(Span<float> samples, Vector2I size, float near, float far)
    {
        if (!FacesCamera || samples.Length != checked(size.X * size.Y)) return;
        for (int y = 0; y < size.Y; y++)
        {
            Vector3 start = _start + _vertical * ((y + .5f) / size.Y);
            for (int x = 0; x < size.X; x++)
            {
                Vector3 surface = start + _horizontal * ((x + .5f) / size.X);
                Vector3 origin = _orthographic ? surface : _cameraOrigin;
                Vector3 ray = _orthographic ? _forward : (surface - _cameraOrigin).Normalized();
                float incident = -_normal.Dot(ray);
                if (incident <= .00001f) continue;
                float distance = _normal.Dot(origin - _planeOrigin) / incident;
                float z = distance * ray.Dot(_forward);
                if (!float.IsFinite(z) || z <= 0 || z < near || z > far) continue;
                Vector3 local = _inversePlane * (origin + ray * distance);
                if (!local.IsFinite() || Math.Abs(local.X) > _halfSize.X || Math.Abs(local.Z) > _halfSize.Y) continue;
                int index = y * size.X + x;
                if (samples[index] <= 0 || z < samples[index]) samples[index] = z;
            }
        }
    }

    internal Image ReceiverDepth(Vector2I size, float near, float far)
    {
        byte[] bytes = new byte[checked(size.X * size.Y * sizeof(float))];
        AccumulateReceiverDepth(MemoryMarshal.Cast<byte, float>(bytes), size, near, far);
        return Image.CreateFromData(size.X, size.Y, false, Image.Format.Rf, bytes);
    }

    internal Camera3D CreateCamera(Camera3D source, SubViewport viewport)
    {
        var camera = new Camera3D
        {
            CullMask = source.CullMask, KeepAspect = source.KeepAspect,
            Environment = source.Environment, Attributes = source.Attributes
        };
        switch (source.Projection)
        {
            case Camera3D.ProjectionType.Orthogonal:
                camera.SetOrthogonal(source.Size, source.Near, source.Far);
                break;
            case Camera3D.ProjectionType.Frustum:
                camera.SetFrustum(source.Size, new Vector2(-source.FrustumOffset.X, source.FrustumOffset.Y), source.Near, source.Far);
                break;
            default:
                camera.SetPerspective(source.Fov, source.Near, source.Far);
                break;
        }
        Vector3 Reflect(Vector3 vector) => vector - 2 * _normal.Dot(vector) * _normal;
        Transform3D view = source.GetCameraTransform();
        var basis = new Basis(-Reflect(view.Basis.X), Reflect(view.Basis.Y), Reflect(view.Basis.Z));
        viewport.AddChild(camera);
        camera.GlobalTransform = new Transform3D(basis, _planeOrigin + Reflect(_cameraOrigin - _planeOrigin));
        camera.MakeCurrent();
        return camera;
    }

    internal Image Resolve(Image mirrored, Image depth, Image? foregroundDepth, float roughness, float fresnel)
    {
        int width = mirrored.GetWidth(), height = mirrored.GetHeight();
        if (depth.GetSize() != mirrored.GetSize() ||
            foregroundDepth != null && foregroundDepth.GetSize() != mirrored.GetSize())
            throw new InvalidOperationException("Reflection color and depth have different sizes.");
        mirrored.Convert(Image.Format.Rgba8);
        byte[] color = mirrored.GetData();
        var depths = MemoryMarshal.Cast<byte, float>(depth.GetData());
        var foreground = MemoryMarshal.Cast<byte, float>(foregroundDepth?.GetData() ?? Array.Empty<byte>());
        byte[] normalized = new byte[checked(color.Length * sizeof(float))];
        var pixels = MemoryMarshal.Cast<byte, float>(normalized);
        var coverage = new float[width * height];
        for (int y = 0; y < height; y++)
        {
            Vector3 start = _start + _vertical * ((y + .5f) / height);
            for (int x = 0; x < width; x++)
            {
                Vector3 surface = start + _horizontal * ((x + .5f) / width);
                Vector3 origin = _orthographic ? surface : _cameraOrigin;
                Vector3 ray = _orthographic ? _forward : (surface - _cameraOrigin).Normalized();
                float incident = -_normal.Dot(ray);
                if (incident <= .00001f) continue;
                float distance = _normal.Dot(origin - _planeOrigin) / incident;
                if (distance <= 0) continue;
                Vector3 local = _inversePlane * (origin + ray * distance);
                int destination = y * width + x;
                float planeDepth = distance * ray.Dot(_forward);
                bool occluded = !foreground.IsEmpty && float.IsFinite(foreground[destination]) &&
                    foreground[destination] > 0 && foreground[destination] < planeDepth - .001f;
                if (!occluded && Math.Abs(local.X) <= _halfSize.X && Math.Abs(local.Z) <= _halfSize.Y)
                    coverage[destination] = Mathf.Lerp(1, MathF.Pow(1 - Math.Clamp(incident, 0, 1), 5), fresnel);
                int sample = y * width + width - x - 1;
                if (!float.IsFinite(depths[sample]) || depths[sample] <= planeDepth || color[sample * 4 + 3] == 0) continue;
                int pixel = sample * 4;
                Color value = new Color(color[pixel] / 255f, color[pixel + 1] / 255f,
                    color[pixel + 2] / 255f, color[pixel + 3] / 255f).SrgbToLinear();
                pixels[destination * 4] = value.R;
                pixels[destination * 4 + 1] = value.G;
                pixels[destination * 4 + 2] = value.B;
                pixels[destination * 4 + 3] = value.A;
            }
        }
        int radius = Mathf.RoundToInt(roughness * 24 * Math.Min(width, height) / 720);
        if (radius > 0)
        {
            using var image = Image.CreateFromData(width, height, false, Image.Format.Rgbaf, normalized);
            using var filters = new CompositePixelFilters();
            using var blurred = filters.blur(image, radius);
            normalized = blurred.GetData();
            pixels = MemoryMarshal.Cast<byte, float>(normalized);
        }
        for (int index = 0; index < coverage.Length; index++) pixels[index * 4 + 3] *= coverage[index];
        return Image.CreateFromData(width, height, false, Image.Format.Rgbaf, normalized);
    }
}

public partial class CompositingEvaluator
{
    private CompositeBuffer? SceneReflections(Resource document, Settings settings, double time, Image? mask, CompositeBuffer? occluder)
    {
        var layer = _documents.layer_resource(document, Value(settings, "layer_id", "").AsString());
        if (layer == null || SceneRenderer == null || !Value(Options(layer), "live_scene", false).AsBool())
            return Fail("Scene Reflections needs a linked Kiwi scene layer.");
        if (!Value(settings, "enabled", true).AsBool()) return Transparent(document, time);
        float Read(string key, float fallback)
        {
            float value = Value(settings, key, fallback).AsSingle();
            return float.IsFinite(value) ? Math.Clamp(value, 0, 1) : fallback;
        }
        string path = Text(layer, "source_path");
        var options = new CompositeSceneRenderHost.ReflectionOptions(Value(settings, "receiver", "").AsString(),
            Read("roughness", .1f), Read("fresnel", .25f));
        if (!ResolveCgiCamera(document, settings, time, out var calibrated)) return null;
        var frame = SceneRenderer.Frame(path, source_time_for_layer(layer, time), Canvas(document),
            CompositeSceneRenderHost.Pass.Reflection, reflection: options, quality: SceneQuality(document), calibrated: calibrated,
            receiverDepth: occluder != null);
        if (frame.Frame is not { } image) return Fail(frame.Error);
        byte[] bytes = image.GetData();
        var pixels = MemoryMarshal.Cast<byte, float>(bytes);
        var tint = Value(settings, "tint", Colors.White).AsColor().SrgbToLinear();
        float opacity = Read("opacity", .65f) * Math.Clamp(tint.A, 0, 1);
        for (int index = 0; index < pixels.Length; index += 4)
        {
            pixels[index] *= tint.R;
            pixels[index + 1] *= tint.G;
            pixels[index + 2] *= tint.B;
            pixels[index + 3] *= opacity;
        }
        var result = Image.CreateFromData(image.GetWidth(), image.GetHeight(), false, Image.Format.Rgbaf, bytes);
        if (mask != null)
        {
            using var unmasked = result;
            result = _pixels.apply_matte(unmasked, mask);
        }
        var buffer = Buffer(result, time, "scene_reflections:" + path, document);
        if (calibrated is { } shot && shot.Lens.HasDistortion) buffer.LensMapping = (shot.Lens, false);
        if (frame.Overlay is { } warning) buffer.InputInterpretation = warning.Summary;
        return OccludeCatcher(document, settings, buffer, frame, occluder);
    }
}
