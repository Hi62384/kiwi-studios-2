using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

internal static class ParticleCpuBakeJob
{
    internal readonly record struct Result(ParticleCpuBake? Bake, string Error);

    internal static async Task<Result> Run(Node owner, ActorTimelineEditor editor, ActorData actor, string emitterId,
        double from, double to, string path, Action<string> status)
    {
        if (!GodotObject.IsInstanceValid(editor) || editor.canvas == null || editor.exporting ||
            editor.HasMeta(ParticleCpuBake.BakingMarker) || editor.physics._baking_actor.Length > 0 ||
            editor.physics._baking_actors.Count > 0 || !double.IsFinite(from) || !double.IsFinite(to) ||
            to <= from || to - from > ParticleCpuBake.MaximumDuration)
            return new(null, "Stop other capture/bake operations and choose a valid interval of at most 30 seconds.");
        var model = editor.model;
        var clip = model.clip_for_actor_id(actor.id);
        if (clip == null || from < clip.start_time || to > clip.start_time + clip.duration || path.Length == 0)
            return new(null, "The interval must be inside the selected actor clip.");
        string destination = ProjectSettings.GlobalizePath(path);
        if (System.IO.Path.GetExtension(destination).ToLowerInvariant() != ".res")
            return new(null, "Choose a binary .res destination.");
        string staging = destination + "." + Guid.NewGuid().ToString("N") + ".res";
        ParticleCpuBake? unsaved = null;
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
        var dialog = new AcceptDialog { Title = "Baking CPU motion", OkButtonText = "Cancel" };
        var message = new Label { Text = "Preparing…", CustomMinimumSize = new Vector2(330, 0) };
        dialog.AddChild(message);
        owner.AddChild(dialog);
        dialog.Confirmed += () => cancelled = true;
        dialog.Canceled += () => cancelled = true;
        dialog.PopupCentered();
        editor.playing = false;
        editor.SetMeta(ParticleCpuBake.BakingMarker, true);
        int frames = (int)Math.Ceiling((to - from) * ParticleCpuBake.SampleRate) + 1;
        try
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            var offsets = new List<int>(frames + 1) { 0 };
            bool worldSpace = false;
            for (int index = 0; index < frames; index++)
            {
                if (cancelled || !Same()) return new(null, "Bake cancelled or scene changed; previous bake preserved.");
                double time = Math.Min(to, from + index / (double)ParticleCpuBake.SampleRate);
                // Clip ends are exclusive in the scene evaluator.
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
                if (editor._runtime_for_clip(clip.id) is not ActorRuntime { ParticleEmitters: { } effect } ||
                    !effect.CaptureCpuFrame(emitterId, writer, out var frameWorld))
                    return new(null, "The selected layer must remain a CPU emitter for the entire bake.");
                if (index == 0) worldSpace = frameWorld;
                else if (frameWorld != worldSpace) return new(null, "Local/world coordinates cannot switch during a single motion bake.");
                if (stream.Length > ParticleCpuBake.MaximumBytes)
                    return new(null, "Motion bake exceeds 8 MiB. Shorten the interval or lower particle/trail capacity.");
                offsets.Add((int)stream.Position);
                string progress = $"Baking {index + 1}/{frames} · {stream.Length / 1024} KiB";
                if (GodotObject.IsInstanceValid(message)) message.Text = progress;
                if (index % 8 == 0) status(progress);
                // Yield between samples so cancellation and UI remain responsive.
                await editor.ToSignal(editor.GetTree(), SceneTree.SignalName.ProcessFrame);
            }
            if (cancelled || !Same() || ParticleCpuBakeDependencies.Signature(model) != signature)
                return new(null, "Scene inputs changed during bake; previous bake preserved.");
            var bake = unsaved = new ParticleCpuBake
            {
                dependency = signature, from = from, to = to, world_space = worldSpace,
                payload = stream.ToArray(), offsets = offsets.ToArray()
            };
            if (ResourceSaver.Save(bake, staging, ResourceSaver.SaverFlags.Compress) != Error.Ok)
                return new(null, "Cannot write the CPU motion bake resource.");
            if (cancelled || !Same()) return new(null, "Bake cancelled or scene changed; previous bake preserved.");
            File.Move(staging, destination, true);
            bake.TakeOverPath(path);
            unsaved = null;
            return new(bake, "");
        }
        catch (Exception error)
        {
            return new(null, "Motion bake failed: " + error.Message);
        }
        finally
        {
            unsaved?.Dispose();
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
