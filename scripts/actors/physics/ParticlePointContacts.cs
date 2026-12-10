using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

// A bounded swept-sphere adapter to existing solver points. Positions are
// sampled from the previous fixed step; velocities can receive reactions.
// No cloth, rope or powder particles are created or integrated here.
internal sealed class ParticlePointContacts
{
    internal const int MaximumPoints = 4096;
    internal const int ScenePointBudget = 8192;
    internal readonly record struct Hit(int Index, float Fraction, Vector3 Position, Vector3 Normal);
    private readonly Vector3[] _points, _velocities;
    private readonly float[] _radii, _masses, _compaction;
    private readonly byte[] _phase;
    private readonly HashSet<int> _pinned;
    private readonly List<int> _order = new();
    private readonly HashSet<int> _changed = new(), _released = new();
    private readonly float _speed, _maximumSpeed, _maxRadius, _resistance, _adhesion;
    private readonly bool _live, _displacement, _powder;
    internal readonly int Layer;
    internal int Count => _points.Length;
    internal bool Changed => _changed.Count > 0;

    private ParticlePointContacts(Vector3[] points, Vector3[] velocities, float[] radii, float[] masses,
        float speed, float maximumSpeed, int layer, bool live, HashSet<int>? pinned, byte[]? phase,
        float[]? compaction, bool displacement, float resistance, float adhesion)
    {
        _points = points; _velocities = velocities; _radii = radii; _masses = masses;
        _speed = speed; _maximumSpeed = maximumSpeed; Layer = layer; _live = live;
        _pinned = pinned ?? new HashSet<int>(); _powder = phase != null;
        _phase = phase ?? Array.Empty<byte>(); _compaction = compaction ?? Array.Empty<float>();
        _displacement = displacement; _resistance = resistance; _adhesion = adhesion;
        float max = 0;
        for (int i = 0; i < points.Length; i++)
        {
            if (!points[i].IsFinite() || !velocities[i].IsFinite() ||
                !float.IsFinite(radii[i]) || radii[i] <= 0 || !float.IsFinite(masses[i]) || masses[i] <= 0) continue;
            _order.Add(i); max = Math.Max(max, radii[i]);
        }
        _maxRadius = max;
        _order.Sort((a, b) => { int c = _points[a].X.CompareTo(_points[b].X); return c != 0 ? c : a.CompareTo(b); });
    }

    internal static ParticlePointContacts? Create(Vector3[] points, Vector3[] velocities, float[] radii,
        float[] masses, float speed, float maximumSpeed, int layer, bool live, HashSet<int>? pinned = null,
        byte[]? phase = null, float[]? compaction = null, bool displacement = false,
        float resistance = .2f, float adhesion = 0)
    {
        int n = points.Length;
        if (n == 0 || n > MaximumPoints || velocities.Length != n || radii.Length != n || masses.Length != n ||
            phase != null && (phase.Length != n || compaction == null || compaction.Length != n) ||
            !float.IsFinite(speed) || speed <= 0 || !float.IsFinite(maximumSpeed) || maximumSpeed <= 0 ||
            !float.IsFinite(resistance) || resistance < 0 || !float.IsFinite(adhesion) || adhesion < 0) return null;
        return new ParticlePointContacts(points, velocities, radii, masses, speed, maximumSpeed, layer, live,
            pinned, phase, compaction, displacement, resistance, adhesion);
    }

