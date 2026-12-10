using Godot;
using System;

internal sealed class ParticleCpuMotion
{
    internal const int MaximumParticles = 128;
    internal const int MaximumTrailSections = 12;
    internal const float MaximumLifetime = 8;
    internal const int FixedRate = 30;
    internal const float StepSeconds = 1f / FixedRate;
    internal readonly record struct Contact(Vector3 Position, Vector3 Normal);
    internal delegate bool Sweep(Vector3 from, Vector3 to, float radius, out Contact contact);
    internal readonly record struct TrailPoint(Vector3 Position, float Age);

    internal sealed class Options
    {
        public bool Canvas, Burst, SurfaceNormals;
        public int Capacity = 64, Shape, Collision, TrailSections;
        public uint Seed;
        public float Rate = -1, Lifetime = 1, LifetimeVariation, SpawnVariation;
        public float Radius = .2f, RingHeight = .5f, RingInner = .995f, LineLength = 1;
        public float Speed = 2, SpeedVariation = .15f, Spread = 30, Size = .08f, SizeVariation;
        public float AngleMin, AngleMax, SpinMin, SpinMax, Damping, Radial, Tangential, Orbit, Turbulence, TurbulenceScale = 1;
        public float Bounce = .35f, Friction = .15f, CollisionSize = 1, TrailDuration;
        public Vector3 Box, RingAxis = Vector3.Back, Direction = Vector3.Up, Gravity;
        public Vector3[] Points = Array.Empty<Vector3>(), Normals = Array.Empty<Vector3>();
    }

    internal sealed class Particle
    {
        internal long Generation = long.MinValue;
        internal double Birth;
        internal int Steps, TrailCount, TrailHead;
        internal Vector3 Position, Velocity, Origin;
        internal float Life, Death, Age, Size, Angle, Spin;
        internal bool Visible, Stuck;
        internal readonly TrailPoint[] Trail;
        internal Particle(int count) => Trail = new TrailPoint[count];
        internal TrailPoint History(int index) => Trail[(TrailHead - TrailCount + index + Trail.Length) % Trail.Length];
    }

    internal Options Config { get; }
    internal Particle[] Particles { get; }
    private double _lastAmount = double.NaN;
    private Vector3 _lastOrigin, _lastDirection;
    private readonly int _trailInterval;

    internal ParticleCpuMotion(Options options)
    {
        Config = options;
        int sections = Math.Clamp(options.TrailSections, 0, MaximumTrailSections);
        Particles = new Particle[Math.Clamp(options.Capacity, 1, MaximumParticles)];
        for (int i = 0; i < Particles.Length; i++) Particles[i] = new Particle(sections + 2);
        _trailInterval = sections == 0 ? int.MaxValue : Math.Max(1, (int)Math.Ceiling(options.TrailDuration * FixedRate / sections));
    }

    internal void Reset()
    {
        foreach (var particle in Particles)
        {
            particle.Generation = long.MinValue;
            particle.Visible = false;
            particle.TrailCount = particle.TrailHead = 0;
        }
        _lastAmount = double.NaN;
    }

    private static uint Mix(uint x)
    {
        unchecked
        {
            x ^= x >> 16; x *= 0x7feb352d; x ^= x >> 15; x *= 0x846ca68b;
            return x ^ (x >> 16);
        }
    }

    private uint Seed(int slot, long generation) =>
        Mix(Config.Seed ^ Mix((uint)slot + 1) ^ Mix(unchecked((uint)generation)) ^ Mix(unchecked((uint)(generation >> 32)))) | 1u;

    private static float Next(ref uint seed)
    {
        seed = Mix(seed + 0x9e3779b9u);
        return (seed >> 8) * (1f / 16777216f);
    }

    private static Vector3 Unit(ref uint seed, bool canvas)
    {
        float angle = Next(ref seed) * Mathf.Tau;
        float z = canvas ? 0 : Next(ref seed) * 2 - 1;
        float r = Mathf.Sqrt(Math.Max(0, 1 - z * z));
        return new Vector3(Mathf.Cos(angle) * r, Mathf.Sin(angle) * r, z);
    }

