using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

internal sealed class EnvironmentPrecipitationShelters
{
    internal readonly record struct Shelter(Aabb Bounds, float Strength, float Blend)
    {
        internal float Weight(Vector3 localPosition)
        {
            if (!Bounds.HasPoint(localPosition)) return 0;
            if (Blend <= 0) return Strength;
            var near = (localPosition - Bounds.Position).Min(Bounds.End - localPosition);
            return Strength * Mathf.SmoothStep(0, Blend, Math.Min(near.X, Math.Min(near.Y, near.Z)));
        }
    }

    internal readonly record struct Track(Shelter Initial, Vector3 Offset, double Start, double End)
    {
        internal bool Moving => Offset != Vector3.Zero && End > Start;
        internal Shelter At(double time)
        {
            if (!Moving) return Initial;
            float progress = (float)Math.Clamp((time - Start) / (End - Start), 0, 1);
            return Initial with { Bounds = new Aabb(Initial.Bounds.Position + Offset * progress, Initial.Bounds.Size) };
        }
    }

    internal static bool TryRead(Settings region, out Track track)
    {
        track = default;
        if (!region.GetValueOrDefault("enabled", true).AsBool() || region.GetValueOrDefault("shape", "Sphere").AsString() != "Box") return false;
        float strength = region.GetValueOrDefault("precipitation_shelter", 0f).AsSingle();
        if (!(strength > 0) || !float.IsFinite(strength)) return false;
        var center = region.GetValueOrDefault("center", Vector3.Zero).AsVector3();
        var size = region.GetValueOrDefault("size", Vector3.One).AsVector3();
        if (!center.IsFinite() || !size.IsFinite() || size.X <= 0 || size.Y <= 0 || size.Z <= 0) return false;
        float blend = region.GetValueOrDefault("blend_distance", 0f).AsSingle();
        var motion=EnvironmentClimateRegion.Read(region);
        var offset = region.GetValueOrDefault("shelter_motion_offset", Vector3.Zero).AsVector3();
        double start = region.GetValueOrDefault("shelter_motion_start", 0.0).AsDouble();
        double end = region.GetValueOrDefault("shelter_motion_end", 1.0).AsDouble();
        if (!region.GetValueOrDefault("shelter_motion_enabled", false).AsBool() || !offset.IsFinite() || !double.IsFinite(start) || !double.IsFinite(end) || end <= start)
        { offset = Vector3.Zero; start = 0; end = 1; }
        // General region animation also moves its shelter. The independent
        // legacy shelter track remains available when region motion is off.
        if(motion.Moving){offset=motion.Motion;start=motion.MotionStart;end=motion.MotionEnd;}
        track = new Track(new Shelter(new Aabb(center - size / 2, size), Math.Min(1, strength),
            float.IsFinite(blend) ? Math.Max(0, blend) : 0), offset, start, end);
        return true;
    }

    private readonly List<Track> _tracks = new();
    private readonly List<Shelter> _shelters = new();
    private readonly List<Shelter> _nearby = new();
    private int? _signature;
    private double _time = double.NaN;
    internal int Revision { get; private set; }
    internal IReadOnlyList<Shelter> All => _shelters;

    internal IReadOnlyList<Shelter> Near(GArray regions, Aabb bounds, double time = 0)
    {
        int signature = GD.Hash(regions);
        bool changed = signature != _signature;
        if (changed)
        {
            _signature = signature;
            _tracks.Clear();
            foreach (var value in regions)
            {
                using var region = value.AsGodotDictionary();
                if (TryRead(region, out var track)) _tracks.Add(track);
            }
        }
        if (changed || _time != time && _tracks.Exists(track => track.Moving))
        {
            _time = time;
            Revision++;
            _shelters.Clear();
            foreach (var track in _tracks) _shelters.Add(track.At(time));
        }
        _nearby.Clear();
        foreach (var shelter in _shelters)
            if (shelter.Bounds.Intersects(bounds)) _nearby.Add(shelter);
        return _nearby;
    }
}
