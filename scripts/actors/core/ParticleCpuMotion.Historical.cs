using Godot;
using System;
using System.IO;

internal sealed partial class ParticleCpuMotion
{
    internal delegate bool HistoricalSweep(Vector3 from, Vector3 to, float radius, Vector3 velocity, out HistoricalContact hit);
    internal readonly record struct HistoricalContact(Vector3 Position, Vector3 Normal, Vector3 Velocity);
    internal delegate Vector3 HistoricalMedium(Vector3 position, Vector3 velocity, float delta);
    internal readonly record struct HistoricalTrace(long Identity, double Birth, float Age0, float Age1,
        Vector3 From, Vector3 To, Vector3 Velocity, bool Born, bool Died, bool Contact);

    internal byte[] SaveMotion()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        WriteFrame(writer);
        return stream.ToArray();
    }

    internal bool LoadMotion(byte[] bytes)
    {
        if (bytes.Length < 4 || bytes.Length > 128 * 1024) { Reset(); return false; }
        using var stream = new MemoryStream(bytes, false);
        using var reader = new BinaryReader(stream);
        return ReadFrame(reader, stream.Length);
    }

    internal void TickHistorical(float delta, HistoricalSweep? sweep, bool selfCollision, HistoricalMedium? medium = null,
        Action<HistoricalTrace>? observe = null)
    {
        if (!float.IsFinite(delta) || delta <= 0) return;
        int steps = Math.Clamp((int)Math.Ceiling(delta * FixedRate - 1e-6f), 1, 16);
        float dt = delta / steps;
        for (int step = 0; step < steps; step++)
        {
            foreach (var particle in Particles)
                if (particle.Generation != long.MinValue) AdvanceHistorical(particle, dt, sweep, medium, observe);
            if (selfCollision) ResolveParticlePairs();
        }
    }

    internal bool BirthHistorical(long identity, double birth, Vector3 offset, Vector3 direction,
        Transform3D pose, Vector3? heading, float speedScale, float remaining, HistoricalSweep? sweep, HistoricalMedium? medium = null,
        Action<HistoricalTrace>? observe = null, Vector3 inheritedVelocity = default)
    {
        if (!pose.IsFinite() || Math.Abs(pose.Basis.Determinant()) < 1e-8 || identity < 0) return false;
        for (int index = 0; index < Particles.Length; index++)
        {
            var p = Particles[index];
            if (p.Generation != long.MinValue) continue;
            Begin(p, index, identity, birth, offset, direction, _ => pose, heading, speedScale);
            p.Velocity += inheritedVelocity;
            if (!p.Position.IsFinite() || !p.Velocity.IsFinite()) { Clear(p); return false; }
            p.Visible = true;
            observe?.Invoke(new(p.Generation, p.Birth, 0, 0, p.Position, p.Position, p.Velocity, true, false, false));
            if (remaining > 0) AdvanceHistorical(p, remaining, sweep, medium, observe);
            return true;
        }
        return false;
    }

    private void AdvanceHistorical(Particle p, float dt, HistoricalSweep? sweep, HistoricalMedium? medium,
        Action<HistoricalTrace>? observe)
    {
        float live = Math.Clamp(p.Death - p.Age, 0, dt);
        float previousAge = p.Age;
        Vector3 previousPosition = p.Position;
        bool contact = false;
        if (live > 0 && !p.Stuck)
        {
            var c = Config;
            Vector3 radial = (p.Position - p.Origin).Normalized();
            Vector3 force = c.Gravity + radial * c.Radial + Vector3.Up.Cross(radial) * c.Tangential;
            if (c.Turbulence > 0)
            {
                var q = p.Position * c.TurbulenceScale;
                force += new Vector3(Mathf.Sin(q.Y + p.Age * 1.7f), Mathf.Sin(q.Z - q.X + p.Age * 1.3f),
                    Mathf.Cos(q.X - p.Age)) * c.Turbulence;
            }
            p.Velocity = (p.Velocity + force * live) * MathF.Exp(-c.Damping * live);
            if (medium != null)
            {
                Vector3 adjusted = medium(p.Position, p.Velocity, live);
                if (adjusted.IsFinite()) p.Velocity = adjusted;
            }
            Vector3 next = p.Position + p.Velocity * live;
            if (!next.IsFinite() || !p.Velocity.IsFinite()) { Clear(p); return; }
            if (c.Collision > 0 && sweep != null && sweep(p.Position, next, Math.Max(.0001f, p.Size * c.CollisionSize), p.Velocity, out var hit))
            {
                if (!hit.Position.IsFinite() || !hit.Normal.IsFinite() || !hit.Velocity.IsFinite()) { Clear(p); return; }
                p.Position = hit.Position;
                contact = !p.InContact;
                p.InContact = true;
                if (c.Collision == 2) p.Death = p.Age + live;
                else if (c.Collision == 3) { p.Stuck = true; p.Velocity = Vector3.Zero; }
                else p.Velocity = hit.Velocity;
            }
            else { p.Position = next; p.InContact = false; }
        }
        if (live > 0 && Config.TrailSections > 0)
        {
            float age = p.Age + live;
            if (p.TrailCount == 0 || age - p.History(p.TrailCount - 1).Age >= Config.TrailDuration / Config.TrailSections - 1e-6f || age >= p.Death)
                Record(p, age);
        }
        p.Age += dt;
        p.Visible = p.Age < p.Death;
        if (observe != null && live > 0)
            observe(new(p.Generation, p.Birth, previousAge, Math.Min(p.Death, previousAge + live),
                previousPosition, p.Position, p.Velocity, false, !p.Visible, contact));
        if (!p.Visible && p.Age > p.Death + Config.TrailDuration) Clear(p);
    }

    private void ResolveParticlePairs()
    {
        // Stable slot order; bounded at 128 particles. Equal authored particle
        // masses share the separation and collision impulse.
        for (int a = 0; a < Particles.Length; a++)
        {
            var p = Particles[a];
            if (!p.Visible) continue;
            for (int b = a + 1; b < Particles.Length; b++)
            {
                var q = Particles[b];
                if (!q.Visible || p.Stuck && q.Stuck) continue;
                float target = Math.Max(.0001f, (p.Size + q.Size) * Config.CollisionSize);
                Vector3 difference = q.Position - p.Position;
                float squared = difference.LengthSquared();
                if (!float.IsFinite(squared) || squared >= target * target) continue;
                float length = Mathf.Sqrt(squared);
                Vector3 n = length > 1e-6f ? difference / length :
                    ((a + b) % 3 == 0 ? Vector3.Right : (a + b) % 3 == 1 ? Vector3.Up : Vector3.Back);
                float wp = p.Stuck ? 0 : 1, wq = q.Stuck ? 0 : 1, total = wp + wq;
                Vector3 separation = n * ((target - length) / total);
                p.Position -= separation * wp; q.Position += separation * wq;
                Vector3 relative = q.Velocity - p.Velocity;
                float normalSpeed = relative.Dot(n);
                if (normalSpeed >= 0) continue;
                float magnitude = -(1 + Config.Bounce) * normalSpeed / total;
                Vector3 impulse = n * magnitude;
                Vector3 tangent = relative - n * normalSpeed;
                if (!tangent.IsZeroApprox()) impulse -= tangent.Normalized() *
                    Math.Min(tangent.Length() / total, magnitude * Config.Friction);
                p.Velocity -= impulse * wp; q.Velocity += impulse * wq;
            }
        }
    }
}
