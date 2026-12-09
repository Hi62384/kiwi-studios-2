using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

public partial class ActorSceneExportOperations
{
    private sealed record ThunderSegment(string ActorId, string Path, double Cue, double Start, double End, double Gain);
    private readonly List<ThunderSegment> _thunderSegments = new();
    private readonly Dictionary<string, double> _thunderLengths = new();

    internal void capture_thunder(ActorTimelineEditor editor, EnvironmentActorRuntime? owner, double start, double end)
    {
        if (owner?.source_document?.climate is not { lightning_enabled: true } climate ||
            owner.content == null || owner.actor == null || climate.thunder_audio.Length == 0)
            return;
        var clip = editor.model.clips.FirstOrDefault(item => item.actor_id == owner.actor.id);
        if (clip == null) return;
        start = Math.Max(start, clip.start_time);
        end = Math.Min(end, clip.start_time + clip.duration);
        if (end <= start) return;

        string path = climate.thunder_audio;
        if (!_thunderLengths.TryGetValue(path, out double length))
        {
            var stream = ActorAudio.source(path);
            _thunderLengths[path] = length = stream?.GetLength() ?? 0;
        }
        if (!double.IsFinite(length) || length <= 0) return;
        var camera = owner.GetViewport().GetCamera3D();
        Vector3 position = camera == null ? Vector3.Zero : owner.content.GlobalTransform.AffineInverse() * camera.GlobalPosition;
        double delay = climate.thunder_delay;
        var strike = EnvironmentClimateOperations.RecentStrike(climate, start - delay) ??
            EnvironmentClimateOperations.RecentStrike(climate, end - delay);
        while (strike is { } current && current.Time + delay < end)
        {
            strike = EnvironmentClimateOperations.NextStrike(climate, current);
            double cue = current.Time + delay;
            double from = Math.Max(start, cue);
            double to = Math.Min(end, Math.Min(cue + length, strike?.Time + delay ?? double.PositiveInfinity));
            if (to <= from) continue;
            using var weather = climate.evaluate(position, current.Time, double.NaN, owner.climate_overrides);
            double storm = weather.GetValueOrDefault("storm", 0).AsDouble();
            if (!(storm > .001)) continue;
            double gain = Math.Clamp(storm, .001, 1) * Math.Pow(10, climate.thunder_gain / 20);
            var segment = new ThunderSegment(owner.actor.id, path, cue, from, to, gain);
            if (_thunderSegments.Count > 0)
            {
                var previous = _thunderSegments[^1];
                if (previous.ActorId == segment.ActorId && previous.Path == segment.Path && previous.Cue == segment.Cue &&
                    Math.Abs(previous.End - segment.Start) < 1e-8 && Math.Abs(previous.Gain - segment.Gain) < 1e-6)
                {
                    _thunderSegments[^1] = previous with { End = segment.End };
                    continue;
                }
            }
            _thunderSegments.Add(segment);
        }
    }

    private int append_thunder_audio(List<string> args, List<string> filters, string directory, int audioCount)
    {
        int nextInput = audioCount + 1;
        foreach (var group in _thunderSegments.GroupBy(segment => segment.Path))
        {
            string source = audio_source(group.Key, directory, audioCount);
            if (source.Length == 0) continue;
            args.AddRange(new[] { "-i", source });
            var segments = group.ToArray();
            string input = "[" + nextInput++ + ":a]";
            if (segments.Length > 1)
                filters.Add(input + "asplit=" + segments.Length +
                    string.Concat(Enumerable.Range(audioCount, segments.Length).Select(index => $"[thunder{index}]")));
            foreach (var segment in segments)
            {
                string label = segments.Length == 1 ? input : $"[thunder{audioCount}]";
                long delaySamples = (long)Math.Round(segment.Start * 44100);
                filters.Add(label + "atrim=start=" + Number(segment.Start - segment.Cue) +
                    ":duration=" + Number(segment.End - segment.Start) + ",asetpts=PTS-STARTPTS," +
                    "aformat=sample_rates=44100:channel_layouts=stereo,volume=" + Number(segment.Gain) +
                    ",adelay=" + delaySamples + "S:all=1[a" + audioCount + "]");
                audioCount++;
            }
        }
        return audioCount;
    }
}
