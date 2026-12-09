using Godot;
using System;
using System.Collections.Generic;
using System.Globalization;

internal sealed class CompositeAudioPlan
{
    private readonly record struct Part(string Path, double Offset, double Start, double Length, double Rate, double Volume,
        double Pitch = 1, double Pan = 0, double FadeIn = 0, double FadeOut = 0, double TrimStart = 0, double FullLength = 0,
        string? GainEnvelope = null, string? PanEnvelope = null, string? MuteEnvelope = null);
    private readonly List<Part> _parts = new();

    internal static CompositeAudioPlan From(Resource document, string stagingDirectory, double start = 0,
        double? duration = null)
    {
        var plan = new CompositeAudioPlan();
        using var sceneAudio = new ActorSceneExportOperations();
        var visited = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        if (document.ResourcePath.Length > 0) visited.Add(DocumentPath(document.ResourcePath));
        plan.AddComposition(document, sceneAudio, stagingDirectory,
            new Window(start, 0, duration ?? document.Get("duration").AsDouble(), 1, 0), visited);
        return plan;
    }

    private readonly record struct Window(double SourceTime, double OutputTime, double Length, double Speed, double Gain);

    private static string DocumentPath(string path) => ProjectSettings.GlobalizePath(path).SimplifyPath();

    private void AddComposition(Resource document, ActorSceneExportOperations sceneAudio, string stagingDirectory,
        Window window, HashSet<string> visited)
    {
        var layers = new Dictionary<string, Resource>();
        using var values = document.Get("layers").AsGodotArray();
        foreach (var value in values)
            if (value.As<Resource>() is { } layer) layers[layer.Get("id").AsString()] = layer;
        string solo = document.Get("solo_layer_id").AsString();
        double duration = document.Get("duration").AsDouble();
        double sourceEnd = Math.Min(duration, window.SourceTime + window.Length * window.Speed);
        if (!(sourceEnd > window.SourceTime)) return;

        foreach (var layer in layers.Values)
        {
            var kind = (CompositeLayer.Kind)layer.Get("kind").AsInt32();
            if (kind is not (CompositeLayer.Kind.Video or CompositeLayer.Kind.Cgi or CompositeLayer.Kind.Vfx
                or CompositeLayer.Kind.LinkedComposition)) continue;
            string id = layer.Get("id").AsString();
            using var settings = layer.Get("settings").AsGodotDictionary();
            bool footage = kind == CompositeLayer.Kind.Video;
            // A VFX layer often reuses the same scene as its CGI beauty layer.
            if (!settings.GetValueOrDefault("audio_enabled", kind != CompositeLayer.Kind.Vfx).AsBool()) continue;

            double start = layer.Get("start_time").AsDouble(), end = layer.Get("end_time").AsDouble();
            double offset = layer.Get("source_time_offset").AsDouble(), speed = layer.Get("playback_speed").AsDouble();
            if (!double.IsFinite(start + offset + end + speed) || speed <= 0 || start < 0 || offset < 0) continue;
            double visibleStart = Math.Max(start, window.SourceTime);
            double visibleEnd = Math.Min(end >= 0 ? end : duration, sourceEnd);
            if (!Visible(id, solo, layers, ref visibleStart, ref visibleEnd)) continue;
            offset += (visibleStart - start) * speed;
            start = window.OutputTime + (visibleStart - window.SourceTime) / window.Speed;
            double length = (visibleEnd - visibleStart) / window.Speed;
            speed *= window.Speed;
            if (length <= 0 || speed is < .0001 or > 10000 || !double.IsFinite(offset + start + length + speed)) continue;
            double volume = Math.Clamp(settings.GetValueOrDefault("audio_gain_db", 0.0).AsDouble(), -80, 24);
            volume = Math.Clamp(window.Gain + (double.IsFinite(volume) ? volume : 0), -160, 48);
            string source = layer.Get("source_path").AsString();
            if (footage)
            {
                using var media = ActorVideo.info(source);
                if (!media.GetValueOrDefault("audio", false).AsBool()) continue;
                length = Math.Min(length, (media.GetValueOrDefault("duration", 0).AsDouble() - offset) / speed);
                if (length > 0) _parts.Add(new Part(ProjectSettings.GlobalizePath(source), offset, start, length, speed, volume));
            }
            else if (kind == CompositeLayer.Kind.LinkedComposition)
            {
                if (source.Length == 0 || visited.Count >= 32 || !ResourceLoader.Exists(source)) continue;
                string key = DocumentPath(source);
                if (!visited.Add(key)) continue;
                try
                {
                    using var linked = ResourceLoader.Load<Resource>(source, cacheMode: ResourceLoader.CacheMode.Ignore);
                    if (linked is CompositingDocument)
                        AddComposition(linked, sceneAudio, stagingDirectory, new Window(offset, start, length, speed, volume), visited);
                }
                finally { visited.Remove(key); }
            }
            else if (settings.GetValueOrDefault("live_scene", false).AsBool() && ResourceLoader.Exists(source))
            {
                using var scene = ResourceLoader.Load<ActorSceneData>(source, cacheMode: ResourceLoader.CacheMode.Ignore);
                if (scene != null) AddScene(scene, sceneAudio, stagingDirectory, offset, start, length, speed, volume);
            }
        }
    }