    private Vector3 SpawnOffset(ref uint random, out Vector3 normal)
    {
        var c = Config;
        normal = Vector3.Zero;
        if (c.Shape is 1 or 2)
        {
            normal = Unit(ref random, c.Canvas);
            float radial = c.Shape == 2 ? 1 : c.Canvas ? Mathf.Sqrt(Next(ref random)) : MathF.Cbrt(Next(ref random));
            if (c.Canvas && c.Shape == 2)
                radial = Mathf.Sqrt(Mathf.Lerp(c.RingInner * c.RingInner, 1, Next(ref random)));
            return normal * c.Radius * radial;
        }
        if (c.Shape == 3)
        {
            Vector3 box = c.Box.IsZeroApprox() ? Vector3.One * c.Radius : c.Box;
            return new Vector3((Next(ref random) * 2 - 1) * box.X, (Next(ref random) * 2 - 1) * box.Y,
                c.Canvas ? 0 : (Next(ref random) * 2 - 1) * box.Z);
        }
        if (c.Canvas && c.Shape == 4 || !c.Canvas && c.Shape == 8)
            return Vector3.Right * ((Next(ref random) - .5f) * c.LineLength);
        if (!c.Canvas && c.Shape is 4 or 6 && c.Points.Length > 0)
        {
            int index = Math.Min(c.Points.Length - 1, (int)(Next(ref random) * c.Points.Length));
            if (index < c.Normals.Length) normal = c.Normals[index];
            return c.Points[index];
        }
        if (!c.Canvas && c.Shape is 5 or 7)
        {
            Vector3 axis = c.RingAxis.IsZeroApprox() ? Vector3.Back : c.RingAxis.Normalized();
            Vector3 u = axis.Cross(Math.Abs(axis.Y) < .95f ? Vector3.Up : Vector3.Right).Normalized();
            Vector3 v = axis.Cross(u);
            float angle = Next(ref random) * Mathf.Tau;
            normal = u * Mathf.Cos(angle) + v * Mathf.Sin(angle);
            float inner = c.Shape == 5 ? c.RingInner : 0;
            float radius = Mathf.Sqrt(Mathf.Lerp(inner * inner, 1, Next(ref random))) * c.Radius;
            return normal * radius + (c.Shape == 7 ? axis * ((Next(ref random) - .5f) * c.RingHeight) : Vector3.Zero);
        }
        return Vector3.Zero;
    }

    private Vector3 Heading(Vector3 direction, ref uint random)
    {
        if (Config.Canvas) direction.Z = 0;
        direction = direction.IsZeroApprox() ? Vector3.Up : direction.Normalized();
        float spread = Mathf.DegToRad(Config.Spread);
        if (Config.Canvas)
        {
            float angle = Mathf.Atan2(direction.Y, direction.X) + (Next(ref random) * 2 - 1) * spread;
            return new Vector3(Mathf.Cos(angle), Mathf.Sin(angle), 0);
        }
        float z = Mathf.Lerp(Mathf.Cos(spread), 1, Next(ref random));
        float azimuth = Next(ref random) * Mathf.Tau;
        float r = Mathf.Sqrt(Math.Max(0, 1 - z * z));
        Vector3 a = direction.Cross(Math.Abs(direction.Y) < .95f ? Vector3.Up : Vector3.Right).Normalized();
        Vector3 b = direction.Cross(a);
        return direction * z + (a * Mathf.Cos(azimuth) + b * Mathf.Sin(azimuth)) * r;
    }

    private void Begin(Particle p, int slot, long generation, double birth, Vector3 origin, Vector3 direction)
    {
        uint random = Seed(slot, generation);
        p.Generation = generation;
        p.Birth = birth;
        p.Steps = 0;
        p.Age = 0;
        p.Stuck = false;
        p.Life = Math.Max(.015f, Config.Lifetime * (1 - Config.LifetimeVariation * Next(ref random)));
        p.Death = p.Life;
        p.Origin = origin;
        p.Position = origin + SpawnOffset(ref random, out Vector3 normal);
        p.Velocity = Heading(Config.SurfaceNormals && !normal.IsZeroApprox() ? normal : direction, ref random) *
            (Config.Speed * Mathf.Lerp(1 - Config.SpeedVariation, 1, Next(ref random)));
        p.Size = Config.Size * Mathf.Lerp(1 - Config.SizeVariation, 1, Next(ref random));
        p.Angle = Mathf.DegToRad(Mathf.Lerp(Config.AngleMin, Config.AngleMax, Next(ref random)));
        p.Spin = Mathf.DegToRad(Mathf.Lerp(Config.SpinMin, Config.SpinMax, Next(ref random)));
        p.TrailCount = p.TrailHead = 0;
        Record(p, 0);
    }

    private void Record(Particle p, float age)
    {
        if (Config.TrailSections == 0) return;
        p.Trail[p.TrailHead] = new TrailPoint(p.Position, age);
        p.TrailHead = (p.TrailHead + 1) % p.Trail.Length;
        p.TrailCount = Math.Min(p.TrailCount + 1, p.Trail.Length);
    }

