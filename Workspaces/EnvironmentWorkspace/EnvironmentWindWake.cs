using Godot;
using System;

internal struct EnvironmentWindWake(Vector3 wind)
{
    private readonly Vector2 _direction = new Vector2(wind.X, wind.Z).Normalized();
    private float _blockage;
    private float _deflection;

    internal void Consider(Vector3 offset, Vector3 half, float strength, float length)
    {
        if (!_direction.IsFinite() || _direction.IsZeroApprox() || !offset.IsFinite() || !half.IsFinite() ||
            half[(int)half.MinAxisIndex()] <= .001f || !float.IsFinite(length) || length <= 0 ||
            !float.IsFinite(strength) || strength <= 0) return;

        length = Math.Clamp(length, .1f, 1000);
        var sideways = new Vector2(-_direction.Y, _direction.X);
        var flat = new Vector2(offset.X, offset.Z);
        var footprint = new Vector2(half.X, half.Z);
        float along = flat.Dot(_direction), across = flat.Dot(sideways);
        float front = footprint.Dot(_direction.Abs()), width = footprint.Dot(sideways.Abs());
        float fringe = Math.Min(1, width * .3f);
        if (along < -front - fringe || along >= front + length) return;

        float downstream = Math.Max(0, along - front);
        float leeWidth = width + downstream * .16f;
        if (Math.Abs(across) >= leeWidth) return;

        float vertical = 1 - Mathf.SmoothStep(half.Y * .8f, half.Y + fringe, Math.Abs(offset.Y));
        float edge = 1 - Mathf.SmoothStep(leeWidth * .55f, leeWidth, Math.Abs(across));
        float wake = 1 - Mathf.SmoothStep(0, length, downstream);
        float approach = Mathf.SmoothStep(-front - fringe, -front + fringe, along);
        float weight = Math.Clamp(strength, 0, 1) * vertical * edge * wake * approach;
        if (weight <= _blockage) return;

        _blockage = weight;
        _deflection = Math.Clamp(across / leeWidth, -1, 1) * weight * .42f;
    }

    internal readonly Vector3 Shape(Vector3 wind)
    {
        if (_blockage <= 0 || !wind.IsFinite()) return wind;
        var flat = new Vector2(wind.X, wind.Z);
        var sideways = new Vector2(-_direction.Y, _direction.X);
        var shaped = flat * (1 - _blockage * .92f) + sideways * (flat.Dot(_direction) * _deflection);
        return new Vector3(shaped.X, wind.Y, shaped.Y);
    }
}
