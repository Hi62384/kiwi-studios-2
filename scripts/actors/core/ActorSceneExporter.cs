using Godot;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class ActorSceneExporter : RefCounted
{
    public static Variant render(ActorTimelineEditor editor, string destination, int width, int height, int fps) =>
        render(editor, destination, width, height, fps, default, new Settings());

    public static Variant render(ActorTimelineEditor editor, string destination, int width, int height, int fps, Variant progress) =>
        render(editor, destination, width, height, fps, progress, new Settings());

    public static Variant render(ActorTimelineEditor editor, string destination, int width, int height, int fps,
        Variant progress, Settings options) =>
        GodotAsyncResult.StartVariant(Render(editor, destination, width, height, fps, progress, options));

    internal static async Task<Variant> Render(ActorTimelineEditor editor, string destination, int width, int height,
        int fps, Variant progress, Settings options)
    {
        using var operations = new ActorSceneExportOperations();
        var tree = editor.GetTree();
        var job = operations.prepare(editor, destination, width, height, fps, options);
        string error = job["error"].AsString();
        if (error.Length > 0)
            return error;

        int count = job["input_count"].AsInt32();
        int samples = job["samples"].AsInt32();
        int frames = job["frame_count"].AsInt32();
        double duration = editor.Get("video_duration").AsDouble();
        var viewport = job["viewport"].As<SubViewport>();
        var fallback = job["free_camera"].As<Camera3D>();
        var edits = new Dictionary<(string Edit, string Source, double Time), Texture2D>();
        viewport.SetMeta(ActorVideo.RenderFootageEdits, Callable.From<string, string, double, Variant>((edit, source, time) =>
            edits.TryGetValue((edit, source, Math.Round(time, 6)), out var texture) ? Variant.From(texture) : default));

        try
        {
            for (int frame = 0; frame < count; frame++)
            {
                if (!ProjectFileThumbnailRequest.Current(editor))
                {
                    error = "The scene closed before rendering finished.";
                    break;
                }

                operations.begin_frame(editor, job, frame);
                double time = editor.canvas!.playhead;
                edits.Clear();
                error = await WaitVideoFrames(editor, tree, operations, time, Math.Max(width, height), edits);
                if (error.Length > 0) break;

                editor._evaluate_runtimes();
                while (editor.physics.Get("pending").AsBool() && ProjectFileThumbnailRequest.Current(editor))
                {
                    await editor.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                    if (ProjectFileThumbnailRequest.Current(editor))
                        editor._evaluate_runtimes();
                }

                if (!ProjectFileThumbnailRequest.Current(editor))
                {
                    error = "The scene closed before rendering finished.";
                    break;
                }
                operations.render_camera_for_time(editor, viewport, fallback, time);
                error = await WaitEnvironment(editor, tree, operations);
                if (error.Length > 0) break;

                operations.synchronize_frame(editor, job);
                if (frame % samples == 0)
                {
                    double from = (double)(frame / samples) / fps;
                    double to = Math.Min(from + 1.0 / fps, duration);
                    operations.capture_thunder(editor,
                        viewport.GetNodeOrNull<EnvironmentWorldOverride>("KiwiEnvironmentWorld")?.WeatherOwner,
                        from, to);
                }
                if (DisplayServer.GetName() == "headless")
                {
                    await editor.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                    await editor.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                }
                else
                {
                    for (int pass = 0; pass < (frame == 0 ? 6 : 2); pass++)
                        await editor.ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                }

                if (!ProjectFileThumbnailRequest.Current(editor))
                {
                    error = "The scene closed before rendering finished.";
                    break;
                }
                error = operations.save_frame(editor, job, frame);
                if (error.Length > 0) break;
                if ((frame + 1) % samples == 0)
                    Report(progress, (frame + 1) / samples, frames, "Rendering");
                await editor.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            }
        }
        catch (System.Exception exception)
        {
            error = exception.Message;
        }
        finally
        {
            if (GodotObject.IsInstanceValid(viewport)) viewport.RemoveMeta(ActorVideo.RenderFootageEdits);
            if (ProjectFileThumbnailRequest.Current(editor))
                operations.restore(editor, job);
        }
        if (error.Length > 0)
        {
            operations.cleanup_frames(job["frame_directory"].AsString(), count);
            return error;
        }

        Report(progress, frames, frames, "Encoding");
        error = operations.start_encoding(editor, job);
        if (error.Length > 0)
            return error;
        while (operations.encoding_running(job))
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        return operations.finish_encoding(job);
    }

    public static double temporal_sample_time(int frame, int samples, int fps, double shutter)
    {
        using var operations = new ActorSceneExportOperations();
        return operations.temporal_sample_time(frame, samples, fps, shutter);
    }

    public static Camera3D? _render_camera_for_time(ActorTimelineEditor editor, SubViewport viewport, Camera3D? fallback, double time)
    {
        using var operations = new ActorSceneExportOperations();
        return operations.render_camera_for_time(editor, viewport, fallback, time);
    }

    private static async Task<string> WaitEnvironment(ActorTimelineEditor editor, SceneTree tree, ActorSceneExportOperations operations)
    {
        using var actors = operations.environment_targets(editor);
        if (actors.Count == 0)
            return "";
        ulong deadline = Time.GetTicksMsec() + 90000;
        while (ProjectFileThumbnailRequest.Current(editor))
        {
            using var state = operations.environment_status(actors);
            string error = state["error"].AsString();
            if (error.Length > 0 || state["ready"].AsBool())
                return error;
            if (Time.GetTicksMsec() >= deadline)
                return "Timed out preparing environment geometry for the export camera.";
            await editor.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        }
        return "The scene closed before rendering finished.";
    }

    private static async Task<string> WaitVideoFrames(ActorTimelineEditor editor, SceneTree tree,
        ActorSceneExportOperations operations, double time, int axis,
        Dictionary<(string Edit, string Source, double Time), Texture2D> edits)
    {
        using var targets = operations.video_targets(editor, time);
        foreach (var value in targets)
        {
            using var target = value.AsGodotDictionary();
            string path = target["path"].AsString();
            string edit = target.GetValueOrDefault("edit", "").AsString();
            double localTime = target["time"].AsDouble();
            ulong deadline = Time.GetTicksMsec() + 30000;
            if (edit.Length > 0)
            {
                var key = (edit, path, Math.Round(localTime, 6));
                if (edits.ContainsKey(key)) continue;
                while (ProjectFileThumbnailRequest.Current(editor))
                {
                    var prepared = ActorVideo.manager().FootageHost().ActorFootage.Frame(edit, path, localTime,
                        Math.Clamp(axis, 1, 4096), CompositeSceneRenderHost.Quality.Final);
                    if (prepared.Texture != null)
                    {
                        edits.Add(key, prepared.Texture);
                        break;
                    }
                    if (!CompositeSceneRenderHost.Pending(prepared.Error)) return prepared.Error;
                    if (Time.GetTicksMsec() >= deadline) return $"Timed out preparing {edit.GetFile()}.";
                    await editor.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                }
                if (!edits.ContainsKey(key)) return "The scene closed before rendering finished.";
                continue;
            }
            while (ActorVideo.frame(path, localTime, true) == null)
            {
                if (!ProjectFileThumbnailRequest.Current(editor))
                    return "The scene closed before rendering finished.";
                if (Time.GetTicksMsec() >= deadline)
                    return $"Timed out decoding a video frame from {path.GetFile()}.";
                await editor.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            }
        }
        return "";
    }

    public static void _cleanup_frames(string directory, int count)
    {
        using var operations = new ActorSceneExportOperations();
        operations.cleanup_frames(directory, count);
    }

    public static string _audio_source(Variant value, string temporary_directory, int index)
    {
        using var operations = new ActorSceneExportOperations();
        return operations.audio_source(value, temporary_directory, index);
    }

    public static string _audio_filter(ActorData actor, ActorClip clip, int index, double duration)
    {
        using var operations = new ActorSceneExportOperations();
        return operations.audio_filter(actor, clip, index, duration);
    }

    private static void Report(Variant progress, int done, int total, string stage)
    {
        using var args = new GArray { done, total, stage };
        EngineVariantDispatch.InvokeCallable(progress, args);
    }
}
