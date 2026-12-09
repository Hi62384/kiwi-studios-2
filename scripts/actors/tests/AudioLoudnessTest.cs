using Godot;
using System;
using Settings = Godot.Collections.Dictionary;

public partial class AudioLoudnessTest : Node
{
    public override void _Ready()
    {
        const int rate = 48000;
        var samples = new Vector2[rate * 3];
        for (int index = 0; index < samples.Length; index++)
            samples[index] = Vector2.One * (float)(.1 * Math.Sin(Math.Tau * 1000 * index / rate));
        using var source = KiwiAudioSourceCache.to_wav(samples, rate);
        var first = KiwiAudioAnalysis.loudness(source);
        for (int index = 0; index < samples.Length; index++)
            samples[index] *= .5f;
        using var quieter = KiwiAudioSourceCache.to_wav(samples, rate);
        var half = KiwiAudioAnalysis.loudness(quieter);
        using var silent = KiwiAudioSourceCache.to_wav(new Vector2[2], rate);
        var silence = KiwiAudioAnalysis.loudness(silent);
        GD.Print(Json.Stringify(new Settings { ["first"] = first, ["half"] = half, ["silence"] = silence }));
        bool passed = NoError(first) && NoError(half) &&
            Math.Abs(first["integrated_lufs"].AsDouble() - half["integrated_lufs"].AsDouble() - 6.02) < .1 &&
            Math.Abs(first["true_peak_db"].AsDouble() + 20) < .1 &&
            silence.TryGetValue("silent", out var isSilent) && isSilent.AsBool();
        GD.Print("LOUDNESS_TEST ", passed);
        GetTree().Quit(passed ? 0 : 1);
    }

    private static bool NoError(Settings values) =>
        !values.TryGetValue("error", out var error) || error.AsString().Length == 0;
}
