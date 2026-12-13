using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

// The fog solver owns the density, momentum, obstacle grid and baking state.
// Particle sources supply only bounded, transient mass packets.
internal static class ParticleFogInjection
{
    internal readonly record struct Sample(Vector3 Position, Vector3 Velocity, double Mass, float Temperature = 0);
    internal static void Inject(Settings state, IReadOnlyList<Sample> particles, float velocityScale)
    {
        if (particles.Count == 0 || !float.IsFinite(velocityScale) || velocityScale < 0) return;
        int n = state.GetValueOrDefault("fog_n", 0).AsInt32();
        var pose = state.GetValueOrDefault("fog_pose", Transform3D.Identity).AsTransform3D();
        var size = state.GetValueOrDefault("fog_size", Vector3.Zero).AsVector3();
        if (n is < 4 or > 32 || !pose.IsFinite() || Math.Abs(pose.Basis.Determinant()) < 1e-8 ||
            !size.IsFinite() || size.X <= 0 || size.Y <= 0 || size.Z <= 0) return;
        var inverse = pose.AffineInverse();
        var basis = pose.Basis.Orthonormalized().Inverse();
        var injection = new FogTransportOperations.InjectionBuffer(state);
        var cells = new List<int>(8);
        var weights = new List<float>(8);
        for (int i = 0; i < Math.Min(particles.Count, ParticleHistoricalSimulation.SceneCapacity); i++)
        {
            var sample = particles[i];
            if (!sample.Position.IsFinite() || !sample.Velocity.IsFinite() || !double.IsFinite(sample.Mass) || sample.Mass <= 0) continue;
            Vector3 uv = (inverse * sample.Position) / size + Vector3.One * .5f;
            if (!uv.IsFinite() || uv.X < 0 || uv.Y < 0 || uv.Z < 0 || uv.X > 1 || uv.Y > 1 || uv.Z > 1) continue;
            Vector3 cell = uv * n - Vector3.One * .5f, floor = cell.Floor(), fraction = cell - floor;
            int x0 = (int)floor.X, y0 = (int)floor.Y, z0 = (int)floor.Z;
            cells.Clear(); weights.Clear();
            for (int z = 0; z < 2; z++)
            for (int y = 0; y < 2; y++)
            for (int x = 0; x < 2; x++)
            {
                int cx = x0 + x, cy = y0 + y, cz = z0 + z;
                if (cx < 0 || cy < 0 || cz < 0 || cx >= n || cy >= n || cz >= n) continue;
                cells.Add(cx + n * (cy + n * cz));
                weights.Add((x == 0 ? 1 - fraction.X : fraction.X) *
                    (y == 0 ? 1 - fraction.Y : fraction.Y) * (z == 0 ? 1 - fraction.Z : fraction.Z));
            }
            injection.Add(cells, weights, sample.Mass, basis * sample.Velocity * velocityScale, temperature: sample.Temperature);
        }
        injection.Commit();
    }
}
