using Godot;
using System;
using System.Collections.Generic;

// Bounded adapter over the existing liquid solver's world-space points.
// Optional conservative momentum exchange modifies only its velocity array.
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
    private readonly bool _reacts;
    private readonly float _maximumSpeed;
    private readonly List<(int Index, double Weight)> _neighbors = new();
    internal bool Changed { get; private set; }
    internal Vector3[] Velocities => _velocities;

    private ParticleFluidInfluence(Vector3[] positions, Vector3[] velocities, float[] masses,
        float radius, float density, float speed, Vector3 gravity, bool reacts, float maximumSpeed)
    {
        _positions = positions; _velocities = velocities; _masses = masses;
        _radius = radius; _radiusSquared = (double)radius * radius;
        _normalization = 315 / (64 * Math.PI * radius * _radiusSquared * density);
        _playbackSpeed = speed; _gravity = gravity;
        _reacts = reacts;
        _maximumSpeed = float.IsFinite(maximumSpeed) && maximumSpeed > 0 ? maximumSpeed : 100;
        for (int i = 0; i < positions.Length; i++)
        {
            if (!velocities[i].IsFinite() || !float.IsFinite(masses[i]) || masses[i] <= 0 ||
                !TryCell(positions[i], out var cell)) continue;
            if (!_cells.TryGetValue(cell, out var entries)) _cells[cell] = entries = new List<int>();
            entries.Add(i);
        }
    }

    internal static ParticleFluidInfluence? Create(Vector3[] positions, Vector3[] velocities, float[] masses,
        float spacing, float density, float speed, Vector3 gravity, bool reacts = false, float maximumSpeed = 100)
    {
        float radius = spacing * 2.05f;
        if (positions.Length == 0 || positions.Length > MaximumPoints ||
            velocities.Length != positions.Length || masses.Length != positions.Length ||
            !float.IsFinite(radius) || radius <= 0 || !float.IsFinite(density) || density <= 0 ||
            !float.IsFinite(speed) || speed <= 0 || !gravity.IsFinite()) return null;
        return new ParticleFluidInfluence(positions, velocities, masses, radius, density, speed, gravity, reacts, maximumSpeed);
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
    internal bool TrySample(Vector3 position, out float coverage, out Vector3 flow) =>
        Sample(position, out coverage, out flow, out _, false);

    private bool Sample(Vector3 position, out float coverage, out Vector3 flow, out double total, bool collect)
    {
        coverage = 0; flow = Vector3.Zero; total = 0;
        if (collect) _neighbors.Clear();
        if (!TryCell(position, out var cell)) return false;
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
                if (collect) _neighbors.Add((i, weight));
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
        float drag, float buoyancy, float particleMass = 0, bool feedback = false)
    {
        bool react = feedback && _reacts && float.IsFinite(particleMass) && particleMass > 0;
        if (!velocity.IsFinite() || !float.IsFinite(delta) || delta <= 0 ||
            !float.IsFinite(particleSpeed) || particleSpeed <= 0 ||
            !float.IsFinite(drag) || drag < 0 || !float.IsFinite(buoyancy) || buoyancy < 0 ||
            !Sample(position, out float coverage, out Vector3 flow, out double total, react)) return velocity;
        float ratio = _playbackSpeed / particleSpeed;
        if (!float.IsFinite(ratio) || ratio <= 0) return velocity;
        Vector3 next = velocity - _gravity * (ratio * ratio * buoyancy * coverage * delta);
        next = next.Lerp(flow * ratio, 1 - MathF.Exp(-drag * coverage * delta));
        if (!next.IsFinite()) return velocity;
        if (!react) return next;
        // Exchange scene-time momentum, not unequal local clip velocities.
        // Apply one common limit to both participants so clamping cannot
        // destroy momentum. Other forces in the native solver remain separate.
        Vector3 impulse = (next - velocity) * (particleMass * particleSpeed);
        if (!impulse.IsFinite() || impulse.IsZeroApprox()) return velocity;
        Vector3 Reaction(int index, double weight) =>
            -impulse * (float)(weight / total / (_masses[index] * (double)_playbackSpeed));
        float scale = 1;
        foreach (var (index, weight) in _neighbors)
            scale = Math.Min(scale, FluidSurfaceCoupling.ReactionScale(_velocities[index], Reaction(index, weight), _maximumSpeed));
        if (scale <= 0 || !float.IsFinite(scale)) return velocity;
        foreach (var (index, weight) in _neighbors)
            _velocities[index] += Reaction(index, weight) * scale;
        Changed = true;
        return velocity.Lerp(next, scale);
    }
}