    internal bool Sweep(Vector3 from, Vector3 to, float radius, out Hit hit)
    {
        hit = default;
        if (!from.IsFinite() || !to.IsFinite() || !float.IsFinite(radius) || radius <= 0 || _order.Count == 0) return false;
        Vector3 span = to - from;
        float padding = radius + _maxRadius;
        double min = Math.Min(from.X, to.X) - (double)padding, max = Math.Max(from.X, to.X) + (double)padding;
        int low = 0, high = _order.Count;
        while (low < high)
        {
            int mid = low + (high - low) / 2;
            if (_points[_order[mid]].X < min) low = mid + 1; else high = mid;
        }
        double length2 = span.LengthSquared();
        if (!double.IsFinite(length2)) return false;
        float nearest = 2;
        int best = -1;
        for (int slot = low; slot < _order.Count; slot++)
        {
            int index = _order[slot];
            Vector3 center = _points[index];
            if (center.X > max) break;
            float extent = radius + _radii[index];
            if (center.Y < Math.Min(from.Y, to.Y) - extent || center.Y > Math.Max(from.Y, to.Y) + extent ||
                center.Z < Math.Min(from.Z, to.Z) - extent || center.Z > Math.Max(from.Z, to.Z) + extent) continue;
            Vector3 relative = from - center;
            double c = relative.LengthSquared() - (double)extent * extent;
            double projection = relative.Dot(span);
            double fraction;
            if (c <= 0) fraction = 0;
            else
            {
                if (length2 <= 1e-16 || projection >= 0) continue;
                double discriminant = projection * projection - length2 * c;
                if (discriminant < 0 || !double.IsFinite(discriminant)) continue;
                fraction = c / (-projection + Math.Sqrt(discriminant));
            }
            if (!double.IsFinite(fraction) || fraction < 0 || fraction > 1 || fraction > nearest ||
                fraction == nearest && best >= 0 && index >= best) continue;
            Vector3 position = from + span * (float)fraction;
            Vector3 normal = (position - center).Normalized();
            if (normal.IsZeroApprox()) normal = span.IsZeroApprox() ? Vector3.Up : -span.Normalized();
            Vector3 separated = center + normal * (extent + .0001f);
            if (!separated.IsFinite() || !normal.IsFinite()) continue;
            nearest = (float)fraction; best = index; hit = new(index, nearest, separated, normal);
        }
        return best >= 0;
    }

    internal Vector3 Resolve(Hit hit, Vector3 velocity, float mass, float speed,
        float bounce, float friction, bool feedback, float sceneStep)
    {
        int index = hit.Index;
        if ((uint)index >= (uint)_points.Length || !velocity.IsFinite() || !hit.Normal.IsFinite() ||
            !float.IsFinite(mass) || mass <= 0 || !float.IsFinite(speed) || speed <= 0 ||
            !float.IsFinite(bounce) || !float.IsFinite(friction)) return velocity;
        Vector3 relative = velocity * speed - _velocities[index] * _speed;
        float closing = -relative.Dot(hit.Normal);
        if (!float.IsFinite(closing) || closing <= 0) return velocity;
        bool mobile = feedback && _live && !_pinned.Contains(index);
        bool attached = _powder && _phase[index] == 1;
        if (mobile && attached)
        {
            double equivalent = closing / _speed * mass / ((double)mass + _masses[index]);
            double resistance = _resistance * (1 + Math.Max(0, _compaction[index])) +
                _adhesion * Math.Max(0, sceneStep) * _speed / _masses[index];
            mobile = _displacement && double.IsFinite(resistance) && equivalent > resistance;
        }
        float inverse = 1 / mass + (mobile ? 1 / _masses[index] : 0);
        if (!float.IsFinite(inverse) || inverse <= 0) return velocity;
        float magnitude = (1 + Math.Clamp(bounce, 0, 1)) * closing / inverse;
        Vector3 impulse = hit.Normal * magnitude;
        Vector3 tangent = relative + hit.Normal * closing;
        if (!tangent.IsZeroApprox())
            impulse -= tangent.Normalized() * Math.Min(tangent.Length() / inverse, magnitude * Math.Max(0, friction));
        if (!impulse.IsFinite()) return velocity;
        float scale = 1;
        Vector3 reaction = Vector3.Zero;
        if (mobile)
        {
            reaction = -impulse / _masses[index] / _speed;
            scale = FluidSurfaceCoupling.ReactionScale(_velocities[index], reaction, _maximumSpeed);
        }
        Vector3 next = velocity + impulse * (scale / mass / speed);
        Vector3 target = _velocities[index] + reaction * scale;
        if (!next.IsFinite() || !target.IsFinite()) return velocity;
        if (mobile && scale > 0)
        {
            _velocities[index] = target;
            _changed.Add(index);
            if (attached) { _phase[index] = 0; _released.Add(index); }
        }
        return next;
    }

    internal void Commit(Settings state)
    {
        if (!Changed) return;
        if (_powder) PowderTransportOperations.ApplyVfxImpulses(state, _velocities, _changed, _released);
        else state["velocities"] = _velocities;
    }
}
