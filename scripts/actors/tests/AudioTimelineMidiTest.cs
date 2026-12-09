using Godot;
using System;
using System.Linq;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class AudioTimelineMidiTest : Node
{
    private int _checks;
    private int _failures;

    public override void _Ready()
    {
        try { Run(); }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        GD.Print($"AUDIO_TIMELINE_MIDI checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }

    private void Check(bool success, string label)
    {
        _checks++;
        if (!success) _failures++;
        GD.Print(success ? "PASS " : "FAIL ", label);
    }

    private static ActorData AddSource(KiwiAudioDocument document, double start, double duration, double offset = 0, double speed = 1)
    {
        var track = document.add_track("Pattern", "instrument");
        var actor = new ActorData { id = ActorData.new_id(), type_id = "audio", display_name = "Source" };
        actor.values = new Settings
        {
            ["track_id"] = track["id"], ["instrument"] = new Settings { ["id"] = "piano" },
            ["source_bpm"] = 120.0, ["pattern_beats"] = 4.0, ["source_duration"] = 2.0,
            ["notes"] = new GArray { new Settings { ["pitch"] = 60, ["start"] = 1.0, ["duration"] = 2.0, ["velocity"] = .8 } }
        };
        var clip = ActorClip.create(actor, start, duration);
        clip.source_offset = offset;
        clip.playback_speed = speed;
        document.actors.Add(actor);
        document.clips.Add(clip);
        return actor;
    }

    private static string Error(Settings result) => result["error"].AsString();
    private static GArray Notes(Variant part) => part.AsGodotDictionary()["notes"].AsGodotArray();
    private static Settings? FirstNote(Settings result)
    {
        if (Error(result).Length > 0)
            return null;
        var parts = result["parts"].AsGodotArray();
        if (parts.Count == 0)
            return null;
        var notes = Notes(parts[0]);
        return notes.Count > 0 ? notes[0].AsGodotDictionary() : null;
    }

    private static bool Timing(Settings? note, double start, double duration) =>
        note != null && Mathf.IsEqualApprox(note["start"].AsDouble(), start) && Mathf.IsEqualApprox(note["duration"].AsDouble(), duration);

    private void Run()
    {
        using var document = new KiwiAudioDocument();
        var actor = AddSource(document, 3, .5, .75, 2);
        var result = KiwiAudioMIDITimeline.build(document);
        Check(Error(result).Length == 0, "Placed, slipped, and sped source projects successfully");
        Check(Timing(FirstNote(result), 6, .75), "Source windows map through placement and speed");
        actor.values["reverse"] = true;
        Check(Timing(FirstNote(KiwiAudioMIDITimeline.build(document)), 6.25, .75), "Reverse mirrors the clipped gate within the window");
        actor.values["reverse"] = false;
        actor.values["pitch"] = 2.0;
        Check(FirstNote(KiwiAudioMIDITimeline.build(document))?["pitch"].AsInt32() == 72, "Octave pitch multiplier maps to MIDI notes");
        actor.values["pitch"] = 1.01;
        Check(Error(KiwiAudioMIDITimeline.build(document)).Contains("whole-semitone", StringComparison.Ordinal),
            "Fractional-semitone pitch is refused explicitly");
        actor.values["pitch"] = 1.0;
        document.tempo_points.Add(new Settings { ["beat"] = 4.0, ["bpm"] = 60.0 });
        Check(Timing(FirstNote(KiwiAudioMIDITimeline.build(document)), 5, .375), "Project conductor maps actual timeline seconds");
        Check(Notes(actor.values)[0].AsGodotDictionary()["duration"].AsDouble() == 2 && document.clips[0].source_offset == .75,
            "Projection preserves source notes and windows");

        using var loops = new KiwiAudioDocument();
        var loop = AddSource(loops, 0, 4);
        loop.values["loop"] = true;
        var projected = KiwiAudioMIDITimeline.build(loops);
        Check(Error(projected).Length == 0 && Notes(projected["parts"].AsGodotArray()[0]).Count == 2, "Clip loop expands two source occurrences");
        var imported = KiwiAudioMIDI.read_bytes(KiwiAudioMIDI.write_bytes(projected["parts"].AsGodotArray(), projected["tempos"], projected["meters"]));
        Check(Error(imported).Length == 0 && Notes(imported["parts"].AsGodotArray()[0]).Count == 2, "Projected notes serialize as real MIDI");
        loop.values["automation"] = new Settings { ["pitch"] = new GArray { new Settings { ["time"] = 0.0, ["value"] = 1.0 } } };
        Check(Error(KiwiAudioMIDITimeline.build(loops)).Contains("pitch automation", StringComparison.Ordinal),
            "Unsupported pitch automation reports an error");
        loop.values["automation"] = new Settings();
        loops.tracks[0]["frozen_track"] = new Settings();
        Check(Error(KiwiAudioMIDITimeline.build(loops)).Contains("Unfreeze", StringComparison.Ordinal),
            "Frozen audio requires unfreezing before MIDI projection");

        using var mapped = new KiwiAudioDocument();
        var mappedActor = AddSource(mapped, 0, 3);
        mappedActor.values["midi_tempos"] = new GArray
        {
            new Settings { ["beat"] = 0.0, ["bpm"] = 120.0 }, new Settings { ["beat"] = 2.0, ["bpm"] = 60.0 }
        };
        Check(Timing(FirstNote(KiwiAudioMIDITimeline.build(mapped)), 1, 3), "Source tempos convert independently to project beats");

        using var channels = new KiwiAudioDocument();
        for (int index = 0; index < 16; index++)
        {
            var channel = AddSource(channels, index * 2.0, 2);
            if (index == 0)
                Notes(channel.values)[0].AsGodotDictionary()["mute"] = true;
        }
        var assigned = KiwiAudioMIDITimeline.build(channels);
        var parts = assigned["parts"].AsGodotArray();
        Check(Error(assigned).Length == 0 && parts.Count == 15, "Muted parts consume no melodic channels");
        if (Error(assigned).Length == 0)
            Check(parts.All(part => part.AsGodotDictionary()["instrument"].AsGodotDictionary()["midi_channel"].AsInt32() != 9),
                "Channel assignment reserves channel 10 for percussion");
    }
}
