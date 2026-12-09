using Godot;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class AudioSynthesisTest : Node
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

    private static (double Energy, int Peak) Measure(byte[] samples)
    {
        double sum = 0;
        int peak = 0;
        for (int offset = 0; offset < samples.Length; offset += 2)
        {
            int value = BinaryPrimitives.ReadInt16LittleEndian(samples.AsSpan(offset));
            peak = Math.Max(peak, Math.Abs(value));
            double sample = value / 32768.0;
            sum += sample * sample;
        }
        return (sum / Math.Max(1, samples.Length / 2), peak);
    }

    private static AudioStreamWav Generate(string id, Settings settings, int seed) =>
        KiwiAudioSynthesis.generate(id, settings, seed, Rate)
        ?? throw new InvalidOperationException("No stream from generator " + id);

    private void Run()
    {
        ulong started = Time.GetTicksMsec();
        string path = $"user://generator_{ActorData.new_id()}.json";
        int count = 0;
        try
        {
            var categories = new HashSet<string>(StringComparer.Ordinal);
            var fingerprints = new HashSet<string>(StringComparer.Ordinal);
            using var source = Generate("wind", new Settings { ["duration"] = .3 }, 44);
            var presets = KiwiAudioSynthesis.presets();
            count = presets.Count;
            foreach (var preset in presets)
            {
                string id = preset["id"].AsString();
                categories.Add(preset["category"].AsString());
                var settings = KiwiAudioSynthesis.default_settings(id);
                settings["duration"] = .22;
                if (id == "sample_grains")
                    settings["sample"] = source;
                using var stream = KiwiAudioSynthesis.generate(id, settings, 123, Rate);
                Check(stream != null, id + " returns a stream");
                if (stream == null) continue;
                var data = stream.Data;
                var levels = Measure(data);
                Check(levels.Energy > .00000001, id + " produces audible PCM");
                Check(data.Length == 3520 * 2, id + " duration is sample exact");
                Check(BinaryPrimitives.ReadInt16LittleEndian(data) == 0 && BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(data.Length - 2)) == 0,
                    id + " endpoints are smooth");
                Check(levels.Peak <= 31458, id + " preserves limiter headroom");
                using var repeat = Generate(id, settings, 123);
                Check(data.SequenceEqual(repeat.Data), id + " seed is deterministic");
                fingerprints.Add(Convert.ToHexString(SHA256.HashData(data)));
                foreach (string parameter in new[] { "pitch", "character", "density", "distance" })
                {
                    var varied = settings.Duplicate(true);
                    double value = settings.TryGetValue(parameter, out var stored) ? stored.AsDouble() : .5;
                    varied[parameter] = parameter == "pitch" ? value * 1.5 : value > .25 ? .05 : .95;
                    byte[] reference = data;
                    if (parameter == "density" && id is "footsteps" or "heartbeat")
                    {
                        var original = settings.Duplicate(true);
                        original["duration"] = varied["duration"] = 1.5;
                        using var baseline = Generate(id, original, 123);
                        reference = baseline.Data;
                    }
                    using var changed = Generate(id, varied, 123);
                    Check(!changed.Data.SequenceEqual(reference), id + " responds to " + parameter);
                }
            }
            Check(categories.Count >= 12, "Eleven requested sound families and samples have presets");
            Check(fingerprints.Count >= 45, "Presets produce distinct PCM");
            var explosion = new Settings { ["duration"] = .3, ["power"] = .7 };
            using var loud = Generate("explosion", explosion, 1);
            using var soft = Generate("explosion", new Settings { ["duration"] = .3, ["power"] = .1 }, 1);
            byte[] originalData = loud.Data;
            Check(Measure(originalData).Energy > Measure(soft.Data).Energy * 10, "Power changes signal energy");
            using var changedSeed = Generate("explosion", explosion, 2);
            Check(!originalData.SequenceEqual(changedSeed.Data), "Seed changes stochastic texture");
            using var changedPitch = Generate("explosion", new Settings { ["duration"] = .3, ["pitch"] = 200 }, 1);
            Check(!originalData.SequenceEqual(changedPitch.Data), "Pitch changes generated material");
            using var laser = Generate("laser", new Settings { ["duration"] = .3 }, 1);
            using var layered = KiwiAudioSynthesis.layer(new GArray
            {
                new Settings { ["stream"] = loud, ["pan"] = -1.0 },
                new Settings { ["stream"] = laser, ["start"] = .2, ["pan"] = 1.0 }
            }, Rate);
            Check(layered is { Stereo: true } && Math.Abs(layered.GetLength() - .5) < .001, "Layers preserve offsets and channels");
            using var baselineExplosion = Generate("explosion", explosion, 1);
            Check(loud.Data.SequenceEqual(baselineExplosion.Data), "Layering preserves the source PCM");
            var recipe = new Settings
            {
                ["generator"] = "explosion", ["settings"] = new Settings { ["power"] = .4 },
                ["layers"] = new GArray { new Settings { ["generator"] = "metal_impact", ["start"] = .1 } }
            };
            Check(KiwiAudioSynthesis.save_preset(path, recipe) == Error.Ok, "Preset saves");
            Check(Json.Stringify(KiwiAudioSynthesis.load_preset(path)) == Json.Stringify(recipe), "Preset settings and layers roundtrip");
            Check(KiwiAudioSynthesis.generate("missing", new Settings(), 1, Rate) == null, "Unknown generator fails explicitly");
            Check(KiwiAudioSynthesis.generate("sample_grains", new Settings(), 1, Rate) == null, "Missing sample fails explicitly");
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            DirAccess.RemoveAbsolute(path);
            GD.Print($"Audio synthesis checks: {_failures} failures, {count} presets, {Time.GetTicksMsec() - started} ms");
            GetTree().Quit(_failures);
        }
    }
}
