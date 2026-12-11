using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

[GlobalClass]
public partial class EnvironmentSurfaceBake : Resource
{
    // One bake contains at most 128 * 241 Vector3 samples (about 370 KiB),
    // plus fixed-size sample addresses. The authored climate remains editable.
    internal const int MaximumPositions = 128;
    internal const int MaximumFrames = 241;
    internal readonly record struct SampleKey(Vector3 Position, Vector3 ShelterPosition, int Exposure);

    // Keep the legacy default so older serialized resources without a version
    // are rejected instead of silently replaying outdated accumulation.
    [Export] public int version { get; set; } = 1;
    private const int CurrentVersion = 5;
    [Export] public long climate_signature { get; set; }
    [Export] public long scene_signature { get; set; }
    [Export] public Vector3[] positions { get; set; } = Array.Empty<Vector3>();
    [Export] public Vector3[] shelter_positions { get; set; } = Array.Empty<Vector3>();
    [Export] public int[] exposures { get; set; } = Array.Empty<int>();
    [Export] public int[] clocks { get; set; } = Array.Empty<int>();
    [Export] public Vector3[] samples { get; set; } = Array.Empty<Vector3>();
    private Dictionary<SampleKey, int>? _lookup;

    internal bool Valid(long signature, long sceneSignature = 0)
    {
        int count = positions.Length;
        return version == CurrentVersion && climate_signature == signature && scene_signature == sceneSignature && count is > 0 and <= MaximumPositions &&
            shelter_positions.Length == count && exposures.Length == count &&
            clocks.Length is > 0 and <= MaximumFrames && samples.Length == count * clocks.Length;
    }

    internal bool TrySample(long signature, int clock, SampleKey key, out Vector3 value, long sceneSignature = 0)
    {
        value = Vector3.Zero;
        if (!Valid(signature, sceneSignature)) return false;
        if (_lookup == null)
        {
            _lookup = new Dictionary<SampleKey, int>();
            for (int i = 0; i < positions.Length; i++)
            {
                if (!positions[i].IsFinite() || !shelter_positions[i].IsFinite() || exposures[i] is < 0 or > 100) continue;
                _lookup.TryAdd(new SampleKey(positions[i], shelter_positions[i], exposures[i]), i);
            }
        }
        if (!_lookup.TryGetValue(key, out int index)) return false;
        int frame = Array.BinarySearch(clocks, clock);
        // Off-grid timestamps and unknown locations use the exact live solver,
        // not interpolated values that could smear an abrupt weather transition.
        if (frame < 0) return false;
        value = samples[frame * positions.Length + index];
        return value.IsFinite() && value.X is >= 0 and <= 1 && value.Y is >= 0 and <= 1 && value.Z is >= 0 and <= 1;
    }

    internal static EnvironmentSurfaceBake Create(long signature, IReadOnlyList<SampleKey> keys, int[] frames, long sceneSignature = 0)
    {
        if (keys.Count is < 1 or > MaximumPositions || frames.Length is < 1 or > MaximumFrames ||
            frames[0] < 0 || frames.Zip(frames.Skip(1)).Any(pair => pair.First >= pair.Second))
            throw new ArgumentException("Surface bake exceeds its position/frame budget or has invalid sample times.");
        return new EnvironmentSurfaceBake
        {
            version = CurrentVersion,
            climate_signature = signature,
            scene_signature = sceneSignature,
            positions = keys.Select(key => key.Position).ToArray(),
            shelter_positions = keys.Select(key => key.ShelterPosition).ToArray(),
            exposures = keys.Select(key => key.Exposure).ToArray(),
            clocks = frames,
            samples = new Vector3[keys.Count * frames.Length]
        };
    }

    internal static int[] Frames(double duration, int requestedStep)
    {
        int last = (int)Math.Floor(Math.Clamp(double.IsFinite(duration) ? duration : 0, 0, 100000) * 24);
        int step = Math.Max(Math.Max(1, requestedStep), (int)Math.Ceiling(last / (double)(MaximumFrames - 1)));
        var clocks = new List<int>(MaximumFrames);
        for (int clock = 0; clock < last; clock += step) clocks.Add(clock);
        clocks.Add(last);
        return clocks.ToArray();
    }

    internal static int[] ClipFrames(ActorClip clip, int requestedStep)
    {
        if (!double.IsFinite(clip.start_time) || !double.IsFinite(clip.duration) ||
            clip.start_time < 0 || clip.duration <= 0 || clip.start_time + clip.duration > 100000)
            return Array.Empty<int>();
        int first = (int)Math.Ceiling(clip.start_time * 24);
        int last = (int)Math.Ceiling((clip.start_time + clip.duration) * 24) - 1;
        if (last < first) return Array.Empty<int>();
        int step = Math.Max(Math.Max(1, requestedStep), (int)Math.Ceiling((last - first) / (double)(MaximumFrames - 1)));
        var clocks = new List<int>(MaximumFrames);
        for (int clock = first; clock < last; clock += step) clocks.Add(clock);
        clocks.Add(last);
        return clocks.ToArray();
    }

    internal long EstimatedBytes => 12L * (positions.Length + shelter_positions.Length + samples.Length) +
        4L * (exposures.Length + clocks.Length);
}