    // Each slot has its own absolute emission index. A seek only reconstructs
    // live particles and their surviving trail, never the whole timeline.
    internal void Sample(double time, double stop, float amount, Vector3 origin, Vector3 direction, Sweep? sweep = null)
    {
        if (!double.IsFinite(time) || time < 0 || !float.IsFinite(amount) || amount <= 0 ||
            !origin.IsFinite() || !direction.IsFinite())
        {
            Reset();
            return;
        }
        amount = Math.Clamp(amount, 0, 1);
        if (_lastAmount != amount || _lastOrigin != origin || _lastDirection != direction)
        {
            Reset();
            _lastAmount = amount; _lastOrigin = origin; _lastDirection = direction;
        }
        float retention = Config.Lifetime + Config.TrailDuration;
        double maximumRate = Particles.Length / Math.Max(.05, retention);
        double rate = Math.Min(maximumRate, Config.Rate < 0 ? maximumRate : Config.Rate) * amount;
        int burstCount = Math.Clamp((int)Math.Round(Particles.Length * amount), 0, Particles.Length);
        double lastBirthTime = Math.Min(time, stop - 1e-9);
        for (int slot = 0; slot < Particles.Length; slot++)
        {
            var p = Particles[slot];
            long generation;
            double birth;
            if (Config.Burst)
            {
                if (slot >= burstCount || stop <= 0) { Clear(p); continue; }
                generation = 0; birth = 0;
            }
            else
            {
                if (rate <= 0 || lastBirthTime < slot / rate) { Clear(p); continue; }
                double period = Particles.Length / rate;
                double cycle = Math.Floor((lastBirthTime - slot / rate) / period);
                if (!double.IsFinite(cycle) || cycle < 0 || cycle > long.MaxValue / 2) { Clear(p); continue; }
                generation = (long)cycle;
                birth = Birth(slot, generation, rate, period);
                if (birth > lastBirthTime && generation > 0) birth = Birth(slot, --generation, rate, period);
                if (birth > lastBirthTime) { Clear(p); continue; }
            }
            double age = time - birth;
            if (age < 0 || age > retention + StepSeconds) { Clear(p); continue; }
            int target = (int)Math.Floor(age * FixedRate + 1e-7);
            if (p.Generation != generation || p.Birth != birth || p.Steps > target)
                Begin(p, slot, generation, birth, origin, direction);
            while (p.Steps < target && p.Steps * StepSeconds < p.Death)
                Advance(p, sweep);
            p.Age = (float)age;
            p.Visible = p.Age < p.Death;
            if (!p.Visible && p.Age > p.Death + Config.TrailDuration) Clear(p);
        }
    }

    private double Birth(int slot, long generation, double rate, double period)
    {
        uint seed = Seed(slot, generation);
        return generation * period + slot / rate + Config.SpawnVariation * Next(ref seed) * .999 / rate;
    }

    private static void Clear(Particle p)
    {
        p.Generation = long.MinValue;
        p.Visible = false;
        p.TrailCount = p.TrailHead = 0;
    }

    private void Advance(Particle p, Sweep? sweep)
    {
        var c = Config;
        float age = p.Steps * StepSeconds;
        float dt = Math.Min(StepSeconds, p.Death - age);
        p.Steps++;
        if (dt <= 0) return;
        if (!p.Stuck)
        {
            Vector3 delta = p.Position - p.Origin;
            Vector3 radial = delta.IsZeroApprox() ? Vector3.Zero : delta.Normalized();
            Vector3 axis = c.Canvas ? Vector3.Back : Vector3.Up;
            Vector3 tangent = axis.Cross(radial);
            Vector3 acceleration = c.Gravity + radial * c.Radial + tangent * c.Tangential;
            if (c.Turbulence > 0)
            {
                var q = p.Position * c.TurbulenceScale;
                // A spatially coherent, deterministic bounded curl-like field.
                acceleration += new Vector3(Mathf.Sin(q.Y + age * 1.7f), Mathf.Sin(q.Z - q.X + age * 1.3f),
                    c.Canvas ? 0 : Mathf.Cos(q.X - age)) * c.Turbulence;
            }
            p.Velocity = (p.Velocity + acceleration * dt) * MathF.Exp(-c.Damping * dt);
            Vector3 next = p.Position + p.Velocity * dt;
            if (c.Canvas && c.Orbit != 0)
            {
                float angle = c.Orbit * Mathf.Tau * dt;
                next = p.Origin + (next - p.Origin).Rotated(Vector3.Back, angle);
                p.Velocity = p.Velocity.Rotated(Vector3.Back, angle);
            }
            if (!next.IsFinite() || !p.Velocity.IsFinite())
            {
                p.Death = age; return;
            }
            if (c.Collision != 0 && sweep != null && sweep(p.Position, next, Math.Max(.0001f, p.Size * c.CollisionSize), out var hit)
                && hit.Position.IsFinite() && hit.Normal.IsFinite() && !hit.Normal.IsZeroApprox())
            {
                p.Position = hit.Position;
                Vector3 n = hit.Normal.Normalized();
                if (c.Collision == 2) p.Death = age + dt;
                else if (c.Collision == 3) { p.Velocity = Vector3.Zero; p.Stuck = true; }
                else
                {
                    float normalSpeed = p.Velocity.Dot(n);
                    Vector3 tangentVelocity = p.Velocity - n * normalSpeed;
                    p.Velocity = tangentVelocity * (1 - c.Friction) + n * (normalSpeed < 0 ? -normalSpeed * c.Bounce : normalSpeed);
                }
            }
            else p.Position = next;
        }
        if (c.TrailSections > 0 && (p.Steps % _trailInterval == 0 || age + dt >= p.Death))
            Record(p, age + dt);
    }
}
