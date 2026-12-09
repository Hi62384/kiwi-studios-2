using Godot;
using System;
using System.Buffers.Binary;
using System.Linq;

public partial class AudioSampleValueTest : Node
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

        var playback = new KiwiAudioPlayback();
        try
        {
            var samples = new Vector2[4800];
            Array.Fill(samples, new Vector2(.1f, -.2f));
            using var source = KiwiAudioSourceCache.to_wav(samples, 48000, true);
            using var session = new KiwiAudioEditSession { document = KiwiAudioDocument.from_source(source) };
            var actor = session.document.actors[0];
            var clip = session.document.clips[0];
            actor.values["fade_in"] = 0.0;
            actor.values["fade_out"] = 0.0;
            byte[] original = source.Data;
            var selection = new Vector2I(100, 101);

            var result = KiwiAudioRegionEdit.prepare(clip, actor, source, "set_amplitude", selection, 48000, .7, 0);
            Check(result["error"].AsString().Length == 0, "A single-channel sample edit prepares successfully");
            var bytes = result["stream"].As<AudioStreamWav>().Data;
            Check(bytes.Length == 4 && Math.Abs(BinaryPrimitives.ReadInt16LittleEndian(bytes) / 32768.0 - .7) < .0001
                && Math.Abs(BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(2)) / 32768.0 + .2) < .0001,
                "Numeric amplitude changes only the chosen channel and frame");
            Check(source.Data.SequenceEqual(original), "Sample editing does not alter original PCM");

            var applied = KiwiAudioRegionEdit.apply(session, result);
            Check(applied["error"].AsString().Length == 0 && session.document.clips.Count == 3,
                "Sample edit preserves adjacent source windows");
            session.undo();
            Check(session.document.clips.Count == 1 && session.document.actors[0].values["audio"].As<AudioStream>() == source,
                "Undo restores the original shared source");
            Check(KiwiAudioRegionEdit.prepare(clip, actor, source, "set_amplitude", selection, 48000, 2.0)["error"].AsString().Length > 0,
                "Out-of-range amplitudes are rejected");

            playback.exact_preview_active = true;
            Check(!playback.meter_supported("track") && playback.meter_supported(),
                "Rendered playback does not advertise native per-track meters");
            playback.exact_preview_active = false;
            Check(playback.meter_supported("track"), "Native playback exposes native route meters");
        }
        catch (Exception error)
        {
            failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            playback.Free();
            GD.Print($"AUDIO_SAMPLE_VALUE checks={checks} failures={failures}");
            GetTree().Quit(failures);
        }
    }
}
