using Godot;
using System;
using System.Buffers.Binary;
using System.Linq;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class AudioExamplesTest : Node
{
    private const int Rate = 44100;
    private const int Seed = 2026;
    private static readonly string[] Presets =
    {
        "punch", "metal_impact", "wood_impact", "glass_impact", "explosion", "whoosh", "footsteps", "rolling",
        "wood_creak", "glass_break", "fabric_rustle", "wind", "rain", "thunder", "water", "fire", "insects",
        "laser", "plasma", "charge", "force_field", "sparkle", "spell", "whisper", "drone", "sting", "heartbeat",
        "boing", "pop", "slide_whistle", "ui_confirm", "ui_notify", "riser", "sub_drop", "logo_sting",
        "motor", "servo", "gear", "hydraulic"
    };

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Run()
    {
        string output = OS.GetCmdlineUserArgs().LastOrDefault(argument => argument.StartsWith("--out=", StringComparison.Ordinal))?[6..]
            ?? $"user://audio_test_collection/{ActorData.new_id()}";
        int failures = 0;
        var examples = new GArray();
        try
        {
            if (DirAccess.MakeDirRecursiveAbsolute(output) != Error.Ok)
                throw new InvalidOperationException("Could not create the demonstration directory.");
            foreach (string id in Presets)
            {
                var settings = KiwiAudioSynthesis.default_settings(id);
                settings["duration"] = Math.Min(settings["duration"].AsDouble(), 3);
                ulong started = Time.GetTicksMsec();
                using var stream = KiwiAudioSynthesis.generate(id, settings, Seed, Rate);
                ulong elapsed = Time.GetTicksMsec() - started;
                string filename = id + ".wav";
                Error error = stream?.SaveToWav(output.PathJoin(filename)) ?? Error.CantCreate;
                if (error != Error.Ok) failures++;
                if (stream == null) continue;
                byte[] data = stream.Data;
                int peak = 0;
                double squares = 0;
                for (int offset = 0; offset < data.Length; offset += 2)
                {
                    int sample = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(offset));
                    peak = Math.Max(peak, Math.Abs(sample));
                    squares += Math.Pow(sample / 32768.0, 2);
                }
                examples.Add(new Settings
                {
                    ["id"] = id, ["category"] = KiwiAudioSynthesis.preset(id)["category"], ["file"] = filename,
                    ["seconds"] = stream.GetLength(), ["render_ms"] = elapsed, ["peak"] = peak / 32768.0,
                    ["rms"] = Math.Sqrt(squares / Math.Max(1, data.Length / 2.0)), ["settings"] = settings, ["error"] = (int)error
                });
            }
            var arrangement = KiwiAudioComposer.generate(new Settings
            {
                ["style"] = "Electronic", ["key"] = "D", ["scale"] = "minor", ["bars"] = 4, ["tempo"] = 120.0, ["seed"] = Seed
            });
            var parts = arrangement["parts"].AsGodotArray();
            var layers = new GArray();
            foreach (var value in parts)
            {
                var part = value.AsGodotDictionary();
                var notes = part["notes"].AsGodotArray();
                if (notes.Count == 0) continue;
                var stream = KiwiAudioInstruments.render_notes(notes, part["instrument"].AsGodotDictionary(), 120, Rate);
                if (stream == null)
                {
                    failures++;
                    continue;
                }
                layers.Add(new Settings { ["stream"] = stream, ["volume"] = .6, ["pan"] = part["role"].AsString() == "chords" ? -.15 : 0 });
            }
            using var mix = KiwiAudioSynthesis.layer(layers, Rate);
            if (mix?.SaveToWav(output.PathJoin("electronic_arrangement.wav")) != Error.Ok) failures++;
            if (KiwiAudioMIDI.write(output.PathJoin("electronic_arrangement.mid"), parts, 120.0, new GArray { 4, 4 }) != Error.Ok) failures++;
            Write(output.PathJoin("electronic_arrangement.json"), arrangement);
            Write(output.PathJoin("manifest.json"), new Settings
            {
                ["engine"] = Engine.GetVersionInfo(), ["sample_rate"] = Rate, ["seed"] = Seed, ["audibly_reviewed"] = false,
                ["scope"] = "Synthetic stylizations", ["examples"] = examples
            });
        }
        catch (Exception error)
        {
            failures++;
            GD.PushError(error.ToString());
        }
        GD.Print($"Audio demonstration collection: {examples.Count} examples plus editable music, WAV and MIDI. {failures} failures. {output}");
        GetTree().Quit(failures);
    }

    private static void Write(string path, Settings data)
    {
        using var file = FileAccess.Open(path, FileAccess.ModeFlags.Write);
        if (file == null) throw new InvalidOperationException("Could not write " + path);
        file.StoreString(Json.Stringify(data, "\t"));
    }
}
