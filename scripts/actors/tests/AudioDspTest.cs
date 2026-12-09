using Godot;
using System;
using System.Linq;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class AudioDspTest : Node
{
    private const int Rate = 48000;
    [Export(PropertyHint.Enum, "Automation,Boundaries,Impulse,Pitch")]
    public int Suite { get; set; }
    private int _failures;

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool condition, string message)
    {
        if (!condition) _failures++;
        GD.Print(condition ? "PASS " : "FAIL ", message);
    }

    private void Run()
    {
        string root = ProjectSettings.GlobalizePath("user://audio_workspace/jobs/dsp_" + ActorData.new_id());
        try
        {
            DirAccess.MakeDirRecursiveAbsolute(root);
            switch (Suite)
            {
                case 0: Automation(root); break;
                case 1: Boundaries(root); break;
                case 2: Impulse(root); break;
                case 3: Pitch(root); break;
                default: throw new InvalidOperationException("Unknown DSP test suite.");
            }
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            KiwiAudioRenderer._remove_owned(root);
            GD.Print($"AUDIO_DSP suite={Suite} failures={_failures}");
            GetTree().Quit(_failures);
        }
    }

    private static KiwiAudioDocument Document(AudioStream source, Settings? effect = null)
    {
        var document = KiwiAudioDocument.from_source(source);
        document.master["volume_db"] = 0;
        if (effect != null)
            document.actors[0].values["effects"] = new GArray { effect };
        return document;
    }

    private static Settings Render(KiwiAudioDocument document, string path, bool includeTail) =>
        KiwiAudioRenderer.render(document, path, new Settings { ["sample_rate"] = Rate, ["bit_depth"] = 16, ["include_tail"] = includeTail });

    private static bool Success(Settings result) => result.TryGetValue("success", out var success) && success.AsBool();

    private void Automation(string directory)
    {
        var data = new Vector2[Rate * 2];
        for (int index = 0; index < data.Length; index++)
            data[index] = Vector2.One * (float)(.2 * Math.Sin(Math.Tau * 1000 * index / Rate));
        using var source = KiwiAudioSourceCache.to_wav(data, Rate);
        var results = new GArray();
        foreach (string id in new[] { "gain", "lowpass", "highpass", "bandpass", "notch", "eq", "low_shelf", "high_shelf", "compressor", "gate", "frequency_shift", "bitcrusher", "noise_reduce" })
        {
            var effect = KiwiAudioEffects.create(id);
            if (id == "gate")
                effect["parameters"].AsGodotDictionary()["threshold"] = -9;
            var commands = KiwiAudioEffects.automation_commands(id);
            foreach (var parameter in KiwiAudioEffects.definition(id)["parameters"].AsGodotArray())
            {
                var field = parameter.AsGodotDictionary();
                string parameterId = field["id"].AsString();
                if (commands.ContainsKey(parameterId))
                    effect["automation"].AsGodotDictionary()[parameterId] = new GArray
                    {
                        new Settings { ["time"] = 0, ["value"] = field["min"], ["curve"] = "hold" },
                        new Settings { ["time"] = 1.0, ["value"] = field["max"], ["curve"] = "hold" }
                    };
            }
            using var document = Document(source, effect);
            var result = Render(document, directory.PathJoin(id + ".wav"), false);
            result["id"] = id;
            results.Add(result);
            Check(Success(result), "Automated render of " + id + FailureDetail(result));
        }
        SaveResults("effect_automation_results", results);
    }

    private void Boundaries(string directory)
    {
        var data = new Vector2[Rate];
        for (int index = 0; index < data.Length; index++)
        {
            double phase = Math.Tau * index / Rate;
            float gate = index < .3 * Rate ? .1f : .45f;
            data[index] = new Vector2((float)(Math.Sin(220 * phase) + .5 * Math.Sin(1400 * phase) + .2 * Math.Sin(6000 * phase)),
                (float)Math.Sin(700 * phase)) * gate;
        }
        using var source = KiwiAudioSourceCache.to_wav(data, Rate);
        var results = new GArray();
        CheckParameterBoundaries(source, directory, new[] { "multiband", "graphic_eq", "early_reflections", "stereo_delay", "frequency_shift", "tube", "tape" }, true, results);
        using var automated = Document(source);
        var modulator = new Settings { ["shape"] = "sine", ["sync"] = false, ["rate"] = 2, ["center"] = -12, ["depth"] = 6 };
        automated.tracks[0]["automation"] = new Settings { ["volume_db"] = KiwiAudioAutomationCanvas.modulation_points(modulator, 1, 120, -60, 12) };
        var result = Render(automated, directory.PathJoin("modulation.wav"), false);
        Check(Success(result), "Sine automation renders" + FailureDetail(result));
        results.Add(result);
        SaveResults("extra_effects_results", results);
    }

    private void CheckParameterBoundaries(AudioStream source, string directory, string[] types, bool includeTail, GArray results)
    {
        foreach (string id in types)
        {
            var effect = KiwiAudioEffects.create(id);
            var variants = new GArray { effect };
            foreach (var value in KiwiAudioEffects.definition(id)["parameters"].AsGodotArray())
            {
                var parameter = value.AsGodotDictionary();
                foreach (string limit in new[] { "min", "max" })
                {
                    var variant = effect.Duplicate(true);
                    variant["parameters"].AsGodotDictionary()[parameter["id"]] = parameter[limit];
                    variants.Add(variant);
                }
            }
            for (int index = 0; index < variants.Count; index++)
            {
                using var document = Document(source, variants[index].AsGodotDictionary());
                var rendered = Render(document, directory.PathJoin($"{id}_{index}.wav"), includeTail);
                Check(Success(rendered), $"Render of {id} variant {index}" + FailureDetail(rendered));
                rendered["effect"] = id;
                rendered["variant"] = index;
                results.Add(rendered);
            }
        }
    }

    private void Impulse(string directory)
    {
        var samples = new Vector2[9600];
        samples[2400] = Vector2.One * .4f;
        using var source = KiwiAudioSourceCache.to_wav(samples, Rate);
        var taps = new Vector2[9600];
        taps[0] = Vector2.One * .5f;
        taps[4800] = new Vector2(.25f, .1f);
        using var impulse = KiwiAudioSourceCache.to_wav(taps, Rate);
        foreach (string type in new[] { "convolution", "plate", "spring", "pingpong" })
        {
            var effect = KiwiAudioEffects.create(type);
            var parameters = effect["parameters"].AsGodotDictionary();
            parameters["mix"] = .5;
            switch (type)
            {
                case "convolution": parameters["impulse"] = impulse; parameters["length"] = .2; break;
                case "plate": case "spring": parameters["decay"] = .5; break;
                case "pingpong": parameters["time"] = .1; parameters["feedback"] = .5; break;
            }
            using var document = Document(source, effect);
            document.actors[0].values["fade_in"] = 0;
            document.actors[0].values["fade_out"] = 0;
            string path = directory.PathJoin(type + ".wav");
            var render = Render(document, path, true);
            Check(Success(render), "Render of " + type + FailureDetail(render));
            if (!Success(render))
                continue;
            using var stream = AudioStreamWav.LoadFromFile(path);
            var output = KiwiAudioSourceCache.decode(stream, Rate)["samples"].AsVector2Array();
            Check(output.Length == Mathf.RoundToInt((.2 + KiwiAudioEffects.tail_seconds(new GArray { effect })) * Rate),
                "Exact declared tail duration for " + type);
            if (type == "convolution")
                Check(output.Length > 7200 && Math.Abs(output[7200].X - .05) < .001 && Math.Abs(output[7200].Y - .02) < .001,
                    "Known FIR tap amplitude and channel response");
            else
                Check(output.Skip(9600).Sum(sample => sample.LengthSquared()) > .00000001, "Nonzero modeled tail for " + type);
            if (type == "pingpong")
            {
                Check(output.Length > 7199 && Math.Abs(output[7199].X) > .05 && Math.Abs(output[7199].Y) < .0001, "First echo left only");
                Check(output.Length > 11999 && Math.Abs(output[11999].Y) > .01 && Math.Abs(output[11999].X) < .0001, "Second echo right only");
            }
        }
        using var cancelled = new AudioWorkToken();
        cancelled.cancel();
        Check(KiwiAudioImpulse.generate("plate", new Settings(), Rate, cancelled) == null, "Impulse model cancellation");
    }

    private static void SaveResults(string name, GArray values)
    {
        using var file = FileAccess.Open($"user://{name}.json", FileAccess.ModeFlags.Write);
        file?.StoreString(Json.Stringify(values, " "));
    }

    private void Pitch(string directory)
    {
        var samples = new Vector2[Rate * 3];
        for (int index = 0; index < samples.Length; index++)
            samples[index] = Vector2.One * (float)(.2 * Math.Sin(Math.Tau * 440 * index / Rate));
        using var source = KiwiAudioSourceCache.to_wav(samples, Rate);
        var results = new GArray();
        CheckParameterBoundaries(source, directory, new[] { "hq_pitch", "formant", "time_warp", "audio_fm", "distance" }, false, results);
        using var document = Document(source);
        var actor = document.actors[0];
        actor.values["automation"] = new Settings { ["pitch"] = HoldCurve(1, 2) };
        var rendered = Render(document, directory.PathJoin("bend.wav"), false);
        Check(Success(rendered), "Clip pitch automation renders" + FailureDetail(rendered));
        if (Success(rendered))
        {
            using var stream = AudioStreamWav.LoadFromFile(rendered["path"].AsString());
            var output = KiwiAudioSourceCache.decode(stream, Rate)["samples"].AsVector2Array();
            Check(Math.Abs(SpectralCenter(output, 24000, 380, 500) - 440) < 3
                && Math.Abs(SpectralCenter(output, 108000, 810, 950) - 880) < 3,
                "Pitch-ratio automation changes actual frequency");
            Check(output.Length == samples.Length, "Pitch bend preserves exact duration");
        }
        var effect = KiwiAudioEffects.create("hq_pitch");
        effect["automation"].AsGodotDictionary()["semitones"] = HoldCurve(0, 12);
        actor.values["automation"] = new Settings();
        actor.values["effects"] = new GArray { effect };
        rendered = Render(document, directory.PathJoin("effect_bend.wav"), false);
        Check(Success(rendered), "Effect pitch automation renders" + FailureDetail(rendered));
        if (Success(rendered))
        {
            using var stream = AudioStreamWav.LoadFromFile(rendered["path"].AsString());
            var output = KiwiAudioSourceCache.decode(stream, Rate)["samples"].AsVector2Array();
            Check(Math.Abs(SpectralCenter(output, 108000, 810, 950) - 880) < 3, "Effect automation reaches Rubber Band");
        }
        SaveResults("pitch_automation_results", results);
    }

    private static GArray HoldCurve(double start, double end) => new()
    {
        new Settings { ["time"] = 0, ["value"] = start, ["curve"] = "hold" },
        new Settings { ["time"] = 1.5, ["value"] = end, ["curve"] = "hold" }
    };

    private static double SpectralCenter(Vector2[] data, int start, double low, double high)
    {
        var frequencies = KiwiAudioAnalysis.spectrum(data, start, 8192);
        double weighted = 0, energy = 0;
        for (int index = 0; index < frequencies.Length; index++)
        {
            double hz = index * (double)Rate / (frequencies.Length * 2);
            if (hz < low || hz > high)
                continue;
            double magnitude = frequencies[index];
            double power = magnitude * magnitude;
            weighted += hz * power;
            energy += power;
        }
        return weighted / Math.Max(.00000001, energy);
    }

    private static string FailureDetail(Settings result) =>
        result.TryGetValue("error", out var error) && error.AsString().Length > 0
            ? " (" + error.AsString() + ")"
            : "";
}
