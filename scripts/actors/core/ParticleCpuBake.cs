using Godot;
using System;
using System.IO;

[GlobalClass]
public partial class ParticleCpuBake : Resource
{
    internal const string Field = "cpu_motion_bake";
    internal const string BakingMarker = "kiwi_cpu_vfx_baking";
    internal const int MaximumBytes = 8 * 1024 * 1024;
    internal const int MaximumDuration = 30;
    internal const int SampleRate = 30;
    [Export] public int version { get; set; } = 1;
    [Export] public string dependency { get; set; } = "";
    [Export] public double from { get; set; }
    [Export] public double to { get; set; }
    [Export] public bool world_space { get; set; }
    [Export] public byte[] payload { get; set; } = Array.Empty<byte>();
    [Export] public int[] offsets { get; set; } = Array.Empty<int>();
    internal int FrameCount => Math.Max(0, offsets.Length - 1);

    internal bool Contains(double time) => version == 1 && double.IsFinite(from) && double.IsFinite(to) &&
        to > from && to - from <= MaximumDuration + 1e-8 && double.IsFinite(time) &&
        time >= from && time <= to && dependency.Length > 0 && FrameCount == (int)Math.Ceiling((to - from) * SampleRate) + 1 &&
        FrameCount <= MaximumDuration * SampleRate + 1 && payload.Length <= MaximumBytes &&
        offsets[0] == 0 && offsets[^1] == payload.Length;

    // Check the entire layout at import/attachment, not at every playback
    // sample. Individual frame reads still guard the selected offsets.
    internal bool ValidLayout()
    {
        if (!Contains(from)) return false;
        for (int i = 1; i < offsets.Length; i++)
            if (offsets[i] < 0 || offsets[i] > payload.Length || offsets[i] - offsets[i - 1] < sizeof(int))
                return false;
        return true;
    }

    internal bool TryApply(ParticleCpuMotion motion, double time)
    {
        if (!Contains(time)) return false;
        int index = time >= to ? FrameCount - 1 : Math.Clamp((int)Math.Floor((time - from) * SampleRate + 1e-8), 0, FrameCount - 2);
        int begin = offsets[index], end = offsets[index + 1];
        if (begin < 0 || begin > payload.Length || end < begin || end > payload.Length ||
            end - begin < sizeof(int)) return false;
        using var stream = new MemoryStream(payload, begin, end - begin, false);
        using var reader = new BinaryReader(stream);
        return motion.ReadFrame(reader, stream.Length);
    }
}
