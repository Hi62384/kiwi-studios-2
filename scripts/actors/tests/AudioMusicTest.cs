using Godot;
using System;
using System.Buffers.Binary;
using System.Linq;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class AudioMusicTest : Node
{
    private const int Rate = 16000;
    private int _failures;

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool result, string label)
    {
        if (result) return;
        _failures++;
        GD.PushError(label);
    }

    private static short Sample(byte[] data, int offset) => BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(offset));

    private static double Energy(AudioStreamWav? stream)
    {
        if (stream == null) return 0;
        var samples = stream.Data;
        double sum = 0;
        for (int offset = 0; offset < samples.Length; offset += 2)
            sum += Math.Pow(Sample(samples, offset) / 32768.0, 2);
        return sum / Math.Max(1, samples.Length / 2.0);
    }

    private static AudioStreamWav Render(Settings note, Settings instrument, double bpm = 120) =>
        KiwiAudioInstruments.render_notes(new GArray { note }, instrument, bpm, Rate)
        ?? throw new InvalidOperationException("Instrument returned no PCM.");

    private static GArray ArrayOf(Settings item, string key) => item[key].AsGodotArray();
    private static Settings At(GArray items, int index) => items[index].AsGodotDictionary();
    private static bool Equivalent(Variant first, Variant second) => GD.VarToStr(first) == GD.VarToStr(second);

    private void Run()
    {
        ulong started = Time.GetTicksMsec();
        try
        {
            CheckInstruments();
            CheckComposer();
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        GD.Print($"Audio music checks: {_failures} failures, {Time.GetTicksMsec() - started} ms");
        GetTree().Quit(_failures);
    }

    private void CheckInstruments()
    {
        Check(Mathf.IsEqualApprox(KiwiAudioInstruments.midi_frequency(69), 440), "A4 is 440 Hz");
        var note = new Settings { ["id"] = "test", ["pitch"] = 69, ["start"] = .25, ["duration"] = .5, ["velocity"] = 1.0, ["pan"] = 0.0 };
        var patch = new Settings
        {
            ["id"] = "additive", ["harmonics"] = new GArray { 1.0 }, ["attack"] = .005, ["decay"] = .01, ["sustain"] = 1.0,
            ["release"] = .03, ["filter"] = 6000.0
        };
        using var wave = Render(note, patch);
        double energy = Energy(wave);
        byte[] data = wave.Data;
        Check(energy > .001, "Notes render native stereo PCM");
        int first = 0;
        while (first < data.Length / 4 && Sample(data, first * 4) == 0) first++;
        Check(Math.Abs(first - 2000) < 10, "Note onset is sample accurate");
        int crossings = 0;
        for (int frame = 2501; frame < 5500; frame++)
            if (Sample(data, (frame - 1) * 4) <= 0 && Sample(data, frame * 4) > 0)
                crossings++;
        Check(Math.Abs(crossings * Rate / 3000.0 - 440) < 8, "Rendered pitch is A4");
        var quiet = note.Duplicate(true);
        quiet["velocity"] = .2;
        using var quietWave = Render(quiet, patch);
        Check(energy > Energy(quietWave) * 10, "Velocity affects audio energy");
        var lowpass = patch.Duplicate(true);
        lowpass["filter"] = 100.0;
        using var filtered = Render(note, lowpass);
        Check(Energy(filtered) < energy * .1, "Instrument low-pass attenuates above-cutoff energy");
        var fm = new Settings { ["id"] = "fm", ["modulation"] = 0.0 };
        using var fmBase = Render(note, fm);
        using var fmRepeat = Render(note, fm);
        fm["modulation"] = 4.0;
        using var fmChanged = Render(note, fm);
        Check(!fmBase.Data.SequenceEqual(fmChanged.Data), "FM modulation changes timbre");
        Check(fmBase.Data.SequenceEqual(fmRepeat.Data), "Instrument rendering is deterministic");
        using var fast = Render(note, patch, 240);
        Check(fast.GetLength() < wave.GetLength(), "Tempo changes note timing");
        Check(KiwiAudioInstruments.envelope(.05, 1, .1, .2, .5, .2) < KiwiAudioInstruments.envelope(.1, 1, .1, .2, .5, .2), "ADSR attack rises");
        Check(KiwiAudioInstruments.envelope(1.25, 1, .1, .2, .5, .2) == 0, "ADSR release reaches zero");
        var disabled = note.Duplicate(true);
        disabled["probability"] = 0.0;
        using var silent = Render(disabled, patch);
        Check(Energy(silent) == 0, "Step probability zero omits sound");
        using var source = KiwiAudioSynthesis.generate("ui_confirm", new Settings { ["duration"] = .2 }, 1, Rate)
            ?? throw new InvalidOperationException("Sample fixture could not be generated.");
        foreach (var instrument in KiwiAudioInstruments.presets())
        {
            string kind = instrument["kind"].AsString();
            if (kind == "sampler") instrument["sample"] = source;
            if (kind == "multisample")
                instrument["multisamples"] = new GArray { new Settings { ["sample"] = source, ["low"] = 0, ["high"] = 127, ["root_pitch"] = 69 } };
            instrument["release"] = .05;
            instrument["attack"] = .005;
            using var rendered = Render(note, instrument, 180);
            Check(Energy(rendered) > .0000001, instrument["id"].AsString() + " produces audio");
        }
        var stereo = new Vector2[1600];
        for (int frame = 0; frame < stereo.Length; frame++)
            stereo[frame] = new Vector2((float)(.3 * Math.Sin(Math.Tau * 440 * frame / Rate)), 0);
        using var stereoSource = KiwiAudioSourceCache.to_wav(stereo, Rate);
        var samplerNote = new Settings { ["pitch"] = 60, ["start"] = 0.0, ["duration"] = .4, ["velocity"] = 1.0 };
        using var sampled = Render(samplerNote, new Settings { ["id"] = "sampler", ["sample"] = stereoSource });
        byte[] sampledData = sampled.Data;
        int leftPeak = 0, rightPeak = 0;
        for (int offset = 0; offset < sampledData.Length; offset += 4)
        {
            leftPeak = Math.Max(leftPeak, Math.Abs((int)Sample(sampledData, offset)));
            rightPeak = Math.Max(rightPeak, Math.Abs((int)Sample(sampledData, offset + 2)));
        }
        Check(leftPeak > 100 && rightPeak == 0, "Sampler preserves independent stereo channels");
        var sustain = new Settings { ["pitch"] = 69, ["start"] = 0.0, ["duration"] = .25, ["velocity"] = 1.0 };
        var release = patch.Duplicate(true);
        release["release"] = .2;
        using var released = Render(sustain, release);
        Check(released.GetLength() >= .325 - .0001, "Instrument output includes release tail");
        byte[] releasedData = released.Data;
        Check(Sample(releasedData, releasedData.Length - 4) == 0, "Release tail ends at zero");
        Check(KiwiAudioInstruments.render_notes(new GArray { note }, new Settings { ["id"] = "sampler", ["sample"] = "missing" }, 120, Rate) == null,
            "Missing sample is reported");
    }

    private void CheckComposer()
    {
        var settings = new Settings { ["style"] = "Electronic", ["key"] = "D", ["scale"] = "minor", ["bars"] = 8, ["tempo"] = 120.0, ["seed"] = 77 };
        var music = KiwiAudioComposer.generate(settings);
        Check(Equivalent(music, KiwiAudioComposer.generate(settings)), "Composition is deterministic, including generated IDs");
        var allowed = KiwiAudioComposer.scales()["minor"].AsGodotArray();
        var parts = ArrayOf(music, "parts");
        var sections = ArrayOf(music, "sections");
        int count = 0;
        foreach (var value in parts)
        {
            var part = value.AsGodotDictionary();
            foreach (var item in ArrayOf(part, "notes"))
            {
                var note = item.AsGodotDictionary();
                count++;
                double start = note["start"].AsDouble();
                Check(start >= 0 && start + note["duration"].AsDouble() <= 32.0001, "Notes remain inside the arrangement");
                if (part["role"].AsString() != "drums")
                    Check(allowed.Contains(Mathf.PosMod(note["pitch"].AsInt32() - 2, 12)), "Pitched notes stay in the selected scale");
            }
        }
        Check(count > 50 && sections.Count >= 2 && ArrayOf(music, "chords").Count >= 4, "Generated music has parts, harmony and sections");
        var regen = KiwiAudioComposer.regenerate(new Settings { ["seed"] = 78 }, music, "melody", At(sections, 1)["id"].AsString());
        var revised = ArrayOf(regen, "parts");
        for (int index = 0; index < parts.Count; index++)
            if (At(parts, index)["role"].AsString() != "melody")
                Check(Equivalent(parts[index], revised[index]), "Partial regeneration preserves unrelated parts");
        Check(Equivalent(music["sections"], regen["sections"]) && Equivalent(music["settings"], regen["settings"]),
            "Partial regeneration preserves structure and tempo");
        double sectionStart = At(sections, 1)["start"].AsDouble();
        var revisedNotes = ArrayOf(At(revised, 0), "notes");
        foreach (var note in ArrayOf(At(parts, 0), "notes"))
            if (note.AsGodotDictionary()["start"].AsDouble() < sectionStart)
                Check(revisedNotes.Any(candidate => Equivalent(candidate, note)), "Notes in other sections retain IDs and data");
        var changed = KiwiAudioComposer.regenerate(new Settings { ["seed"] = 79 }, music, "chords");
        Check(!Equivalent(changed["chords"], music["chords"]), "Chord regeneration changes harmony");
        for (int index = 0; index < parts.Count; index++)
            if (At(parts, index)["role"].AsString() != "chords")
                Check(Equivalent(ArrayOf(changed, "parts")[index], parts[index]), "Chord regeneration preserves unrelated edits");
        var unusual = KiwiAudioComposer.generate(new Settings { ["style"] = "Fantasy", ["time_signature"] = new GArray { 7, 8 }, ["bars"] = 3 });
        var unusualSettings = unusual["settings"].AsGodotDictionary();
        Check(Mathf.IsEqualApprox(unusualSettings["duration"].AsDouble() * unusualSettings["tempo"].AsDouble() / 60, 10.5),
            "Uncommon meter uses quarter-note beats");
        var ambient = ArrayOf(KiwiAudioComposer.generate(new Settings { ["style"] = "Ambient", ["bars"] = 8, ["seed"] = 77 }), "parts");
        Check(ArrayOf(At(ambient, 3), "notes").Count == 0, "Ambient uses no default drum groove");
        Check(At(ambient, 0)["instrument"].AsGodotDictionary()["id"].AsString() != At(parts, 0)["instrument"].AsGodotDictionary()["id"].AsString(),
            "Style changes orchestration");
        foreach (var style in KiwiAudioComposer.styles())
        {
            var generated = KiwiAudioComposer.generate(new Settings { ["style"] = style, ["bars"] = 4, ["seed"] = 1 });
            Check(ArrayOf(At(ArrayOf(generated, "parts"), 0), "notes").Count > 0, style.AsString() + " yields an editable melody");
        }
        var values = new GArray
        {
            new Settings { ["velocity"] = .8, ["ratchets"] = 2 }, 0.0,
            new Settings { ["velocity"] = .8, ["probability"] = 0.0 }, 1.0
        };
        var pattern = new Settings
        {
            ["steps"] = 4, ["length"] = 1.0, ["swing"] = .2,
            ["lanes"] = new GArray { new Settings { ["pitch"] = 36, ["values"] = values } }
        };
        var steps = KiwiAudioComposer.pattern_notes(pattern, 2, 5);
        Check(steps.Count == 6, "Ratchets, probability, disabled steps and repeat are honored");
        Check(Mathf.IsEqualApprox(steps[3]["start"].AsDouble() - steps[0]["start"].AsDouble(), 1), "Pattern repeats at exact musical length");
        Check(Equivalent(steps, KiwiAudioComposer.pattern_notes(pattern, 2, 5)), "Pattern probability uses the deterministic seed");
    }
}
