using Godot;
using System;

[GlobalClass]
public partial class KiwiSpriteSheet : Resource
{
    public enum Playback { Once, Loop, PingPong }

    [Export] public Texture2D? Atlas { get; set; }
    [Export] public Vector2I FrameSize { get; set; }
    [Export] public Vector2I Grid { get; set; }
    [Export] public int FrameCount { get; set; }
    [Export] public int Padding { get; set; }
    [Export] public double FramesPerSecond { get; set; } = 24;
    [Export] public double SourceStart { get; set; }
    [Export] public Rect2I SourceRegion { get; set; }
    [Export] public Vector2 Pivot { get; set; } = Vector2.One / 2;
    [Export] public Playback PlaybackMode { get; set; } = Playback.Loop;
    [Export] public bool ColumnMajor { get; set; }

    public Rect2I Region(int index)
    {
        if (index < 0 || index >= FrameCount || Grid.X < 1 || Grid.Y < 1) return default;
        int column = ColumnMajor ? index / Grid.Y : index % Grid.X;
        int row = ColumnMajor ? index % Grid.Y : index / Grid.X;
        if (column >= Grid.X || row >= Grid.Y) return default;
        return new Rect2I(new Vector2I(column, row) * (FrameSize + Vector2I.One * Padding) + Vector2I.One * Padding, FrameSize);
    }

    public int FrameAt(double seconds)
    {
        if (FrameCount <= 1 || !double.IsFinite(FramesPerSecond) || FramesPerSecond <= 0 || !double.IsFinite(seconds)) return 0;
        double tick = Math.Floor(Math.Max(0, seconds) * FramesPerSecond + 1e-8);
        if (!double.IsFinite(tick)) return 0;
        if (PlaybackMode == Playback.Once) return (int)Math.Min(tick, FrameCount - 1);
        if (PlaybackMode == Playback.Loop) return (int)(tick % FrameCount);
        long cycle = 2L * (FrameCount - 1);
        long phase = (long)(tick % cycle);
        return (int)Math.Min(phase, cycle - phase);
    }

    internal bool IsUsable
    {
        get
        {
            if (Atlas == null || FrameCount < 1 || Grid.X is < 1 or > 512 || Grid.Y is < 1 or > 512 ||
                FrameCount > Grid.X * Grid.Y || FrameSize.X is < 1 or > 8192 || FrameSize.Y is < 1 or > 8192 ||
                Padding is < 0 or > 256 || !Pivot.IsFinite() || !double.IsFinite(FramesPerSecond) || FramesPerSecond is < 1 or > 240)
                return false;
            var extent = Grid * (FrameSize + Vector2I.One * Padding) + Vector2I.One * Padding;
            return extent.X <= Atlas.GetWidth() && extent.Y <= Atlas.GetHeight();
        }
    }

    private const string ParticleVertex = """
        uniform vec2 frame_size;
        uniform vec2 atlas_size;
        uniform vec2 grid;
        uniform vec2 pivot;
        uniform float padding;
        uniform float frame_count;
        uniform int playback;
        uniform bool column_major;

        void vertex() {
            float frame = floor(max(0.0, INSTANCE_CUSTOM.z) + 0.00001);
            if (playback == 1) {
                frame = mod(frame, frame_count);
            } else if (playback == 2 && frame_count > 1.0) {
                float cycle = 2.0 * (frame_count - 1.0);
                float phase = mod(frame, cycle);
                frame = min(phase, cycle - phase);
            } else {
                frame = min(frame, frame_count - 1.0);
            }
            vec2 tile = column_major
                ? vec2(floor(frame / grid.y), mod(frame, grid.y))
                : vec2(mod(frame, grid.x), floor(frame / grid.x));
            vec2 origin = vec2(padding) + tile * (frame_size + vec2(padding));
            VERTEX = VERTEX * frame_size / atlas_size + (vec2(0.5) - pivot) * frame_size;
            UV = (origin + vec2(0.5) + UV * (frame_size - vec2(1.0))) / atlas_size;
        }
        """;

    internal ShaderMaterial ParticleMaterial(bool additive)
    {
        var material = new ShaderMaterial
        {
            Shader = new Shader { Code = "shader_type canvas_item;\nrender_mode " + (additive ? "blend_add" : "blend_mix") + ";\n" + ParticleVertex }
        };
        material.SetShaderParameter("frame_size", (Vector2)FrameSize);
        material.SetShaderParameter("atlas_size", Atlas!.GetSize());
        material.SetShaderParameter("grid", (Vector2)Grid);
        material.SetShaderParameter("pivot", Pivot);
        material.SetShaderParameter("padding", (float)Padding);
        material.SetShaderParameter("frame_count", (float)FrameCount);
        material.SetShaderParameter("playback", (int)PlaybackMode);
        material.SetShaderParameter("column_major", ColumnMajor);
        return material;
    }
}
