using Godot;
using System;
using System.Linq;
using System.Text;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class AudioMidiTest : Node
{
    private int _failures;

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool condition, string description)
    {
        if (!condition) _failures++;
        GD.Print(condition ? "PASS " : "FAIL ", description);
    }

    private static Settings Note(int pitch, double start, double duration, double velocity) =>
        new() { ["pitch"] = pitch, ["start"] = start, ["duration"] = duration, ["velocity"] = velocity };

    private void Run()
    {
        string path = $"user://music_roundtrip_{ActorData.new_id()}.mid";
        try
        {
            var notes = new GArray { Note(60, 0, 1, 100.0 / 127), Note(60, .5, 1, 80.0 / 127), Note(72, 2.25, .125, 1) };
            var events = new GArray
            {
                new Settings { ["beat"] = .25, ["type"] = "control_change", ["controller"] = 64, ["value"] = 127 },
                new Settings { ["beat"] = 1.0, ["type"] = "pitch_bend", ["value"] = 9000 }
            };
            var instrument = new Settings { ["id"] = "piano", ["midi_channel"] = 2, ["midi_program"] = 4 };
            var parts = new GArray { new Settings { ["role"] = "melody", ["label"] = "Melody", ["instrument"] = instrument, ["notes"] = notes, ["events"] = events } };
            var tempos = new GArray { new Settings { ["beat"] = 0.0, ["bpm"] = 120.0 }, new Settings { ["beat"] = 2.0, ["bpm"] = 90.0 } };
            var meters = new GArray
            {
                new Settings { ["beat"] = 0.0, ["numerator"] = 4, ["denominator"] = 4 },
                new Settings { ["beat"] = 2.0, ["numerator"] = 3, ["denominator"] = 8 }
            };
            byte[] bytes = KiwiAudioMIDI.write_bytes(parts, tempos, meters);
            Check(bytes.Length >= 4 && Encoding.ASCII.GetString(bytes, 0, 4) == "MThd", "Writer emits the Standard MIDI header");
            var imported = KiwiAudioMIDI.read_bytes(bytes);
            Check(imported["error"].AsString().Length == 0, "Written MIDI imports");
            if (imported["error"].AsString().Length != 0)
                return;
            var loadedParts = imported["parts"].AsGodotArray();
            var importedPart = loadedParts[0].AsGodotDictionary();
            var loadedNotes = importedPart["notes"].AsGodotArray();
            Check(loadedParts.Count == 1 && loadedNotes.Count == 3, "Note counts roundtrip");
            for (int index = 0; index < Math.Min(loadedNotes.Count, notes.Count); index++)
            {
                var original = notes[index].AsGodotDictionary();
                var result = loadedNotes[index].AsGodotDictionary();
                Check(original["pitch"].AsInt32() == result["pitch"].AsInt32()
                    && Mathf.IsEqualApprox(original["start"].AsDouble(), result["start"].AsDouble())
                    && Mathf.IsEqualApprox(original["duration"].AsDouble(), result["duration"].AsDouble()),
                    "Overlapping same-pitch notes preserve timing");
                Check(Math.Abs(original["velocity"].AsDouble() - result["velocity"].AsDouble()) < .008, "Velocity preserves seven-bit accuracy");
            }
            var loadedTempos = imported["tempos"].AsGodotArray();
            var loadedMeters = imported["time_signatures"].AsGodotArray();
            Check(loadedTempos.Count == 2 && Math.Abs(loadedTempos[1].AsGodotDictionary()["bpm"].AsDouble() - 90) < .001,
                "Tempo map roundtrips");
            Check(loadedMeters.Count == 2 && loadedMeters[1].AsGodotDictionary()["denominator"].AsInt32() == 8, "Meter map roundtrips");
            var loadedInstrument = importedPart["instrument"].AsGodotDictionary();
            Check(loadedInstrument["midi_channel"].AsInt32() == 2 && loadedInstrument["midi_program"].AsInt32() == 4,
                "Channel and program roundtrip");
            Check(importedPart["events"].AsGodotArray().Any(value =>
            {
                var ev = value.AsGodotDictionary();
                return ev["type"].AsString() == "pitch_bend" && ev["value"].AsInt32() == 9000;
            }), "Pitch bend events roundtrip");
            Check(Math.Abs(KiwiAudioMIDI.beat_to_seconds(3, loadedTempos) - (1 + 2.0 / 3)) < .001,
                "Tempo map converts beats to seconds");
            var repeated = KiwiAudioMIDI.read_bytes(KiwiAudioMIDI.write_bytes(loadedParts, loadedTempos, loadedMeters));
            Check(repeated["parts"].AsGodotArray()[0].AsGodotDictionary()["notes"].AsGodotArray().Count == 3
                && GD.VarToStr(repeated["tempos"]) == GD.VarToStr(loadedTempos), "Second generation retains notes and tempo");
            Check(KiwiAudioMIDI.read_bytes(bytes[..^2])["error"].AsString().Length > 0, "Truncated MIDI fails safely");
            byte[] badTimecode = (byte[])bytes.Clone();
            badTimecode[12] = 0xe7;
            Check(KiwiAudioMIDI.read_bytes(badTimecode)["error"].AsString().Contains("SMPTE", StringComparison.Ordinal),
                "Unsupported SMPTE is explicit");
            byte[] running = { 77,84,104,100,0,0,0,6,0,0,0,1,1,224,77,84,114,107,0,0,0,12,0,144,60,100,120,60,0,0,255,47,0 };
            running[21] = (byte)(running.Length - 22);
            var parsed = KiwiAudioMIDI.read_bytes(running);
            Check(parsed["error"].AsString().Length == 0 && parsed["parts"].AsGodotArray()[0].AsGodotDictionary()["notes"].AsGodotArray().Count == 1,
                "Running status and zero-velocity note-off work");
            Check(KiwiAudioMIDI.write(path, parts, tempos, meters) == Error.Ok, "MIDI file writes");
            Check(KiwiAudioMIDI.read(path)["error"].AsString().Length == 0, "MIDI file reads");
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            DirAccess.RemoveAbsolute(path);
            GD.Print($"Audio MIDI checks: {_failures} failures");
            GetTree().Quit(_failures);
        }
    }
}
