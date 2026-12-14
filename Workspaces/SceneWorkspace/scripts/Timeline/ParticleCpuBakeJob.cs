using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

internal static class ParticleCpuBakeJob
{
    internal readonly record struct Result(ParticleCpuBake? Bake, string Error);
    internal readonly record struct StackResult(ParticleStackBakeManifest? Manifest, string Error);
    private readonly record struct CaptureResult(Resource? Resource, string Error);

    private sealed class Buffer : IDisposable
    {
        internal readonly MemoryStream Stream = new();
        internal readonly BinaryWriter Writer;
        internal readonly List<int> Offsets;
        internal bool World;
        internal Buffer(int frames)
        {
            Writer = new BinaryWriter(Stream);
            Offsets = new List<int>(frames + 1) { 0 };
        }
        public void Dispose() { Writer.Dispose(); Stream.Dispose(); }
        internal ParticleCpuBake Bake(string signature, double from, double to) => new()
        {
            dependency = signature, from = from, to = to, world_space = World,
            payload = Stream.ToArray(), offsets = Offsets.ToArray()
        };
    }

    internal static async Task<Result> Run(Node owner, ActorTimelineEditor editor, ActorData actor, string emitterId,
        double from, double to, string path, Action<string> status)
    {
        var result = await Capture(owner, editor, actor, new[] { emitterId }, false, from, to, path, status);
        return new(result.Resource as ParticleCpuBake, result.Error);
    }

    internal static async Task<StackResult> RunStack(Node owner, ActorTimelineEditor editor, ActorData actor,
        double from, double to, string path, Action<string> status)
    {
        using var stack = actor.get_value(ParticleEmitterStack.Property, new Settings()).AsGodotDictionary();
        string[] ids = ParticleStackBakeManifest.Eligible(stack);
        if (!ParticleStackBakeManifest.CanCapture(stack)) return new(null, "Add a fixed-step CPU emitter or an event graph before baking the stack.");
        if (actor.animation_tracks.Any(track => track != null &&
            track.path is ["emitter_stack", "rows", _, "backend" or "render_mode"]))
            return new(null, "Remove animated backend or layer-type switches before baking a complete stack.");
        var result = await Capture(owner, editor, actor, ids, true, from, to, path, status);
        return new(result.Resource as ParticleStackBakeManifest, result.Error);
    }

