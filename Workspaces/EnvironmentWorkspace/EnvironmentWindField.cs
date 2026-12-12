using Godot;
using System;
using Settings = Godot.Collections.Dictionary;

// Shared analytic local wind components. Velocity is evaluated in environment
// coordinates; travel is its time integral at a fixed sample position.
internal readonly record struct EnvironmentWindField(EnvironmentClimateRegion Shape, int Mode,
    Vector3 Direction, float Speed, float Period, float Scale, int Seed, Vector3[] Paint, int Side)
{
    internal static readonly string[] Modes = { "Inherit", "Directional", "Radial outward", "Radial inward", "Vortex", "Gust", "Turbulence", "Painted grid" };

    internal static EnvironmentWindField Read(Settings region)
    {
        int mode = region.GetValueOrDefault("wind_field_mode", 0).AsInt32();
        var direction = region.GetValueOrDefault("wind_field_direction", Vector3.Right).AsVector3();
        if (!direction.IsFinite()) direction = Vector3.Zero;
        float speed = region.GetValueOrDefault("wind_field_speed", 10f).AsSingle();
        float period = region.GetValueOrDefault("wind_field_period", 5f).AsSingle();
        float scale = region.GetValueOrDefault("wind_field_scale", 10f).AsSingle();
        int side = Math.Clamp(region.GetValueOrDefault("wind_field_grid_side", 3).AsInt32(), 2, 16);
        var paint = mode == 7 ? region.GetValueOrDefault("wind_field_grid", Array.Empty<Vector3>()).AsVector3Array() : Array.Empty<Vector3>();
        return new(EnvironmentClimateRegion.Read(region), Math.Clamp(mode, 0, 7), direction.Normalized(),
            float.IsFinite(speed) ? Math.Clamp(speed, 0, 250) : 0,
            float.IsFinite(period) ? Math.Clamp(period, .05f, 3600) : 5,
            float.IsFinite(scale) ? Math.Clamp(scale, .1f, 10000) : 10,
            region.GetValueOrDefault("wind_field_seed", 1).AsInt32(), paint, side);
    }

    internal (Vector3 Velocity, Vector3 Travel) At(Vector3 point, double time)
    {
        if (Mode == 0 || !point.IsFinite() || !double.IsFinite(time)) return default;
        var offset = point - Shape.CenterAt(time);
        var radial = offset.Normalized();
        Vector3 vector = Mode switch
        {
            1 or 5 => Direction,
            2 => radial,
            3 => -radial,
            4 => Vector3.Up.Cross(radial).Normalized(),
            7 => Painted(point,time),
            _ => Vector3.Zero
        };
        if (Mode == 6) return Turbulence(point-Shape.Offset(time), time, Speed, Period, Scale, Seed);
        if (Mode == 5)
        {
            double w = Math.Tau / Period, phase = Seed * .017;
            float amplitude = (float)(.5 + .5 * Math.Sin(w * time + phase));
            float integral = (float)(.5 * time + .5 * (Math.Cos(phase) - Math.Cos(w * time + phase)) / w);
            return (vector * (Speed * amplitude), vector * (Speed * integral));
        }
        vector *= Speed;
        return (vector, vector * (float)time);
    }

    private Vector3 Painted(Vector3 point,double time)
    {
        if (Paint.Length != Side * Side) return Vector3.Zero;
        var relative = point - Shape.CenterAt(time);
        float x = Math.Clamp(relative.X / Math.Max(.001f, Shape.Size.X) + .5f, 0, 1) * (Side - 1);
        float z = Math.Clamp(relative.Z / Math.Max(.001f, Shape.Size.Z) + .5f, 0, 1) * (Side - 1);
        int ix = Math.Min((int)x, Side - 2), iz = Math.Min((int)z, Side - 2);
        var a = Paint[ix + iz * Side].Lerp(Paint[ix + 1 + iz * Side], x - ix);
        var c = Paint[ix + (iz + 1) * Side].Lerp(Paint[ix + 1 + (iz + 1) * Side], x - ix);
        var vector = a.Lerp(c, z - iz);
        return vector.IsFinite() ? vector.LimitLength(1) : Vector3.Zero;
    }

    internal static (Vector3 Velocity, Vector3 Travel) Turbulence(Vector3 point, double time, float speed, float period, float scale, int seed)
    {
        if (!(speed > 0) || !point.IsFinite() || !double.IsFinite(time)) return default;
        double w = Math.Tau / Math.Max(.05f, period), s = Math.Max(.1f, scale), phase = seed * .017;
        var p = point / (float)s;
        double a = p.Z + phase, b = p.X * 1.37 + phase * 2, c = p.Y * .73 - phase;
        // Smooth deterministic waves, with the same phase integral for
        // render motion and instantaneous wind queries.
        var velocity = new Vector3((float)Math.Sin(w * time + a), (float)(.35 * Math.Sin(w * 1.3 * time + b)),
            (float)Math.Sin(w * .7 * time + c)) * speed;
        var travel = new Vector3((float)((Math.Cos(a) - Math.Cos(w * time + a)) / w),
            (float)(.35 * (Math.Cos(b) - Math.Cos(w * 1.3 * time + b)) / (w * 1.3)),
            (float)((Math.Cos(c) - Math.Cos(w * .7 * time + c)) / (w * .7))) * speed;
        return (velocity, travel);
    }
}
