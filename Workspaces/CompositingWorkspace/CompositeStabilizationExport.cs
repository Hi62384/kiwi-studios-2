using Godot;
using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

public partial class CompositeWorkspaceExporter
{
    private static double OutputFrameRate(Resource document)
    {
        using var settings = document.Get("render_settings").AsGodotDictionary();
        double output = settings.GetValueOrDefault("output_frame_rate", 0.0).AsDouble();
        return double.IsFinite(output) && output > 0 ? Math.Clamp(output, 1, 240) : document.Get("frame_rate").AsDouble();
    }

    private async Task SaveStabilization(Resource document, string layerId, string destination, CancellationToken cancellation)
    {
        using var rules = new CompositingDocument();
        var layer = rules.layer_resource(document, layerId);
        if (layer == null || layer.Get("kind").AsInt32() != (int)CompositeLayer.Kind.Video)
            throw new InvalidOperationException("Select a video layer to save its stabilization transforms.");
        using var settings = layer.Get("settings").AsGodotDictionary();
        if (settings.GetValueOrDefault("tracking_mode", 0).AsInt32() != 2)
            throw new InvalidOperationException("Enable stabilization on this video layer first.");
        double fps = OutputFrameRate(document);
        double duration = document.Get("duration").AsDouble();
        double start = Math.Max(0, layer.Get("start_time").AsDouble());
        double end = layer.Get("end_time").AsDouble();
        end = end >= 0 ? Math.Min(end, duration) : duration;
        if (!double.IsFinite(fps) || !double.IsFinite(start) || !double.IsFinite(end) || fps <= 0 ||
            end <= start || end * fps > int.MaxValue)
            throw new InvalidOperationException("The stabilized clip's output range is invalid.");
        int first = (int)Math.Ceiling(start * fps - 1e-7);
        int last = (int)Math.Ceiling(end * fps - 1e-7);
        if (last <= first) throw new InvalidOperationException("The stabilized clip has no frames at this output rate.");
        var path = ProjectSettings.GlobalizePath(destination);
        if (Path.GetDirectoryName(path) is { Length: > 0 } folder) Directory.CreateDirectory(folder);
        string staging = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        int valid = 0;
        try
        {
            using var evaluator = new CompositingEvaluator();
            using (var stream = new FileStream(staging, FileMode.CreateNew, System.IO.FileAccess.Write, FileShare.None))
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                writer.WriteString("format", "kiwi-stabilization-1");
                writer.WriteString("matrix", "Row-major 3x3 homography from stabilized normalized canvas coordinates to the unstabilized canvas, before inverse layer placement");
                writer.WriteString("footage", layer.Get("source_path").AsString());
                writer.WriteString("tracking_project", settings.GetValueOrDefault("tracking_path", "").AsString());
                writer.WriteString("layer", layer.Get("name").AsString());
                writer.WriteNumber("start_seconds", start);
                writer.WriteNumber("end_seconds", end);
                writer.WriteNumber("output_fps", fps);
                writer.WriteNumber("source_offset_seconds", layer.Get("source_time_offset").AsDouble());
                writer.WriteNumber("playback_speed", layer.Get("playback_speed").AsDouble());
                var canvas = document.Get("canvas_size").AsVector2I();
                writer.WriteNumber("canvas_width", canvas.X);
                writer.WriteNumber("canvas_height", canvas.Y);
                writer.WriteStartArray("frames");
                for (int index = first; index < last; index++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    double time = index / fps;
                    var transform = evaluator.TrackingProjection(document, layer, time);
                    bool hasProjection = transform?.Length == 9 && Array.TrueForAll(transform, double.IsFinite);
                    writer.WriteStartObject();
                    writer.WriteNumber("timeline_seconds", time);
                    writer.WriteNumber("source_seconds", evaluator.source_time_for_layer(layer, time));
                    writer.WriteBoolean("valid", hasProjection);
                    if (hasProjection)
                    {
                        valid++;
                        writer.WriteStartArray("output_to_source");
                        foreach (double coefficient in transform!) writer.WriteNumberValue(coefficient);
                        writer.WriteEndArray();
                    }
                    writer.WriteEndObject();
                    if ((index - first + 1) % 12 == 0)
                    {
                        writer.Flush();
                        Report($"Writing stabilization {index - first + 1} / {last - first}");
                        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                    }
                }
                writer.WriteEndArray();
                writer.WriteNumber("valid_frames", valid);
                writer.WriteEndObject();
            }
            if (valid == 0) throw new InvalidOperationException("The linked tracking project has no usable stabilization samples.");
            cancellation.ThrowIfCancellationRequested();
            File.Move(staging, path, true);
        }
        finally
        {
            if (File.Exists(staging)) File.Delete(staging);
        }
    }
}
