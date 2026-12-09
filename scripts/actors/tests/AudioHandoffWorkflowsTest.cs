using Godot;
using System;
using System.Buffers.Binary;
using System.Linq;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class AudioHandoffWorkflowsTest : Node
{
    private int _checks;
    private int _failures;

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool passed, string label)
    {
        _checks++;
        if (!passed) _failures++;
        GD.Print(passed ? "PASS " : "FAIL ", label);
    }

    private static Settings At(GArray items, int index) => items[index].AsGodotDictionary();
    private static GArray ArrayOf(Settings item, string key) => item[key].AsGodotArray();
    private static string ErrorText(Settings result) => result.TryGetValue("error", out var resultError) ? resultError.AsString() : "";
    private static bool Success(Settings result) => result.TryGetValue("success", out var value) && value.AsBool();

    private void Run()
    {
        string directory = ProjectSettings.GlobalizePath("user://audio_workspace/jobs/" + ActorData.new_id());
        try
        {
            var samples = new Vector2[32000];
            Array.Fill(samples, new Vector2(.1f, .1f));
            using var stream = KiwiAudioSourceCache.to_wav(samples, 8000);
            using var session = new KiwiAudioEditSession { document = new KiwiAudioDocument() };
            DialogueAndBundle(session, stream);
            LinkedPatterns();
            RoutingAndConductor(session, stream);
            DirAccess.MakeDirRecursiveAbsolute(directory);
            Restoration(directory, stream);
            TemplatesAndPresets();
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            KiwiAudioRenderer._remove_owned(directory);
            GD.Print($"AUDIO_HANDOFF_WORKFLOWS checks={_checks} failures={_failures}");
            GetTree().Quit(_failures);
        }
    }

    private void DialogueAndBundle(KiwiAudioEditSession session, AudioStream stream)
    {
        var document = session.document;
        string track = document.add_track("Dialogue")["id"].AsString();
        var first = document.insert_source(stream, track, 0, "One") ?? throw new InvalidOperationException("Missing first clip");
        var second = document.insert_source(stream, track, 5, "Two") ?? throw new InvalidOperationException("Missing second clip");
        foreach (var actor in document.actors)
            actor.values["fade_in"] = actor.values["fade_out"] = 0.0;
        var entries = new GArray();
        foreach (var clip in document.clips)
        {
            entries.Add(new Settings
            {
                ["id"] = clip.id,
                ["data"] = new Settings { ["duration"] = 4.0, ["silences"] = new GArray { new Settings { ["start"] = 1.0, ["end"] = 2.0 } } },
                ["identity"] = KiwiAudioEditSession.silence_source_identity(document.actor_for_clip(clip.id)!)
            });
        }
        var prepared = AudioDialogueBatch.prepare(session, entries, 0);
        Check(ErrorText(prepared).Length == 0, "Multi-clip plans preserve a single revision");
        var plans = ArrayOf(prepared, "plans");
        var selectedRanges = new GArray { new GArray { 0 }, new GArray { 0 } };
        var preview = AudioDialogueBatch.review(session, plans, selectedRanges, "track_following", .02);
        Check(ErrorText(preview).Length == 0 && Mathf.IsEqualApprox(preview["removed"].AsDouble(), 2), "Batch review computes ripple before mutation");
        var parts = ArrayOf(At(ArrayOf(preview, "operations"), 0), "parts");
        var left = At(parts, 0)["clip"].As<ActorClip>();
        var right = At(parts, 1)["clip"].As<ActorClip>();
        Check(left.start_time + left.duration > right.start_time, "Cleanup creates an actual overlap");
        var applied = AudioDialogueBatch.apply(session, plans, selectedRanges, "track_following", .02);
        Check(ErrorText(applied).Length == 0 && session.document.clips.Count == 4, "Two dialogue edits apply atomically");
        Check(Mathf.IsEqualApprox(session.document.clip_for_id(second.id)!.start_time, 4), "Ripple moves the later clips exactly once");
        session.undo();
        Check(session.document.clips.Count == 2 && Mathf.IsEqualApprox(session.document.clip_for_id(second.id)!.start_time, 5),
            "One undo restores the edit queue");
        Check(ErrorText(AudioDialogueBatch.apply(session, plans, selectedRanges, "clip", .01)).Length > 0, "Stale plans cannot apply again");

        var selected = AudioLayerBundle.selected(session.document, new GArray { first.id, second.id });
        Check(ErrorText(selected).Length == 0, "Selected clips form a native layer bundle");
        using var target = new KiwiAudioEditSession { document = new KiwiAudioDocument() };
        target.document.add_track("Existing");
        string error = AudioLayerBundle.insert(target, selected["document"].As<RefCounted>(), 2);
        Check(error.Length == 0 && target.document.clips.Count == 2 && target.document.clips[0].id != first.id,
            "Bundle inserts independent IDs and shared sources");
        Check(Mathf.IsEqualApprox(target.document.clips[1].start_time, 7) && target.document.validate().Length == 0,
            "Bundle preserves relative placement and usable routes");
        target.undo();
        Check(target.document.clips.Count == 0, "Bundle insertion is a single undo");
    }

    private void LinkedPatterns()
    {
        var pattern = KiwiAudioComposer.drum_pattern("electronic", .6, .4, false, 7);
        pattern["start"] = 0.0;
        pattern["section_id"] = "verse";
        pattern["id"] = "bar0";
        var second = pattern.Duplicate(true);
        second["start"] = 4.0;
        second["id"] = "bar1";
        var linked = AudioLinkedPatterns.from_part(new Settings { ["patterns"] = new GArray { pattern, second }, ["pattern_beats"] = 8.0 }, new GArray { 4, 4 });
        var definitions = linked["definitions"].AsGodotDictionary();
        var instances = ArrayOf(linked, "instances");
        Check(definitions.Count == 1 && instances.Count == 2, "Identical bars share a retained definition");
        using var actor = new ActorData();
        actor.values["drum_patterns"] = definitions;
        actor.values["drum_instances"] = instances;
        actor.values["notes"] = AudioLinkedPatterns.notes(actor);
        actor.values["pattern_beats"] = 8.0;
        var data = KiwiAudioPreset.pattern_data(actor);
        Check(KiwiAudioPreset.validate_pattern(data).Length == 0 && data.ContainsKey("drum_instances"), "Preset retains canonical linked drums");
        var invalid = At(instances, 0).Duplicate(true);
        invalid["id"] = "bad";
        invalid["length"] = double.PositiveInfinity;
        Check(AudioLinkedPatterns.validate(definitions, new GArray { invalid }).Length > 0, "Non-finite linked timing is rejected");
        var before = AudioLinkedPatterns.notes(actor);
        var lanes = ArrayOf(definitions.Values.First().AsGodotDictionary(), "lanes");
        var values = ArrayOf(At(lanes, 0), "values");
        for (int index = 0; index < values.Count; index++)
            values[index] = 0.0;
        var after = AudioLinkedPatterns.notes(actor);
        Check(after.Count < before.Count && !after.Any(note => note.AsGodotDictionary()["pitch"].AsInt32() == 36),
            "Editing one linked pattern updates every instance");
        AudioLinkedPatterns.detach(actor);
        Check(!actor.values.ContainsKey("drum_instances") && GD.VarToStr(actor.values["notes"]) == GD.VarToStr(after),
            "Detach keeps the editable derived notes");
    }

    private void RoutingAndConductor(KiwiAudioEditSession session, AudioStream stream)
    {
        var group = session.document.add_track("Bus", "group");
        string groupId = group["id"].AsString();
        session.document.tracks[0]["output"] = groupId;
        Check(ErrorText(AudioGroupFreeze.members(session.document, groupId)).Length == 0, "Closed routed group can be frozen");
        Check(AudioGroupFreeze.apply(session, groupId, stream).Length == 0 && session.document.tracks[0]["locked"].AsBool()
            && group.ContainsKey("freeze_members"), "Group freeze preserves and locks source routes");
        session.undo();
        Check(!session.document.tracks[0]["locked"].AsBool() && session.document.tracks.Count == 2, "One undo restores frozen group members");

        var target = new Settings
        {
            ["owner_kind"] = "track", ["owner_id"] = session.document.tracks[0]["id"],
            ["parameter"] = "pan", ["effect_id"] = ""
        };
        var modulation = new Settings { ["target"] = target, ["shape"] = "triangle", ["rate"] = 2.0, ["center"] = 0.0, ["depth"] = .7, ["sync"] = false };
        Check(AudioModulationMatrix.apply(session, new GArray { modulation }).Length == 0
            && session.document.tracks[0]["automation"].AsGodotDictionary()["pan"].AsGodotArray().Count > 0, "Modulation matrix writes route automation");
        session.undo();
        Check(session.document.tracks[0]["automation"].AsGodotDictionary().Count == 0, "Undo restores the original curves");

        var instrument = KiwiAudioInstruments.default_instrument("poly");
        instrument["modulators"] = new GArray
        {
            new Settings { ["kind"] = "step", ["target"] = "pan", ["rate"] = 1.0, ["amount"] = 1.0, ["values"] = new GArray { 1.0 } }
        };
        var notes = new GArray { new Settings { ["pitch"] = 60, ["start"] = 0.0, ["duration"] = .1, ["velocity"] = .5 } };
        using var panned = KiwiAudioInstruments.render_notes(notes, instrument, 120, 8000);
        var samples = KiwiAudioSourceCache.decode(panned, 8000)["samples"].AsVector2Array();
        double left = samples.Sum(value => value.X * (double)value.X);
        double right = samples.Sum(value => value.Y * (double)value.Y);
        Check(right > 0 && left < right * .001, "Instrument modulation pans the rendered channel energy");

        using var timing = new KiwiAudioEditSession { document = KiwiAudioDocument.from_source(stream) };
        var actor = timing.document.actors[0];
        var clip = timing.document.clips[0];
        actor.values["pattern_beats"] = 8.0;
        actor.values["source_bpm"] = 120.0;
        actor.values["source_duration"] = 4.0;
        actor.values["notes"] = new GArray { KiwiAudioComposer.new_note(60, 0, 1, .7, 0) };
        timing.document.tempo_points.Add(new Settings { ["beat"] = 4.0, ["bpm"] = 60.0 });
        Check(AudioConductorFit.apply(timing, new GArray { clip.id }).Length == 0 && Mathf.IsEqualApprox(clip.duration, 6),
            "Explicit conductor fit follows variable tempo and preserves beats");
        Check(Mathf.IsZeroApprox(clip.start_time) && actor.values["notes"].AsGodotArray().Count == 1,
            "Conductor fit preserves the absolute start and note identity");
        timing.undo();
        Check(Mathf.IsEqualApprox(timing.document.clips[0].duration, 4), "Conductor fit is one undo action");
    }

    private void Restoration(string directory, AudioStream stream)
    {
        var raw = new byte[8000 * 8];
        for (int index = 0; index < 8000; index++)
        {
            float value = (float)(.3 * Math.Sin(Math.Tau * 900 * index / 8000) * Math.Exp(-index / 800.0));
            BinaryPrimitives.WriteSingleLittleEndian(raw.AsSpan(index * 8), value);
            BinaryPrimitives.WriteSingleLittleEndian(raw.AsSpan(index * 8 + 4), value);
        }
        string input = directory.PathJoin("input.f32"), output = directory.PathJoin("output.f32");
        using (var file = FileAccess.Open(input, FileAccess.ModeFlags.Write))
            file.StoreBuffer(raw);
        var effect = KiwiAudioEffects.create("dereverb");
        var parameters = effect["parameters"].AsGodotDictionary();
        parameters["decay"] = 2.0;
        parameters["strength"] = 1.0;
        Check(Success(AudioRestoration.process_f32(input, output, effect, 8000)), "Offline multiband decay suppression completes");
        byte[] processed = FileAccess.GetFileAsBytes(output);
        double wet = 0, dry = 0;
        if (processed.Length == raw.Length)
        {
            for (int index = 2400; index < 6000; index++)
            {
                wet += Math.Pow(BinaryPrimitives.ReadSingleLittleEndian(processed.AsSpan(index * 8)), 2);
                dry += Math.Pow(BinaryPrimitives.ReadSingleLittleEndian(raw.AsSpan(index * 8)), 2);
            }
        }
        Check(processed.Length == raw.Length && wet < dry * .8, "Decay suppression preserves timing and reduces a falling tail");
        if (ActorVideo.executable("ffmpeg").Length == 0) return;
        using var document = KiwiAudioDocument.from_source(stream);
        var options = new Settings { ["sample_rate"] = 8000, ["bit_depth"] = 16, ["include_tail"] = false };
        Check(Success(KiwiAudioRenderer.render(document, directory.PathJoin("source.wav"), options)), "Restoration fixture renders");
        document.actors[0].values["effects"] = new GArray { effect };
        var rendered = KiwiAudioRenderer.render(document, directory.PathJoin("restored.wav"), options);
        Check(Success(rendered), "Decay suppression participates in the ordered render stack " + ErrorText(rendered));
    }

    private void TemplatesAndPresets()
    {
        foreach (string name in KiwiAudioTemplates.names())
        {
            using var template = KiwiAudioTemplates.create(name);
            Check(template.validate().Length == 0 && template.tracks.Any(track => track["kind"].AsString() == "group"),
                "Template has valid routing " + name);
        }
        string folder = AudioPresetStore.root();
        DirAccess.MakeDirRecursiveAbsolute(folder);
        string path = folder.PathJoin(ActorData.new_id() + ".tres");
        using var preset = new KiwiAudioPreset { id = ActorData.new_id(), label = "Restore test" };
        if (ResourceSaver.Save(preset, path) != Error.Ok)
            throw new InvalidOperationException("Could not save the preset fixture.");
        Check(AudioPresetStore.rename(path, FileAccess.GetSha256(path), "Renamed").Length == 0, "Preset rename retains an original backup");
        Check(AudioPresetStore.remove(path, FileAccess.GetSha256(path)).Length == 0 && !FileAccess.FileExists(path),
            "Preset removal moves the file into recovery");
        var recovery = AudioPresetStore.recoverable();
        Check(recovery.Count > 0, "Recovery exposes removed and earlier preset versions");
        if (recovery.Count > 0)
            Check(AudioPresetStore.restore(recovery[^1]).Length == 0, "Restore creates an independent library preset");
    }
}
