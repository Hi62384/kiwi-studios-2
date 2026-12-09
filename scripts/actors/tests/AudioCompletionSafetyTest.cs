using Godot;
using System;
using System.Linq;
using System.Text;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class AudioCompletionSafetyTest : Node
{
    public override void _Ready()
    {
        int checks = 0;
        int failures = 0;
        void Check(bool result, string description)
        {
            checks++;
            if (!result) failures++;
            GD.Print(result ? "PASS " : "FAIL ", description);
        }
        string path = $"user://midi_safety_{ActorData.new_id()}.mid";
        try
        {
            var notes = new GArray
            {
                new Settings { ["pitch"] = 60, ["start"] = 0.0, ["duration"] = 1.0 },
                new Settings { ["pitch"] = 64, ["start"] = 2.0, ["duration"] = .5 }
            };
            var pedalDown = new Settings { ["beat"] = .5, ["type"] = "control_change", ["controller"] = 64, ["value"] = 127 };
            var pedalUp = new Settings { ["beat"] = 2.0, ["type"] = "control_change", ["controller"] = 64, ["value"] = 0 };
            var events = new GArray { pedalDown, pedalUp };
            var rendered = KiwiAudioMIDI.sustain_copy(notes, events, 4);
            Check(Duration(rendered) == 2, "CC64 extends the released key to pedal-up");
            Check(GD.VarToStr(rendered[1]) == GD.VarToStr(notes[1]), "Pedal-up leaves later notes unchanged");
            Check(Duration(notes) == 1, "Sustain rendering preserves the editable source gate");
            Check(Duration(KiwiAudioMIDI.sustain_copy(notes, new GArray { pedalDown }, 4)) == 4,
                "Unreleased pedal closes at the source boundary");
            var pedalUpAtRelease = pedalUp.Duplicate();
            pedalUpAtRelease["beat"] = 1.0;
            Check(Duration(KiwiAudioMIDI.sustain_copy(notes, new GArray { pedalDown, pedalUpAtRelease }, 4)) == 1,
                "Same-beat pedal-up precedes note-off");
            Check(KiwiAudioTempoMap.validate_source(new Settings { ["midi_sustain"] = "yes" }).Contains("boolean", StringComparison.Ordinal),
                "Serialized sustain policy requires a boolean");

            var parts = new GArray { new Settings { ["label"] = "Export safety", ["instrument"] = new Settings { ["id"] = "piano" }, ["notes"] = notes, ["events"] = events } };
            var signature = new GArray { 4, 4 };
            Check(KiwiAudioMIDI.write(path, parts, 120.0, signature) == Error.Ok,
                "New MIDI destination receives a completed file");
            byte[] original = FileAccess.GetFileAsBytes(path);
            Check(original.Length >= 4 && Encoding.ASCII.GetString(original, 0, 4) == "MThd",
                "Published MIDI has an SMF header");
            Check(KiwiAudioMIDI.write(path, new GArray(), 120.0, signature) == Error.AlreadyExists,
                "Existing MIDI destination is refused before writing");
            Check(FileAccess.GetFileAsBytes(path).SequenceEqual(original), "Refusing an existing destination preserves its bytes");
        }
        catch (Exception error)
        {
            failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            DirAccess.RemoveAbsolute(path);
            GD.Print($"AUDIO_COMPLETION_SAFETY checks={checks} failures={failures}");
            GetTree().Quit(failures);
        }
    }

    private static double Duration(GArray notes) => notes[0].AsGodotDictionary()["duration"].AsDouble();
}
