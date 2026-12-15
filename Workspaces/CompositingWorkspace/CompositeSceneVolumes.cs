using Godot;
using System;
using System.Runtime.InteropServices;
using Settings = Godot.Collections.Dictionary;

internal partial class CompositeSceneRenderHost
{
    private void BeginVolumetricCapture(SubViewport viewport, Camera3D camera)
    {
        var original = camera.Environment;
        var world = viewport.FindWorld3D();
        var source = original ?? world?.Environment ?? world?.FallbackEnvironment;
        var environment = source?.Duplicate() as Godot.Environment ?? new Godot.Environment();
        _restorePass.Add(() =>
        {
            if (IsInstanceValid(camera)) camera.Environment = original;
            environment.Dispose();
        });
        environment.VolumetricFogTemporalReprojectionEnabled = false;
        camera.Environment = environment;
        foreach (string name in new[] { "KiwiEnvironmentWorld", "KiwiFogEnvironment" })
        {
            if (viewport.GetNodeOrNull<Node>(name) is not { } coordinator || !coordinator.IsProcessing()) continue;
            coordinator.SetProcess(false);
            _restorePass.Add(() => { if (IsInstanceValid(coordinator)) coordinator.SetProcess(true); });
        }
        HideCanvasLayers(viewport);
        AttachCapture(camera, CompositeGeometryCapture.Data.Color);
    }

    private static Image VolumetricDifference(CompositeGeometryCapture.RenderBytes fogged, CompositeGeometryCapture.RenderBytes clear)
    {
        if (fogged.Size != clear.Size) throw new InvalidOperationException("Volumetric frames have different dimensions.");
        var a = MemoryMarshal.Cast<byte, float>(fogged.Data);
        var b = MemoryMarshal.Cast<byte, float>(clear.Data);
        for (int pixel = 0; pixel < a.Length; pixel += 4)
        {
            bool changed = false;
            for (int channel = pixel; channel < pixel + 3; channel++)
            {
                float difference = a[channel] - b[channel];
                a[channel] = float.IsFinite(difference) ? difference : 0;
                changed |= Math.Abs(a[channel]) > .00001f;
            }
            a[pixel + 3] = changed ? 1 : 0;
        }
        return Image.CreateFromData(fogged.Size.X, fogged.Size.Y, false, Image.Format.Rgbaf, fogged.Data);
    }
}

public partial class CompositingEvaluator
{
    private CompositeBuffer? SceneVolumetrics(Resource document, Settings settings, double time)
    {
        var layer = _documents.layer_resource(document, Value(settings, "layer_id", "").AsString());
        if (layer == null || SceneRenderer == null || !Value(Options(layer), "live_scene", false).AsBool())
            return Fail("Scene Volumetrics needs a linked Kiwi scene layer.");
        string path = Text(layer, "source_path");
        var frame = SceneRenderer.Frame(path, source_time_for_layer(layer, time), Canvas(document),
            CompositeSceneRenderHost.Pass.Volumetric, quality: SceneQuality(document));
        if (frame.Frame == null) return Fail(frame.Error);
        var result = Buffer((Image)frame.Frame.Duplicate(), time, "scene_volumetrics:" + path, document);
        result.channel_layout = CompositeSurfaceNodes.VolumetricLayout;
        return result;
    }
}
