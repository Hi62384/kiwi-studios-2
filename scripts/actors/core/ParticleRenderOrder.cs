using Godot;
using System;
using Settings = Godot.Collections.Dictionary;

// Render order is independent from particle identities, seeds and caches.
// Zero retains the backend's previous defaults. The explicit depth mode
// is local to each emitter/batch, not global order-independent transparency.
internal static class ParticleRenderOrder
{
    internal const string SortField = "particle_sort", PriorityField = "particle_render_priority",
        PrepassField = "particle_alpha_prepass";
    internal const int Index = 1, Lifetime = 2, ReverseLifetime = 3, ViewDepth = 4;

    internal static int Mode(Settings row, bool canvas) =>
        Math.Clamp(row.GetValueOrDefault(SortField, 0).AsInt32(), 0, canvas ? ReverseLifetime : ViewDepth);

    internal static int NativeMode(int mode, bool canvas) => mode switch
    {
        Index => 0, Lifetime => 1, ReverseLifetime => 2, ViewDepth when !canvas => 3,
        _ => canvas ? 1 : 0
    };

    internal static int Priority(Settings row, int baseline = 0) =>
        (int)Math.Clamp((long)baseline + Math.Clamp(row.GetValueOrDefault(PriorityField, 0).AsInt64(), -128, 127), -128, 127);

    // Avoid sampling our own newly written depth in a soft-particle shader,
    // and never occlude other additive light contributions with a prepass.
    internal static bool Prepass(Settings row, bool canvas) => !canvas &&
        row.GetValueOrDefault(PrepassField, false).AsBool() &&
        ParticleBlend.Resolve(row) == ParticleBlend.Mode.Alpha && ParticleBlend.Coverage(row) == 0 &&
        ParticleEmitterStack.Number(row, "depth_fade", 0, 0, 1000) == 0;

    internal static BaseMaterial3D.TransparencyEnum Transparency(bool prepass) =>
        prepass ? BaseMaterial3D.TransparencyEnum.AlphaDepthPrePass : BaseMaterial3D.TransparencyEnum.Alpha;

    internal static void ApplyNative(Node node, Settings row)
    {
        bool canvas = node is GpuParticles2D;
        node.Set("draw_order", NativeMode(Mode(row, canvas), canvas));
        if (node is GpuParticles2D item) item.ZIndex = Priority(row);
    }

    // Transform the view forward axis into simulation coordinates using the
    // transpose, not the inverse: correct under nonuniform/mirrored scaling.
    // Translation adds a common constant and cannot affect sorting.
    internal static Vector3 DepthAxis(Transform3D simulationToWorld, Vector3 viewForward)
    {
        var axis = simulationToWorld.Basis.Transposed() * viewForward;
        return axis.IsFinite() ? axis : Vector3.Zero;
    }

    internal readonly record struct Key(double Value, int Tie) : IComparable<Key>
    {
        public int CompareTo(Key other)
        {
            int compare = Value.CompareTo(other.Value);
            return compare == 0 ? Tie.CompareTo(other.Tie) : compare;
        }
    }

    internal static Key SortKey(int mode, Vector3 position, Vector3 axis, float remainingLife, int tie)
    {
        double value = mode switch
        {
            Lifetime => remainingLife, ReverseLifetime => -remainingLife,
            ViewDepth => -(double)position.Dot(axis), _ => tie
        };
        return new(double.IsFinite(value) ? value : 0, tie);
    }
}
