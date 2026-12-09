using Godot;
using System;
using System.Collections.Generic;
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

    private readonly List<Shelter> _shelters = new();
    private readonly List<Shelter> _nearby = new();
    private int? _signature;
    internal int Revision { get; private set; }
    internal IReadOnlyList<Shelter> All => _shelters;

    internal IReadOnlyList<Shelter> Near(GArray regions, Aabb bounds)
    {
        int signature = GD.Hash(regions);
        if (signature != _signature)
        {
            _signature = signature;
            Revision++;
            _shelters.Clear();
            foreach (var value in regions)
            {
                using var region = value.AsGodotDictionary();
                if (!region.GetValueOrDefault("enabled", true).AsBool() || region.GetValueOrDefault("shape", "Sphere").AsString() != "Box") continue;
                float strength = region.GetValueOrDefault("precipitation_shelter", 0f).AsSingle();
                if (!(strength > 0) || !float.IsFinite(strength)) continue;
                var center = region.GetValueOrDefault("center", Vector3.Zero).AsVector3();
                var size = region.GetValueOrDefault("size", Vector3.One).AsVector3();
                if (!center.IsFinite() || !size.IsFinite() || size.X <= 0 || size.Y <= 0 || size.Z <= 0) continue;
                float blend = region.GetValueOrDefault("blend_distance", 0f).AsSingle();
                _shelters.Add(new Shelter(new Aabb(center - size / 2, size), Math.Min(1, strength), float.IsFinite(blend) ? Math.Max(0, blend) : 0));
            }
        }
        _nearby.Clear();
        foreach (var shelter in _shelters)
            if (shelter.Bounds.Intersects(bounds)) _nearby.Add(shelter);
        return _nearby;
    }
}
