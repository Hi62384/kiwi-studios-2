using Godot;
using System;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class AudioMediaRepairTest : Node
{
    private int _checks;
    private int _failures;

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool result, string label)
    {
        _checks++;
        if (!result) _failures++;
        GD.Print(result ? "PASS " : "FAIL ", label);
    }

    private static string ImpulsePath(KiwiAudioDocument document) =>
        document.master["effects"].AsGodotArray()[0].AsGodotDictionary()["parameters"].AsGodotDictionary()["impulse_path"].AsString();

    private void Run()
    {
        string directory = $"user://media_repair_{ActorData.new_id()}";
        string destination = directory.PathJoin("replacement.wav");
        try
        {
            DirAccess.MakeDirRecursiveAbsolute(directory);
            using var stream = KiwiAudioSourceCache.to_wav(new Vector2[48000], 48000);
            if (stream.SaveToWav(destination) != Error.Ok)
                throw new InvalidOperationException("Could not save the relink fixture.");
            string missing = directory.PathJoin("missing.wav");
            using var session = new KiwiAudioEditSession { document = KiwiAudioDocument.from_source(stream) };
            var document = session.document;
            var clip = document.clips[0];
            var actor = document.actors[0];
            clip.duration = .5;
            clip.source_offset = .1;
            actor.values["audio"] = actor.values["original_audio"] = missing;
            var second = document.add_track("Sampler", "instrument");
            var sampleClip = document.insert_source(stream, second["id"].AsString(), 0, "Sampler")
                ?? throw new InvalidOperationException("Could not add sampler clip.");
            var sampler = document.actor_for_clip(sampleClip.id) ?? throw new InvalidOperationException("Missing sampler actor.");
            sampler.values["instrument"] = new Settings
            {
                ["kind"] = "multisample",
                ["multisamples"] = new GArray { new Settings { ["sample"] = missing, ["root_pitch"] = 60, ["low"] = 0, ["high"] = 127 } }
            };
            document.tracks[0]["instrument"] = new Settings { ["kind"] = "sampler", ["sample"] = missing, ["loop_start"] = .1, ["loop_end"] = .8 };
            document.master["effects"] = new GArray
            {
                new Settings { ["id"] = "ir", ["type"] = "convolution", ["parameters"] = new Settings { ["impulse_path"] = missing } }
            };
            var scan = AudioMediaRepair.scan(document);
            var entries = scan["entries"].AsGodotArray();
            Check(scan["error"].AsString().Length == 0 && entries.Count == 1, "One review groups clip, sampler and impulse references");
            var entry = entries[0].AsGodotDictionary();
            Check(entry["count"].AsInt32() == 4 && entry["missing"].AsBool(), "All four active references are reported and provenance is excluded");
            var probe = KiwiAudioEditSession.probe_audio_relink(destination, null);
            Check(probe["error"].AsString().Length == 0, "Replacement probe accepts a bounded PCM source");
            string problem = AudioMediaRepair.apply(session, document, session.revision, missing, probe);
            Check(problem.Length == 0, "Matching references are repaired atomically " + problem);
            Check(actor.id == clip.actor_id && clip.source_offset == .1 && clip.duration == .5, "Relinking preserves actor identity and clip geometry");
            var sampleMap = sampler.values["instrument"].AsGodotDictionary()["multisamples"].AsGodotArray()[0].AsGodotDictionary();
            Check(sampleMap["sample"].AsString() == destination && document.tracks[0]["instrument"].AsGodotDictionary()["sample"].AsString() == destination
                && ImpulsePath(document) == destination, "Sampler and impulse references retain their editable associations");
            Check(actor.values["original_audio"].AsString() == missing, "Original-source provenance is retained");
            session.undo();
            document = session.document;
            Check(document.actors[0].values["audio"].AsString() == missing && ImpulsePath(document) == missing,
                "One undo restores every repaired reference");
            var track = document.tracks[0];
            track["locked"] = true;
            Check(AudioMediaRepair.apply(session, document, session.revision, missing, probe).Length > 0
                && document.actors[0].values["audio"].AsString() == missing, "Locked owners reject the entire repair");
            track["locked"] = false;
            var trackInstrument = track["instrument"].AsGodotDictionary();
            trackInstrument["loop_end"] = 4.0;
            Check(AudioMediaRepair.apply(session, document, session.revision, missing, probe).Length > 0,
                "Replacement cannot silently truncate a sampler loop");
            trackInstrument["loop_end"] = .8;
            Check(AudioMediaRepair.apply(session, document, session.revision - 1, missing, probe).Length > 0,
                "Stale review revisions cannot mutate the composition");
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            DirAccess.RemoveAbsolute(destination);
            DirAccess.RemoveAbsolute(directory);
            GD.Print($"AUDIO_MEDIA_REPAIR checks={_checks} failures={_failures}");
            GetTree().Quit(_failures);
        }
    }
}