    private void AddScene(ActorSceneData scene, ActorSceneExportOperations audio, string directory,
        double sceneOffset, double start, double length, double speed, double volume)
    {
        var audioActors = new Dictionary<string, ActorData>();
        foreach (var actor in scene.actors)
            if (actor.type_id == "audio" && (!actor.get_value("muted", false).AsBool() ||
                actor.animation_track(new[] { "muted" })?.keys.Count is > 0))
                audioActors[actor.id] = actor;
        double sceneEnd = sceneOffset + length * speed;
        foreach (var clip in scene.clips)
        {
            double combinedSpeed = clip.playback_speed * speed;
            if (!audioActors.TryGetValue(clip.actor_id, out var actor) || clip.playback_speed <= 0 ||
                !double.IsFinite(clip.start_time + clip.duration + clip.source_offset) ||
                combinedSpeed is < .0001 or > 10000 || !double.IsFinite(combinedSpeed)) continue;
            double from = Math.Max(sceneOffset, clip.start_time), to = Math.Min(sceneEnd, clip.start_time + clip.duration);
            if (to <= from) continue;
            string source = audio.audio_source(actor.get_value("audio"), directory, _parts.Count);
            if (source.Length == 0) continue;

            double Value(string property, double fallback)
            {
                double value = actor.get_value(property, fallback).AsDouble();
                return double.IsFinite(value) ? value : fallback;
            }
            double actorGain = Value("volume_db", 0), pan = Math.Clamp(Value("pan", 0), -1, 1);
            double fullLength = clip.duration / speed;
            string? Envelope(string key, double fallback, bool discrete = false) =>
                SceneAudioAutomation.Expression(actor, key, clip.source_offset, combinedSpeed, fullLength, fallback, discrete);
            string? gainEnvelope = Envelope("volume_db", actorGain);
            if (gainEnvelope != null)
                gainEnvelope = $"clip(({gainEnvelope})+({SceneAudioAutomation.Number(volume)}),-160,48)";
            _parts.Add(new Part(source, clip.source_offset, start + (from - sceneOffset) / speed,
                (to - from) / speed, combinedSpeed, Math.Clamp(volume + actorGain, -160, 48),
                Math.Clamp(Value("pitch", 1), .01, 100), pan,
                Math.Clamp(Value("fade_in", 0), 0, clip.duration) / speed,
                Math.Clamp(Value("fade_out", 0), 0, clip.duration) / speed,
                (from - clip.start_time) / speed, fullLength, gainEnvelope, Envelope("pan", pan),
                Envelope("muted", actor.get_value("muted", false).AsBool() ? 1 : 0, discrete: true)));
        }
    }

    private static bool Visible(string id, string solo, Dictionary<string, Resource> layers, ref double start, ref double end)
    {
        var visited = new HashSet<string>();
        bool inSolo = solo.Length == 0;
        while (id.Length > 0 && layers.TryGetValue(id, out var layer))
        {
            if (!visited.Add(id)) return false;
            if (!layer.Get("visible").AsBool()) return false;
            double layerStart = layer.Get("start_time").AsDouble();
            double layerEnd = layer.Get("end_time").AsDouble();
            if (!double.IsFinite(layerStart) || !double.IsFinite(layerEnd)) return false;
            start = Math.Max(start, layerStart);
            if (layerEnd >= 0) end = Math.Min(end, layerEnd);
            if (!(end > start)) return false;
            inSolo |= id == solo;
            id = layer.Get("parent_id").AsString();
        }
        // Visual evaluation starts from root layers; an orphaned layer must
        // not contribute audio when its parent no longer exists.
        return id.Length == 0 && inSolo;
    }

