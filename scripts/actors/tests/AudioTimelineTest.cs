using Godot;
using System;
using System.Buffers.Binary;
using Settings = Godot.Collections.Dictionary;

public partial class AudioTimelineTest : Node
{
    private int _checks;

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool passed, string label)
    {
        if (!passed)
            throw new InvalidOperationException(label);
        _checks++;
        GD.Print("PASS ", label);
    }

    private static bool Playing(ActorAudioSystem system, ActorClip clip) =>
        system.players.TryGetValue(clip.id, out var value) && value.As<AudioStreamPlayer>() is { Playing: true };

    private async void Run()
    {
        int result = 1;
        string path = $"user://actor_audio_{ActorData.new_id()}.wav";
        ActorAudioSystem? playback = null;
        ActorTimelineEditor? editor = null;
        using var model = new ActorTimeline();
        using var registry = new ActorRegistry();
        using var stream = new AudioStreamWav { Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = 44100 };
        try
        {
            var data = new byte[88200 * 2];
            for (int frame = 0; frame < 88200; frame++)
                BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(frame * 2), (short)(Math.Sin(frame * .05) * 12000));
            stream.Data = data;
            Check(stream.SaveToWav(path) == Error.Ok, "Fixture audio saves");
            BasicActors.register_all(registry);
            var definition = registry.get_definition("audio") ?? throw new InvalidOperationException("Missing audio actor definition.");
            var clip = model.create_actor(definition, 1, new Settings { ["audio"] = path })
                ?? throw new InvalidOperationException("Could not create audio actor.");
            Check(Mathf.IsEqualApprox(clip.duration, 2), "Audio actor starts at the source length");
            model.trim_clip(clip.id, 1.5, 1.5);
            Check(Mathf.IsEqualApprox(clip.source_offset, .5), "Left trim advances the source offset");
            model.trim_clip(clip.id, 1.5, 2);
            Check(Mathf.IsEqualApprox(clip.duration, 1.5), "Trim cannot extend beyond source audio");
            var actor = model.actor_for_id(clip.actor_id) ?? throw new InvalidOperationException("Missing actor.");
            model.edit_property(actor, definition, "speed", 2.0);
            Check(Mathf.IsEqualApprox(clip.duration, .75), "Double speed halves clip duration");
            Check(!model.can_place_group(Placement(clip, 2, .5)), "Placement refuses excess source duration");
            Check(!model.can_place_group(Placement(clip, .75, -.1)), "Placement refuses negative offsets");
            using var batch = new ActorPropertyBatch { model = model, registry = registry };
            batch.preview(actor, "speed", 1.0);
            Check(Mathf.IsEqualApprox(clip.duration, 1.5), "Speed preview changes clip duration");
            batch.finish(actor, "speed", 2.0, 1.0);
            model.history.Undo();
            Check(Mathf.IsEqualApprox(clip.duration, .75) && Mathf.IsEqualApprox(clip.playback_speed, 2),
                "Undo restores speed and duration");
            model.history.Redo();
            Check(Mathf.IsEqualApprox(clip.duration, 1.5), "Redo restores the edited duration");
            Check(Mathf.IsEqualApprox(actor.get_value("pitch").AsDouble(), 1), "Playback speed preserves the authored pitch setting");

            var loaded = ActorAudio.source(path) ?? throw new InvalidOperationException("The WAV source could not be loaded.");
            var wave = ActorAudioSystem._decode(loaded);
            Check(wave.Length == 4096 && wave[100] > .1, "Waveform contains sample peaks");
            playback = new ActorAudioSystem();
            AddChild(playback);
            playback.synchronize(model, 1.6, true);
            Check(Playing(playback, clip), "Timeline playback starts the audio actor");
            playback.synchronize(model, 1.6, false);
            Check(!Playing(playback, clip), "Pause stops actor playback");
            playback.scrub(model, 1.6);
            Check(Playing(playback, clip), "Scrubbing previews the audio actor");
            playback.scrub(model, 1.55);
            Check(Playing(playback, clip), "Scrubbing backward restarts the preview");
            playback._Process(.13);
            Check(!Playing(playback, clip), "Scrub audio stops after the preview window");
            playback.scrub(model, clip.start_time + clip.duration - .02);
            playback._Process(.03);
            Check(!Playing(playback, clip), "Scrub at clip end respects the trim");
            playback.scrub(model, 0);
            Check(!Playing(playback, clip), "Scrubbing outside a clip is silent");
            actor.values["muted"] = true;
            playback.scrub(model, 1.6);
            Check(!Playing(playback, clip), "Muted clips are silent during scrubbing");
            actor.values["muted"] = false;
            playback.scrub(model, 1.6);
            playback.synchronize(model, 1.6, true);
            playback._Process(.2);
            Check(Playing(playback, clip), "Starting playback cancels scrub timeout");
            model.edit_property(actor, definition, "audio", default);
            playback.synchronize(model, 1.6, true);
            Check(playback.players.Count == 0, "Clearing a source removes its native player");
            model.history.Undo();
            Check(Mathf.IsEqualApprox(clip.duration, 1.5) && Mathf.IsEqualApprox(clip.source_offset, .5),
                "Undo restores clip timing after clearing the source");
            var right = model.split_clip(clip.id, clip.start_time + .5);
            Check(right != null && Mathf.IsEqualApprox(right.source_offset, 1)
                && Mathf.IsEqualApprox(clip.duration + right.duration, 1.5), "Split preserves contiguous source timing");
            model.history.Undo();
            Check(model.clips.Count == 1 && Mathf.IsEqualApprox(clip.duration, 1.5), "Split undoes as one operation");

            editor = GD.Load<PackedScene>("res://Workspaces/SceneWorkspace/Timeline.tscn").Instantiate<ActorTimelineEditor>();
            AddChild(editor);
            editor.Size = new Vector2(1000, 240);
            var editorDefinition = editor.registry.get_definition("audio") ?? throw new InvalidOperationException("Missing editor audio definition.");
            var displayed = editor.model.create_actor(editorDefinition, 0, new Settings { ["audio"] = path })
                ?? throw new InvalidOperationException("Could not create the timeline audio actor.");
            var editorPlayback = editor.audio_system ?? throw new InvalidOperationException("Missing timeline audio system.");
            editor.canvas!.EmitSignal(ActorTimelineCanvas.SignalName.time_selected, .5);
            Check(Playing(editorPlayback, displayed), "The timeline playhead triggers audio scrubbing");
            editorPlayback._Process(.13);
            Check(!Playing(editorPlayback, displayed), "Timeline scrub stops after the preview duration");
            ulong deadline = Time.GetTicksMsec() + 5000;
            float[] envelope = editorPlayback.waveform(loaded);
            while (envelope.Length == 0 && Time.GetTicksMsec() < deadline)
            {
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                envelope = editorPlayback.waveform(loaded);
            }
            Check(envelope.Length == 4096, "Timeline receives the background waveform envelope");
            result = 0;
        }
        catch (Exception error) { GD.PushError(error.ToString()); }
        finally
        {
            editor?.QueueFree();
            playback?.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            model.history.ClearHistory();
            DirAccess.RemoveAbsolute(path);
            GD.Print($"Audio timeline: {_checks} checks, {result} failures");
            GetTree().Quit(result);
        }
    }

    private static Settings Placement(ActorClip clip, double duration, double offset) =>
        new() { [clip.id] = new Settings { ["start"] = clip.start_time, ["duration"] = duration, ["offset"] = offset, ["layer"] = clip.layer } };
}
