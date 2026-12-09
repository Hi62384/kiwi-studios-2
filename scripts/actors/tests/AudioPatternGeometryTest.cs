using Godot;
using System;
using System.Linq;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class AudioPatternGeometryTest : Node
{
    private int _failures;
    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool passed, string label)
    {
        if (!passed) _failures++;
        GD.Print(passed ? "PASS " : "FAIL ", label);
    }

    private async Task Settle(KiwiAudioWorkspace workspace)
    {
        ulong deadline = Time.GetTicksMsec() + 15000;
        for (int index = 0; index < 5; index++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            while (workspace.jobs.busy() && Time.GetTicksMsec() < deadline)
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
        if (workspace.jobs.busy())
            throw new TimeoutException("Pattern rendering exceeded its deadline.");
    }

    private static bool Equal(double first, double second) => Mathf.IsEqualApprox(first, second);
    private static GArray Notes(ActorData actor) => actor.values["notes"].AsGodotArray();
    private static Settings Note(ActorData actor, int index) => Notes(actor)[index].AsGodotDictionary();
    private static ActorClip Clip(KiwiAudioWorkspace workspace) =>
        workspace.session.primary_clip() ?? throw new InvalidOperationException("No selected pattern clip.");
    private static ActorData Actor(KiwiAudioWorkspace workspace) =>
        workspace.session.primary_actor() ?? throw new InvalidOperationException("No selected pattern actor.");

    private async void Run()
    {
        var workspace = new KiwiAudioWorkspace();
        AudioStreamWav? source = null;
        try
        {
            GetTree().Root.Size = new Vector2I(1440, 1000);
            GetTree().Root.GuiEmbedSubwindows = true;
            AddChild(workspace);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            var samples = new Vector2[4410];
            for (int index = 0; index < samples.Length; index++)
                samples[index] = Vector2.One * (float)(.1 * Math.Sin(Math.Tau * 440 * index / 44100));
            source = KiwiAudioSourceCache.to_wav(samples, 44100);
            workspace.open_source(KiwiAudioDocument.from_source(source, "Imported waveform"));
            await Settle(workspace);
            Check(workspace.session.document.actors[0].values["audio"].As<AudioStream>() == source, "Empty note metadata leaves imported audio unchanged");
            workspace.session.change_tempo(60);
            await Settle(workspace);
            Check(workspace.session.document.actors[0].values["audio"].As<AudioStream>() == source
                && Equal(workspace.session.document.clips[0].duration, .1), "Tempo edits leave imported audio unchanged");
            await SplitAndRetime(workspace);
            await EditNotes(workspace);
            workspace.stop();
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            workspace.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await ToSignal(GetTree().CreateTimer(.1), SceneTreeTimer.SignalName.Timeout);
            source?.Dispose();
            GD.Print("AUDIO_PATTERN_GEOMETRY failures=", _failures);
            GetTree().Quit(_failures);
        }
    }

    private async Task SplitAndRetime(KiwiAudioWorkspace workspace)
    {
        workspace.open_source(KiwiAudioDocument.from_source(default, "Pattern test"));
        workspace.new_pattern(false);
        await Settle(workspace);
        var clip = Clip(workspace);
        var actor = Actor(workspace);
        string original = clip.id;
        actor.values["notes"] = new GArray
        {
            KiwiAudioComposer.new_note(60, 0, 1, .5, 0), KiwiAudioComposer.new_note(64, 2, 1, .5, 0)
        };
        actor.values["notes_dirty"] = true;
        workspace._render_dirty_notes();
        await Settle(workspace);
        Check(Equal(clip.duration, 2), "Four-beat pattern renders two seconds");
        workspace.session.split_selected(1);
        await Settle(workspace);
        string rightId = workspace.session.selected_ids[^1];
        workspace.session.select(rightId);
        clip = Clip(workspace);
        actor = Actor(workspace);
        Check(Equal(clip.source_offset, 1) && Equal(clip.duration, 1), "Split keeps a source-relative right window");
        workspace.session.action("Transpose split", Callable.From(() =>
        {
            Note(actor, 1)["pitch"] = 67;
            actor.values["notes_dirty"] = true;
        }));
        workspace._render_dirty_notes();
        await Settle(workspace);
        Check(Equal(clip.source_offset, 1) && Equal(clip.duration, 1) && Equal(clip.start_time, 1),
            "Editing split notes preserves offset, duration and position");
        Check(Note(workspace.session.document.actor_for_clip(original)!, 1)["pitch"].AsInt32() == 64,
            "Split note edits leave the left source intact");
        workspace.session.action("Stretch right", Callable.From(() => { clip.playback_speed = .5; clip.duration = 2; }));
        actor.values["notes_dirty"] = true;
        workspace._render_dirty_notes();
        await Settle(workspace);
        Check(Equal(clip.playback_speed, .5) && Equal(clip.duration, 2) && Equal(clip.source_offset, 1), "Rerender preserves stretched clip geometry");
        workspace.session.retime_note_sources(60);
        workspace._render_dirty_notes();
        await Settle(workspace);
        clip = workspace.session.document.clip_for_id(rightId)!;
        Check(Equal(clip.start_time, 2) && Equal(clip.source_offset, 2) && Equal(clip.duration, 4) && Equal(clip.playback_speed, .5),
            "Uniform retime scales the musical window and keeps its stretch");
        workspace.session.undo();
        await Settle(workspace);
        clip = workspace.session.document.clip_for_id(rightId)!;
        Check(Equal(workspace.session.document.tempo, 120) && Equal(clip.source_offset, 1) && Equal(clip.duration, 2) && Equal(clip.playback_speed, .5),
            "Tempo undo restores the exact source window");
        workspace.session.redo();
        await Settle(workspace);
        clip = workspace.session.document.clip_for_id(rightId)!;
        Check(Equal(clip.source_offset, 2) && Equal(clip.duration, 4), "Tempo redo restores the scaled source window");
    }

    private async Task EditNotes(KiwiAudioWorkspace workspace)
    {
        workspace.open_source(KiwiAudioDocument.from_source(default, "Undo note length"));
        workspace.new_pattern(false);
        await Settle(workspace);
        var piano = workspace.piano;
        piano.scroll_beat = 4;
        using var insert = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = new Vector2(90, 60) };
        piano._GuiInput(insert);
        await Settle(workspace);
        string clipId = Clip(workspace).id;
        Check(Equal(Actor(workspace).values["pattern_beats"].AsDouble(), 5) && Equal(Clip(workspace).duration, 2.5),
            "Note insertion expands the pattern and its audible duration");
        workspace.session.undo();
        await Settle(workspace);
        Check(Notes(workspace.session.document.actor_for_clip(clipId)!).Count == 0 && Equal(workspace.session.document.clip_for_id(clipId)!.duration, 2),
            "Undo restores the empty pattern and original length");
        workspace.session.redo();
        await Settle(workspace);
        Check(Notes(workspace.session.document.actor_for_clip(clipId)!).Count == 1 && Equal(workspace.session.document.clip_for_id(clipId)!.duration, 2.5),
            "Redo restores the extended length as one action");
        workspace.session.select(clipId);
        piano.selected.Clear();
        piano.selected.Add(Note(Actor(workspace), 0)["id"].AsString());
        piano.copy();
        string before = GD.VarToStr(Notes(Actor(workspace)));
        workspace.session.document.track_for_clip(clipId)["locked"] = true;
        piano.delete_selected();
        piano.paste(8);
        piano.quantize();
        workspace.humanize_notes();
        workspace.arpeggiate_notes();
        workspace.harmonize_notes();
        Check(GD.VarToStr(Notes(Actor(workspace))) == before, "Locked track blocks note toolbar and keyboard edits");
        workspace.session.document.track_for_clip(clipId)["locked"] = false;
        piano.delete_selected();
        await Settle(workspace);
        Check(Notes(Actor(workspace)).Count == 0, "Deleting the last note regenerates the pattern");
        var decoded = KiwiAudioSourceCache.decode(Actor(workspace).values["audio"].As<AudioStream>(), 44100)["samples"].AsVector2Array();
        Check(decoded.Length > 0 && decoded.All(sample => Mathf.IsZeroApprox(sample.X) && Mathf.IsZeroApprox(sample.Y)), "Empty pattern renders silence");
        workspace.session.undo();
        await Settle(workspace);
        workspace.session.redo();
        await Settle(workspace);
        Check(Notes(Actor(workspace)).Count == 0, "Empty note redo refreshes rendered state");
        Check(workspace.session.document.validate().Length == 0, "Edited pattern document remains valid");

        Actor(workspace).values["notes"] = new GArray
        {
            KiwiAudioComposer.new_note(60, .5, .25, .8, 0), KiwiAudioComposer.new_note(64, 1.5, .25, .8, 0)
        };
        piano.selected.Clear();
        piano._original.Clear();
        foreach (var value in piano.notes())
        {
            var note = value.AsGodotDictionary();
            piano.selected.Add(note["id"].AsString());
            piano._original[note["id"]] = note.Duplicate(true);
        }
        piano._drag = "move";
        piano._origin = Vector2.Zero;
        piano._gesture.begin(workspace.session, "Move note group");
        piano._drag_clip = Clip(workspace).id;
        using var motion = new InputEventMouseMotion { Position = new Vector2(-1000, 10000) };
        piano._GuiInput(motion);
        var notes = piano.notes();
        var first = notes[0].AsGodotDictionary();
        var second = notes[1].AsGodotDictionary();
        Check(Mathf.IsZeroApprox(first["start"].AsDouble()) && Equal(second["start"].AsDouble(), 1),
            "Dragging notes past zero preserves their spacing");
        Check(first["pitch"].AsInt32() == 0 && second["pitch"].AsInt32() == 4, "Dragging beyond pitch limits preserves intervals");
        piano._drag = "";
        workspace.session.cancel();
        await Settle(workspace);
        workspace.library.remember_effect("compressor");
        workspace.library.remember_effect("lowpass");
        var ranked = workspace.library.ranked_effects();
        Check(ranked[0]["id"].AsString() == "lowpass" && ranked[1]["id"].AsString() == "compressor", "Recent effects rank first in the browser");
        using var config = new ConfigFile();
        config.Load("user://audio_workspace/library.cfg");
        Check(config.GetValue("library", "recent", new GArray()).AsGodotArray().Contains("effect_lowpass"), "Recent effects persist");
        workspace.session.document.track_for_clip(clipId)["locked"] = true;
        int count = workspace.GetChildCount();
        workspace.add_effect_dialog();
        workspace.effect_chain_dialog();
        Check(workspace.GetChildCount() == count, "Locked track blocks effect editors");
        workspace.session.document.track_for_clip(clipId)["locked"] = false;
        workspace.session.add_track("audio", "Other track");
        string other = workspace.session.selected_track;
        workspace.session.select(clipId);
        int trackIndex = workspace.session.document.tracks.IndexOf(workspace.session.document.track_for_id(other));
        using var selectTrack = new InputEventMouseButton
        {
            ButtonIndex = MouseButton.Left, Pressed = true,
            Position = new Vector2(35, (float)(KiwiAudioTimelineCanvas.ruler_height() + trackIndex * workspace.canvas.track_height + 15))
        };
        workspace.canvas._GuiInput(selectTrack);
        Check(workspace.session.selected_ids.Count == 0 && workspace.session.selected_track == other
            && GD.VarToStr(workspace._effect_owner()) == GD.VarToStr(workspace.session.document.track_for_id(other)),
            "Track-header selection moves the inspector and effects to the track");
    }
}