    private static async Task<CaptureResult> Capture(Node owner, ActorTimelineEditor editor, ActorData actor,
        string[] ids, bool group, double from, double to, string path, Action<string> status)
    {
        if (!GodotObject.IsInstanceValid(editor) || editor.canvas == null || editor.exporting ||
            editor.HasMeta(ParticleCpuBake.BakingMarker) || editor.physics._baking_actor.Length > 0 ||
            editor.physics._baking_actors.Count > 0 || !double.IsFinite(from) || !double.IsFinite(to) ||
            to <= from || to - from > ParticleCpuBake.MaximumDuration ||
            !group && ids.Length < 1 || ids.Length > ParticleEmitterStack.MaximumEmitters)
            return new(null, "Stop other capture/bake operations and choose a valid interval of at most 30 seconds.");
        var model = editor.model;
        var clip = model.clip_for_actor_id(actor.id);
        if (clip == null || from < clip.start_time || to > clip.start_time + clip.duration || path.Length == 0)
            return new(null, "The interval must be inside the selected actor clip.");
        string destination = ProjectSettings.GlobalizePath(path);
        if (System.IO.Path.GetExtension(destination).ToLowerInvariant() != ".res")
            return new(null, "Choose a binary .res destination.");
        string staging = destination + "." + Guid.NewGuid().ToString("N") + ".res";
        Resource? unsaved = null;
        var captured = new Dictionary<string, ParticleCpuBake>(StringComparer.Ordinal);
        var buffers = new Dictionary<string, Buffer>(StringComparer.Ordinal);
        bool committed = false;
        bool Valid() => GodotObject.IsInstanceValid(owner) && owner.IsInsideTree() &&
            GodotObject.IsInstanceValid(editor) && editor.IsInsideTree() && editor.model == model &&
            model.actor_for_id(actor.id) == actor && model.clip_for_actor_id(actor.id) == clip;
        ulong version = model.history.GetVersion();
        long graphVersion = ParticleLinkedSubgraph.Revision;
        string signature = ParticleCpuBakeDependencies.Signature(model);
        bool Same() => Valid() && model.history.GetVersion() == version && ParticleLinkedSubgraph.Revision == graphVersion;
        double savedTime = editor.canvas.playhead;
        bool savedPlaying = editor.playing;
        bool cancelled = false;
        var dialog = new AcceptDialog { Title = group ? "Baking event and motion stack" : "Baking CPU motion", OkButtonText = "Cancel" };
        var message = new Label { Text = "Preparing…", CustomMinimumSize = new Vector2(330, 0) };
        dialog.AddChild(message);
        owner.AddChild(dialog);
        dialog.Confirmed += () => cancelled = true;
        dialog.Canceled += () => cancelled = true;
        dialog.PopupCentered();
        editor.playing = false;
        editor.SetMeta(ParticleCpuBake.BakingMarker, true);
        int frames = ids.Length == 0 ? 0 : (int)Math.Ceiling((to - from) * ParticleCpuBake.SampleRate) + 1;
        try
        {
            using var authoredStack = actor.get_value(ParticleEmitterStack.Property, new Settings()).AsGodotDictionary();
            using var graphBake = group ? ParticleStackBakeManifest.PrepareGraph(authoredStack) : new Settings();
            long graphBytes = ParticleStackBakeManifest.GraphBytes(graphBake);
            if (graphBytes > ParticleCpuBake.MaximumBytes) return new(null, "Event schedule exceeds the shared 8 MiB budget.");
            foreach (string id in ids) buffers.Add(id, new Buffer(frames));
            for (int index = 0; index < frames; index++)
            {
                if (cancelled || !Same()) return new(null, "Bake cancelled or scene changed; previous bake preserved.");
                double time = Math.Min(to, from + index / (double)ParticleCpuBake.SampleRate);
                editor.canvas!.playhead = Math.Min(time, Math.BitDecrement(clip.start_time + clip.duration));
                editor._evaluate_runtimes();
                int waits = 0;
                while (editor.physics.pending)
                {
                    if (cancelled || !Same() || ++waits > 1800) return new(null, "Physics did not finish preparing; no bake was saved.");
                    await editor.ToSignal(editor.GetTree(), SceneTree.SignalName.ProcessFrame);
                    if (!Same()) return new(null, "Scene changed during bake.");
                    editor._evaluate_runtimes();
                }
                if (editor._runtime_for_clip(clip.id) is not ActorRuntime { ParticleEmitters: { } effect })
                    return new(null, "The selected actor has no particle runtime at this sample.");
                long bytes = graphBytes;
                // Sample the scene once, then capture every layer from that
                // same evaluation. Never reconstruct separately per layer.
                foreach (var (id, buffer) in buffers)
                {
                    if (!effect.CaptureCpuFrame(id, buffer.Writer, out var frameWorld))
                        return new(null, "Layer " + id + " must remain a CPU emitter for the entire bake.");
                    if (index == 0) buffer.World = frameWorld;
                    else if (frameWorld != buffer.World)
                        return new(null, "Local/world coordinates cannot switch during a motion bake.");
                    if ((bytes += buffer.Stream.Length) > ParticleCpuBake.MaximumBytes)
                        return new(null, "Event and motion bake exceeds the shared 8 MiB budget. Shorten the interval or lower particle/trail capacity.");
                    buffer.Offsets.Add((int)buffer.Stream.Position);
                }
                string progress = $"Baking {index + 1}/{frames} · {ids.Length} layer(s) · {bytes / 1024} KiB";
                if (GodotObject.IsInstanceValid(message)) message.Text = progress;
                if (index % 8 == 0) status(progress);
                await editor.ToSignal(editor.GetTree(), SceneTree.SignalName.ProcessFrame);
            }
            if (cancelled || !Same() || ParticleCpuBakeDependencies.Signature(model) != signature)
                return new(null, "Scene inputs changed during bake; previous bake preserved.");
            foreach (var (id, buffer) in buffers)
            {
                captured.Add(id, buffer.Bake(signature, from, to));
                buffer.Dispose(); // release raw stream before saving its resource
            }
            buffers.Clear();
            if (group)
            {
                using var stack = actor.get_value(ParticleEmitterStack.Property, new Settings()).AsGodotDictionary();
                unsaved = ParticleStackBakeManifest.Create(actor.id, stack,
                    actor.type_id.ToString() == "particles_2d", signature, from, to, captured, graphBake);
            }
            else unsaved = captured[ids[0]];
            if (ResourceSaver.Save(unsaved, staging, ResourceSaver.SaverFlags.Compress) != Error.Ok)
                return new(null, "Cannot write the CPU motion bake resource.");
            if (cancelled || !Same()) return new(null, "Bake cancelled or scene changed; previous bake preserved.");
            File.Move(staging, destination, true);
            unsaved.TakeOverPath(path);
            committed = true;
            return new(unsaved, "");
        }
        catch (Exception error)
        {
            return new(null, "Motion bake failed: " + error.Message);
        }
        finally
        {
            foreach (var buffer in buffers.Values) buffer.Dispose();
            if (!committed)
            {
                if (unsaved is ParticleStackBakeManifest) unsaved.Dispose();
                foreach (var bake in captured.Values) bake.Dispose();
            }
            try { if (File.Exists(staging)) File.Delete(staging); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            if (GodotObject.IsInstanceValid(dialog)) dialog.QueueFree();
            if (GodotObject.IsInstanceValid(editor))
            {
                editor.RemoveMeta(ParticleCpuBake.BakingMarker);
                if (Valid() && editor.canvas != null)
                {
                    editor.canvas.playhead = savedTime;
                    editor.playing = savedPlaying;
                    editor._evaluate_runtimes();
                }
            }
        }
    }
}
