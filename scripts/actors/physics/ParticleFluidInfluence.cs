using Godot;
using System;
using System.Collections.Generic;

// Bounded read-only adapter over the existing liquid solver's world-space
// points. No second fluid simulation or duplicate mass is introduced.
internal sealed class ParticleFluidInfluence
{
    private const int MaximumPoints = 4096;
    private readonly Vector3[] _positions, _velocities;
    private readonly float[] _masses;
    private readonly Dictionary<Vector3I, List<int>> _cells = new();
    private readonly float _radius;
    private readonly double _radiusSquared, _normalization;
    private readonly float _playbackSpeed;
    private readonly Vector3 _gravity;

    private ParticleFluidInfluence(Vector3[] positions, Vector3[] velocities, float[] masses,
        float radius, float density, float speed, Vector3 gravity)
    {
        _positions = positions; _velocities = velocities; _masses = masses;
        _radius = radius; _radiusSquared = (double)radius * radius;
        _normalization = 315 / (64 * Math.PI * radius * _radiusSquared * density);
        _playbackSpeed = speed; _gravity = gravity;
        for (int i = 0; i < positions.Length; i++)
        {
            if (!velocities[i].IsFinite() || !float.IsFinite(masses[i]) || masses[i] <= 0 ||
                !TryCell(positions[i], out var cell)) continue;
            if (!_cells.TryGetValue(cell, out var entries)) _cells[cell] = entries = new List<int>();
            entries.Add(i);
        }
    }

    internal static ParticleFluidInfluence? Create(Vector3[] positions, Vector3[] velocities, float[] masses,
        float spacing, float density, float speed, Vector3 gravity)
    {
        float radius = spacing * 2.05f;
        if (positions.Length == 0 || positions.Length > MaximumPoints ||
            velocities.Length != positions.Length || masses.Length != positions.Length ||
            !float.IsFinite(radius) || radius <= 0 || !float.IsFinite(density) || density <= 0 ||
            !float.IsFinite(speed) || speed <= 0 || !gravity.IsFinite()) return null;
        return new ParticleFluidInfluence(positions, velocities, masses, radius, density, speed, gravity);
    }

    private bool TryCell(Vector3 point, out Vector3I cell)
    {
        cell = default;
        if (!point.IsFinite()) return false;
        double x = Math.Floor((double)point.X / _radius), y = Math.Floor((double)point.Y / _radius),
            z = Math.Floor((double)point.Z / _radius);
        if (x <= int.MinValue || x >= int.MaxValue || y <= int.MinValue || y >= int.MaxValue ||
            z <= int.MinValue || z >= int.MaxValue) return false;
        cell = new Vector3I((int)x, (int)y, (int)z);
        return true;
    }

    // SPH poly6 density coverage and mass-weighted velocity. The same kernel
    // support radius as Kiwi's fluid/rigid and fluid/powder coupling is used.
    internal bool TrySample(Vector3 position, out float coverage, out Vector3 flow)
    {
        coverage = 0; flow = Vector3.Zero;
        if (!TryCell(position, out var cell)) return false;
        double total = 0;
        for (int z = -1; z <= 1; z++)
        for (int y = -1; y <= 1; y++)
        for (int x = -1; x <= 1; x++)
        {
            if (!_cells.TryGetValue(cell + new Vector3I(x, y, z), out var entries)) continue;
            foreach (int i in entries)
            {
                double distance = position.DistanceSquaredTo(_positions[i]);
                if (!double.IsFinite(distance) || distance >= _radiusSquared) continue;
                double kernel = 1 - distance / _radiusSquared;
                double weight = kernel * kernel * kernel * _masses[i] * _normalization;
                if (!double.IsFinite(weight) || weight <= 0) continue;
                double next = total + weight;
                if (!double.IsFinite(next)) continue;
                flow = flow.Lerp(_velocities[i], (float)(weight / next));
                total = next;
            }
        }
        if (total <= 1e-6 || !flow.IsFinite()) return false;
        coverage = (float)Math.Min(1, total);
        return true;
    }

    // Local liquid velocities and gravity are converted through scene time
    // into the receiving clip. Buoyancy is an authored effective displaced-
    // fluid/mass ratio, weighted by the sampled fraction of rest density.
    internal Vector3 Advance(Vector3 position, Vector3 velocity, float delta, float particleSpeed,
        float drag, float buoyancy)
    {
        if (!velocity.IsFinite() || !float.IsFinite(delta) || delta <= 0 ||
            !float.IsFinite(particleSpeed) || particleSpeed <= 0 ||
            !float.IsFinite(drag) || drag < 0 || !float.IsFinite(buoyancy) || buoyancy < 0 ||
            !TrySample(position, out float coverage, out Vector3 flow)) return velocity;
        float ratio = _playbackSpeed / particleSpeed;
        if (!float.IsFinite(ratio) || ratio <= 0) return velocity;
        Vector3 next = velocity - _gravity * (ratio * ratio * buoyancy * coverage * delta);
        next = next.Lerp(flow * ratio, 1 - MathF.Exp(-drag * coverage * delta));
        return next.IsFinite() ? next : velocity;
    }
}
