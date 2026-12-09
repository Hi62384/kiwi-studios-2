using Godot;
using System;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class AudioDocumentTest : Node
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
        GD.Print($"AUDIO_DOCUMENT checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }

    private void Check(bool passed, string label)
    {
        _checks++;
        if (!passed) _failures++;
        GD.Print(passed ? "PASS " : "FAIL ", label);
    }

    private void Invalid(KiwiAudioDocument document, string label, Action<KiwiAudioDocument> change)
    {
        using var copy = document.snapshot();
        change(copy);
        Check(copy.validate().Length > 0, label);
    }

    private void Run()
    {
        var samples = new Vector2[4800];
        for (int index = 0; index < samples.Length; index++)
        {
            double phase = Math.Tau * index / 48000;
            samples[index] = new Vector2((float)(.1 * Math.Sin(400 * phase)), (float)(.05 * Math.Cos(900 * phase)));
        }
        using var source = KiwiAudioSourceCache.to_wav(samples, 48000);
        using var original = KiwiAudioDocument.from_source(source, "Document regression");
        Check(original.validate().Length == 0, "Valid source document");
        Invalid(original, "Null clip rejected without dereference", copy => copy.clips[0] = null!);
        Invalid(original, "Null actor rejected without dereference", copy => copy.actors[0] = null!);
        foreach (string property in new[] { "sends", "effects", "automation" })
            Invalid(original, "Malformed track " + property, copy => copy.tracks[0][property] = "corrupt");
        Invalid(original, "Malformed individual sends", copy => copy.tracks[0]["sends"] = new GArray { default, 4, "bad" });
        Invalid(original, "Malformed individual effects", copy => copy.tracks[0]["effects"] = new GArray { default, 4 });
        Invalid(original, "Malformed automation points", copy =>
            copy.tracks[0]["automation"] = new Settings { ["pan"] = new GArray { default, 4 } });
        Invalid(original, "Non-finite automation points", copy => copy.tracks[0]["automation"] = new Settings
        {
            ["pan"] = new GArray { new Settings { ["time"] = double.NaN, ["value"] = double.PositiveInfinity } }
        });
        foreach (var meter in new[] { new Vector2I(0, 4), new Vector2I(4, 0), new Vector2I(3, 7) })
            Invalid(original, "Invalid meter " + meter, copy => copy.time_signature = meter);
        Invalid(original, "Non-finite tempo", copy => copy.tempo = double.NaN);
        Invalid(original, "Negative source offset", copy => copy.clips[0].source_offset = -1);
        Invalid(original, "Malformed notes", copy => copy.actors[0].values["notes"] = new GArray { default, "bad" });
        Invalid(original, "Invalid note properties", copy => copy.actors[0].values["notes"] = new GArray
        {
            new Settings { ["pitch"] = -1, ["duration"] = -1, ["velocity"] = double.PositiveInfinity }
        });
        Invalid(original, "Invalid source reference", copy => copy.actors[0].values["audio"] = new Settings { ["corrupt"] = true });
        foreach (var value in KiwiAudioEffects.catalog())
        {
            string id = value["id"].AsString();
            using var copy = original.snapshot();
            copy.tracks[0]["effects"] = new GArray { KiwiAudioEffects.create(id) };
            Check(copy.validate().Length == 0, "Valid default effect " + id);
        }
        using var deepGraph = new KiwiAudioDocument();
        for (int index = 0; index < 2000; index++)
            deepGraph.add_track(index.ToString());
        for (int index = 0; index < 1999; index++)
            deepGraph.tracks[index]["output"] = deepGraph.tracks[index + 1]["id"];
        Check(deepGraph.validate().Length == 0, "2000-track routing validation is iterative");
        deepGraph.tracks[^1]["output"] = deepGraph.tracks[0]["id"];
        Check(deepGraph.validate().Length > 0, "Deep routing feedback is rejected");

        using var snapshot = original.snapshot();
        snapshot.actors[0].values["notes"] = new GArray { new Settings { ["pitch"] = 60 } };
        snapshot.tracks[0]["volume_db"] = -20;
        Check(original.actors[0].values["notes"].AsGodotArray().Count == 0 && original.tracks[0]["volume_db"].AsDouble() == 0,
            "Snapshot metadata is independent");
        Check(snapshot.actors[0].values["audio"].As<AudioStream>() == source, "Snapshot shares immutable source identity");

        using var session = new KiwiAudioEditSession();
        session.open(original);
        session.begin("Nested transaction");
        session.insert_source(source, 1, session.selected_track, "second");
        Check(session.insert_source(default, 2, session.selected_track) == null, "Invalid source import is rejected");
        Check(session._before != null, "A failed nested import preserves the outer transaction");
        session.commit();
        Check(session.document.clips.Count == 2, "Nested edit commits");
        session.undo();
        Check(session.document.clips.Count == 1 && session.document.actors[0].values["audio"].As<AudioStream>() == source,
            "Single undo restores the nested edit and source identity");
        session.redo();
        Check(session.document.clips.Count == 2, "Redo restores the nested edit");
        var points = new GArray
        {
            new Settings { ["time"] = 0.0, ["value"] = -20.0, ["curve"] = "hold" },
            new Settings { ["time"] = 1.0, ["value"] = 0.0, ["curve"] = "hold" }
        };
        Check(KiwiAudioEditSession.automation_value(points, .999, 1) == -20, "Hold preserves the left interval");
        Check(KiwiAudioEditSession.automation_value(points, 1, 1) == 0, "Hold switches at the exact boundary");
        using var fitted = KiwiAudioSourceCache.fit_pattern(source, .25);
        Check(fitted?.Data.Length == 12000 * 4, "Pattern fitting is sample exact");
        Check(KiwiAudioSourceCache.fit_pattern(source, double.PositiveInfinity) == null, "Infinite pattern length is rejected");
        using var token = new AudioWorkToken();
        token.cancel();
        var envelope = KiwiAudioSourceCache.build_envelope(source, token);
        Check(envelope.TryGetValue("cancelled", out var cancelled) && cancelled.AsBool(), "Waveform job honors cancellation");
        var notes = new GArray { new Settings { ["pitch"] = 60, ["start"] = 0, ["duration"] = 100 } };
        Check(KiwiAudioInstruments.render_notes(notes, new Settings { ["id"] = "poly" }, 120, 44100, token) == null,
            "Instrument job honors cancellation");
    }
}
