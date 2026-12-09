using Godot;
using System;
using System.Linq;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class AudioSignalProcessingTest : Node
{
    private const int Rate = 48000;
    [Export(PropertyHint.Enum, "Wave Transform,Noise Profile,Processed Analysis")]
    public int Suite { get; set; }
    private int _failures;

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool value, string label)
    {
        if (!value) _failures++;
        GD.Print(value ? "PASS " : "FAIL ", label);
    }

    private async void Run()
    {
        string directory = ProjectSettings.GlobalizePath("user://audio_workspace/jobs/signal_" + ActorData.new_id());
        try
        {
            DirAccess.MakeDirRecursiveAbsolute(directory);
            switch (Suite)
            {
                case 0: WaveTransform(); break;
                case 1: NoiseProfile(directory); break;
                case 2: await ProcessedAnalysis(directory); break;
                default: throw new InvalidOperationException("Unknown signal processing test suite.");
            }
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            KiwiAudioRenderer._remove_owned(directory);
            GD.Print($"AUDIO_SIGNAL_PROCESSING suite={Suite} failures={_failures}");
            GetTree().Quit(_failures);
        }
    }

    private static bool HasError(Settings result) => result.TryGetValue("error", out var error) && error.AsString().Length > 0;
    private static double Frequency(Vector2[] samples, int first, int end)
    {
        int crossings = 0;
        for (int index = first + 1; index < end; index++)
            if (samples[index - 1].X < 0 && samples[index].X >= 0)
                crossings++;
        return crossings * (double)Rate / (end - first);
    }

    private void WaveTransform()
    {
        var samples = new Vector2[Rate * 2];
        for (int index = 0; index < samples.Length; index++)
        {
            double phase = Math.Tau * index / Rate;
            samples[index] = new Vector2((float)(.2 * Math.Sin(440 * phase)), (float)(.15 * Math.Sin(880 * phase)));
        }
        var original = (Vector2[])samples.Clone();
        var pitched = KiwiAudioAnalysis.transform_selection(samples, "pitch_shift", 12000, 84000, 12, 0, Rate);
        Check(!HasError(pitched) && pitched.ContainsKey("samples"), "Selected-channel pitch render succeeds");
        if (pitched.TryGetValue("samples", out var pitchSamples))
        {
            var rendered = pitchSamples.AsVector2Array();
            Check(rendered.Length == samples.Length, "Pitch keeps exact duration");
            Check(rendered.Zip(samples, (x, y) => Math.Abs(x.Y - y.Y)).Max() < .000001, "Unselected right channel remains unchanged");
            Check(rendered.Length >= 72000 && Math.Abs(Frequency(rendered, 24000, 72000) - 880) < 4,
                "Left pitch shifts one octave");
            Check(rendered.Length == samples.Length && rendered.AsSpan(0, 12000).SequenceEqual(samples.AsSpan(0, 12000))
                && rendered.AsSpan(84000).SequenceEqual(samples.AsSpan(84000)), "Pitch preserves samples outside selection");
        }
        var stretched = KiwiAudioAnalysis.transform_selection(samples, "time_stretch", 12000, 84000, 1.5, -1, Rate);
        Check(!HasError(stretched) && stretched.ContainsKey("samples"), "Selection time stretch succeeds");
        if (stretched.TryGetValue("samples", out var stretchSamples))
        {
            var rendered = stretchSamples.AsVector2Array();
            Check(rendered.Length == 132000 && stretched["inserted_frames"].AsInt64() == 108000,
                "Stretch has exact requested frame count");
            Check(rendered.Length >= 96000 && Math.Abs(Frequency(rendered, 24000, 96000) - 440) < 4, "Time stretch preserves pitch");
            Check(rendered.Length == 132000 && rendered.AsSpan(0, 12000).SequenceEqual(samples.AsSpan(0, 12000))
                && rendered.AsSpan(120000).SequenceEqual(samples.AsSpan(84000)), "Stretch preserves samples outside selection");
        }
        Check(samples.SequenceEqual(original), "Time and pitch edits preserve original samples");
        Check(HasError(KiwiAudioAnalysis.transform_selection(samples, "time_stretch", 1, 10, 2, 0, Rate)),
            "Single-channel duration changes are rejected");
        using var token = new AudioWorkToken();
        token.cancel();
        var cancelled = KiwiAudioAnalysis.transform_selection(samples, "pitch_shift", 0, 48000, 12, -1, Rate, token);
        Check(HasError(cancelled) || (cancelled.TryGetValue("success", out var success) && !success.AsBool()),
            "Selection processor honors cancellation");
    }

    private void NoiseProfile(string directory)
    {
        var data = new Vector2[Rate * 3];
        var clean = new Vector2[data.Length];
        using var random = new RandomNumberGenerator { Seed = 728 };
        var noise = Vector2.Zero;
        for (int index = 0; index < data.Length; index++)
        {
            noise = noise.Lerp(new Vector2(random.RandfRange(-1, 1), random.RandfRange(-1, 1)), .4f);
            double phase = Math.Tau * 997 * index / Rate;
            double tone = index < Rate / 2 ? 0 : .12 * Math.Sin(phase) + .04 * Math.Sin(phase * 2);
            clean[index] = Vector2.One * (float)tone;
            data[index] = clean[index] + noise * .08f;
        }

        using var source = KiwiAudioSourceCache.to_wav(data, Rate);
        var profile = KiwiAudioAnalysis.noise_profile(source, 0, .45);
        Check(!HasError(profile) && profile.ContainsKey("noise_profile"), "FFT backend learns the noise-only region");
        if (!profile.TryGetValue("noise_profile", out var profileValues))
            return;
        var bands = profileValues.AsGodotArray().Select(level => level.AsDouble()).ToArray();
        Check(bands.Length == 15, "Learned spectral profile contains fifteen bands");
        Check(bands.Length > 0 && bands.Max() - bands.Min() > 3, "Colored profile is frequency dependent");
        using var document = KiwiAudioDocument.from_source(source);
        document.master["volume_db"] = 0;
        var actor = document.actors[0];
        actor.values["fade_in"] = 0;
        actor.values["fade_out"] = 0;
        var effect = KiwiAudioEffects.create("noise_reduce");
        var parameters = effect["parameters"].AsGodotDictionary();
        parameters["noise_profile"] = profileValues;
        parameters["floor"] = profile["floor"];
        parameters["reduction"] = 12;
        actor.values["effects"] = new GArray { effect };
        var result = KiwiAudioRenderer.render(document, directory.PathJoin("denoised.wav"), RenderOptions());
        bool rendered = result["success"].AsBool();
        Check(rendered, "Profile applies in the ordered render chain");
        if (rendered)
        {
            using var output = AudioStreamWav.LoadFromFile(result["path"].AsString());
            Vector2[] samples = KiwiAudioSourceCache.decode(output, Rate)["samples"].AsVector2Array();
            double before = 0, after = 0, energy = 0;
            for (int index = Rate; index < Rate * 2; index++)
            {
                before += (data[index] - clean[index]).LengthSquared();
                after += (samples[index] - clean[index]).LengthSquared();
                energy += clean[index].LengthSquared();
            }
            double beforeSnr = 10 * Math.Log10(energy / before), afterSnr = 10 * Math.Log10(energy / after);
            GD.Print($"NOISE_PROFILE_SNR {beforeSnr:F3} -> {afterSnr:F3}");
            Check(afterSnr > beforeSnr, "Learned profile improves synthetic signal SNR");
        }
        Check(HasError(KiwiAudioAnalysis.noise_profile(source, 0, .01)), "Too-short noise selection is rejected");
        using var silence = KiwiAudioSourceCache.to_wav(new Vector2[4800], Rate);
        Check(HasError(KiwiAudioAnalysis.noise_profile(silence, 0, .1)), "Silent noise selection is rejected");
    }

    private async Task ProcessedAnalysis(string directory)
    {
        if (ActorVideo.executable("ffmpeg").Length == 0)
            throw new InvalidOperationException("FFmpeg is required for this processed-signal test.");
        var samples = new Vector2[Rate];
        for (int index = 0; index < samples.Length; index++)
            samples[index] = Vector2.One * (float)(.2 * Math.Sin(Math.Tau * 440 * index / Rate));
        using var source = KiwiAudioSourceCache.to_wav(samples, Rate);
        using var document = KiwiAudioDocument.from_source(source);
        var track = document.tracks[0];
        document.master["volume_db"] = track["volume_db"] = 0.0;
        document.master["effects"] = new GArray();
        track["effects"] = new GArray();
        var clip = document.clips[0];
        var actor = document.actors[0];
        clip.source_offset = .2;
        clip.duration = .4;
        actor.values["fade_in"] = actor.values["fade_out"] = 0.0;
        actor.values["volume_db"] = -12.0;
        var gain = KiwiAudioEffects.create("gain");
        gain["parameters"].AsGodotDictionary()["db"] = -6.0;
        actor.values["effects"] = new GArray { gain };
        var result = await Task.Run(() => AudioProcessedAnalysis.rms(document, clip.id));
        Check(!HasError(result), "Processed analysis renders the selected source window");
        var raw = KiwiAudioAnalysis.analyze(source);
        double first = result["rms_db"].AsDouble();
        Check(Math.Abs(raw["rms_db"].AsDouble() - first - 18) < .15, "Processed RMS includes clip and effect gain");
        actor.values["volume_db"] = -6.0;
        var changed = await Task.Run(() => AudioProcessedAnalysis.rms(document, clip.id));
        Check(Math.Abs(changed["rms_db"].AsDouble() - first - 6) < .15, "Analysis cache identity follows audible clip settings");
        var options = RenderOptions();
        options["route_meters"] = true;
        var metered = await Task.Run(() => KiwiAudioRenderer.render(document, directory.PathJoin("metered.wav"), options));
        Check(metered["success"].AsBool(), "Same-render route meter tap compiles");
        var levels = metered["route_meters"].AsGodotDictionary()[track["id"]].AsVector2Array();
        Check(levels.Length > 5 && levels[5].X > -30 && levels[5].X < -20, "Rendered route meter reads post-fader signal");
        clip.duration = 301.0;
        Check(HasError(AudioProcessedAnalysis.rms(document, clip.id)), "Processed analysis enforces the five-minute render bound");
    }

    private static Settings RenderOptions() => new() { ["sample_rate"] = Rate, ["bit_depth"] = 16, ["include_tail"] = false };
}