    internal bool Append(ICollection<string> arguments, double duration, string stagingDirectory)
    {
        if (_parts.Count == 0) return false;
        string Number(double value) => value.ToString("0.#########", CultureInfo.InvariantCulture);
        var filters = new List<string>();
        var outputs = new List<string>();
        for (int index = 0; index < _parts.Count; index++)
        {
            var part = _parts[index];
            arguments.Add("-i");
            arguments.Add(part.Path);
            string output = "[mix" + index + "]";
            outputs.Add(output);
            double fullLength = part.FullLength > 0 ? part.FullLength : part.Length;
            var chain = new List<string>
            {
                "atrim=start=" + Number(part.Offset) + ":duration=" + Number(fullLength * part.Rate),
                "asetpts=PTS-STARTPTS",
                "aformat=sample_rates=48000:channel_layouts=stereo"
            };
            if (Math.Abs(part.Pitch - 1) > .00001)
            {
                chain.Add("asetrate=" + Number(Math.Round(48000 * part.Pitch)));
                chain.Add("aresample=48000");
            }
            double tempo = part.Rate / part.Pitch;
            while (tempo > 2) { chain.Add("atempo=2"); tempo /= 2; }
            while (tempo < .5) { chain.Add("atempo=0.5"); tempo *= 2; }
            if (Math.Abs(tempo - 1) > .00001) chain.Add("atempo=" + Number(tempo));
            if (part.GainEnvelope != null || part.PanEnvelope != null || part.MuteEnvelope != null)
                SceneAudioAutomation.AppendFilters(chain, part.GainEnvelope ?? Number(part.Volume),
                    part.PanEnvelope ?? Number(part.Pan), part.MuteEnvelope);
            else
            {
                if (Math.Abs(part.Volume) > .00001) chain.Add("volume=" + Number(Math.Pow(10, part.Volume / 20)));
                if (Math.Abs(part.Pan) > .00001)
                    chain.Add("pan=stereo|c0=" + Number(Math.Min(1, 1 - part.Pan)) + "*c0|c1=" + Number(Math.Min(1, 1 + part.Pan)) + "*c1");
            }
            if (part.FadeIn > 0) chain.Add("afade=t=in:st=0:d=" + Number(part.FadeIn));
            if (part.FadeOut > 0) chain.Add("afade=t=out:st=" + Number(fullLength - part.FadeOut) + ":d=" + Number(part.FadeOut));
            if (part.TrimStart > 0 || part.Length < fullLength)
            {
                chain.Add("atrim=start=" + Number(part.TrimStart) + ":duration=" + Number(part.Length));
                chain.Add("asetpts=PTS-STARTPTS");
            }
            chain.Add("adelay=" + Number(Math.Round(part.Start * 48000)) + "S:all=1");
            chain.Add("asetpts=N/SR/TB");
            filters.Add("[" + (index + 1) + ":a:0]" + string.Join(',', chain) + output);
        }
        filters.Add(string.Concat(outputs) + "amix=inputs=" + outputs.Count + ":normalize=0:dropout_transition=0,apad,atrim=duration=" +
            Number(duration) + "[audio]");
        string graph = string.Join(';', filters);
        if (graph.Length > 8000)
        {
            string graphPath = System.IO.Path.Combine(stagingDirectory, "mix.ffgraph");
            System.IO.File.WriteAllText(graphPath, graph);
            arguments.Add("-filter_complex_script");
            arguments.Add(graphPath);
        }
        else
        {
            arguments.Add("-filter_complex");
            arguments.Add(graph);
        }
        foreach (string argument in new[] { "-map", "0:v:0", "-map", "[audio]", "-c:a", "aac", "-b:a", "192k" })
            arguments.Add(argument);
        return true;
    }
}
