using Godot;
using System;
using System.Collections.Generic;

internal sealed class EnvironmentTerrainWind
{
    private const int Side = 33;
    private sealed class Field(Node3D node, KiwiEnvironmentTerrain terrain)
    {
        internal readonly Node3D Node = node;
        internal readonly KiwiEnvironmentTerrain Terrain = terrain;
        internal float[]? Heights;
        private float[]? _water;

        internal void Prepare()
        {
            if (Heights != null || Terrain.resolution < 2) return;
            int resolution = Terrain.resolution, last = resolution - 1;
            var heights = new float[Side * Side];
            float[]? depth = resolution <= 1025 && Terrain.water_data.TryGetValue("depth", out var data)
                ? data.AsFloat32Array() : null;
            if (depth?.Length == resolution * resolution) _water = new float[Side * Side];
            for (int z = 0; z < Side; z++)
            for (int x = 0; x < Side; x++)
            {
                int sx = (x * last + Side / 2) / (Side - 1), sz = (z * last + Side / 2) / (Side - 1);
                heights[z * Side + x] = (float)Terrain.height(sx, sz);
                if (_water != null)
                {
                    float value = depth![sz * resolution + sx];
                    _water[z * Side + x] = float.IsFinite(value) ? Math.Max(0, value) : 0;
                }
            }
            Heights = heights;
        }

        internal float Height(Vector2 point) => Interpolate(point, Heights!);
        internal float Water(Vector2 point) => _water != null ? Interpolate(point, _water) : 0;

        private float Interpolate(Vector2 point, float[] values)
        {
            var grid = (point / Terrain.dimensions + Vector2.One * .5f).Clamp(Vector2.Zero, Vector2.One) * (Side - 1);
            int x = Math.Min((int)grid.X, Side - 2), z = Math.Min((int)grid.Y, Side - 2);
            int at = z * Side + x;
            float left = Mathf.Lerp(values[at], values[at + Side], grid.Y - z);
            float right = Mathf.Lerp(values[at + 1], values[at + Side + 1], grid.Y - z);
            return Mathf.Lerp(left, right, grid.X - x);
        }
    }

    private readonly List<Field> _fields = new();

    private readonly EnvironmentBuildingWind _buildings = new();
    internal readonly EnvironmentCanopyWind Canopy = new();

    internal void Clear()
    {
        _fields.Clear();
        _buildings.Clear();
        Canopy.Clear();
    }

    internal void Add(Node3D node, KiwiEnvironmentTerrain terrain) => _fields.Add(new Field(node, terrain));
    internal void AddBuilding(Transform3D pose, BuildingSource source) => _buildings.Add(pose, source);

    internal Vector3 Sample(KiwiEnvironmentRuntime owner, Vector3 worldPosition, Vector3 wind,
        Vector3? wakeDirection = null)
    {
        wind = SampleTerrain(owner, worldPosition, wind);
        var climate = owner.document?.climate;
        if (climate == null || !worldPosition.IsFinite() || !owner.GlobalBasis.IsFinite() ||
            Math.Abs(owner.GlobalBasis.Determinant()) < 1e-7f)
            return wind;
        float buildingStrength = (float)climate.building_wind_influence, forestStrength = (float)climate.forest_wind_influence;
        if (!(buildingStrength > 0 || forestStrength > 0)) return wind;
        var position = owner.ToLocal(worldPosition);
        var direction = wakeDirection ?? wind;
        if (forestStrength > 0) wind = Canopy.Sample(position, wind, direction, forestStrength);
        return buildingStrength > 0 ? _buildings.Sample(position, wind, direction, buildingStrength) : wind;
    }

    private Vector3 SampleTerrain(KiwiEnvironmentRuntime owner, Vector3 worldPosition, Vector3 wind)
    {
        float influence = (float)(owner.document?.climate?.terrain_wind_influence ?? 0);
        if (!(influence > 0) || !float.IsFinite(influence) || !wind.IsFinite() || wind.IsZeroApprox() ||
            !worldPosition.IsFinite() || !owner.GlobalBasis.IsFinite() || Math.Abs(owner.GlobalBasis.Determinant()) < 1e-7f || _fields.Count == 0)
            return wind;
        var toWorld = owner.GlobalBasis.Orthonormalized();
        Field? closest = null;
        var point = Vector3.Zero;
        float ground = 0, best = float.PositiveInfinity;
        foreach (var field in _fields)
        {
            if (!GodotObject.IsInstanceValid(field.Node) || !field.Node.IsVisibleInTree() ||
                !field.Node.GlobalTransform.IsFinite() || Math.Abs(field.Node.GlobalBasis.Determinant()) < 1e-7f) continue;
            var local = field.Node.ToLocal(worldPosition);
            var dimensions = field.Terrain.dimensions;
            var xz = new Vector2(local.X, local.Z);
            if (!dimensions.IsFinite() || dimensions.X <= 0 || dimensions.Y <= 0 ||
                Math.Abs(xz.X) >= dimensions.X * .5f || Math.Abs(xz.Y) >= dimensions.Y * .5f) continue;
            field.Prepare();
            if (field.Heights == null) continue;
            float surface = field.Height(xz);
            float distance = Math.Abs(local.Y - surface);
            if (distance >= best || !float.IsFinite(distance)) continue;
            closest = field;
            best = distance;
            point = local;
            ground = surface;
        }
        if (closest == null) return wind;

        var position = new Vector2(point.X, point.Z);
        var dims = closest.Terrain.dimensions;
        float step = Math.Max(.1f, Math.Min(dims.X, dims.Y) / (Side - 1));
        float edge = Math.Min(dims.X * .5f - Math.Abs(point.X), dims.Y * .5f - Math.Abs(point.Z));
        float waterDepth = closest.Water(position);
        float altitude = point.Y - ground - waterDepth;
        float weight = Math.Clamp(influence, 0, 1) * Mathf.SmoothStep(0, step * 2, edge) *
            (1 - Mathf.SmoothStep(step, step * 8, Math.Abs(altitude)));
        if (weight < .0001f) return wind;

        var basis = closest.Node.GlobalBasis.Orthonormalized();
        Vector3 localWind = basis.Inverse() * (toWorld * wind);
        var horizontal = new Vector2(localWind.X, localWind.Z);
        float speed = horizontal.Length();
        if (speed < .001f) return wind;
        var forward = horizontal / speed;
        float shelter = 0;
        float waterFetch = Mathf.SmoothStep(.1f, .75f, waterDepth);
        var halfSize = dims * .5f;
        float receiver = Math.Max(ground + waterDepth, point.Y);
        for (int i = 1; i <= 5; i++)
        {
            float distance = i * step;
            var upstream = position - forward * distance;
            float rise = closest.Height(upstream) - receiver;
            shelter = Math.Max(shelter, rise / distance);
            // Stop counting water fetch at a shore, or a tile boundary with unknown water coverage.
            if (waterFetch > 0)
            {
                bool inside = Math.Abs(upstream.X) < halfSize.X && Math.Abs(upstream.Y) < halfSize.Y;
                waterFetch = inside ? Math.Min(waterFetch, Mathf.SmoothStep(.1f, .75f, closest.Water(upstream))) : 0;
            }
        }
        float relief = ground - (closest.Height(position - forward * step * 3) +
            closest.Height(position + forward * step * 3)) * .5f;
        float east = closest.Height(position + Vector2.Right * step);
        float west = closest.Height(position - Vector2.Right * step);
        float south = closest.Height(position + Vector2.Down * step);
        float north = closest.Height(position - Vector2.Down * step);
        var slope = new Vector2(east - west, south - north) / (2 * step);
        float exposure = Mathf.SmoothStep(0, step, relief);
        float slowdown = Mathf.SmoothStep(.08f, .85f, shelter);
        var crossSlope = slope.Normalized();
        var deflected = (forward - crossSlope * forward.Dot(crossSlope) * Math.Clamp(slope.Length() * .45f, 0, .72f)).Normalized();
        if (edge >= step && waterFetch < .99f)
        {
            // The maximum upward curvature points across a valley even where the slope at its center is zero.
            float xx = (east + west - 2 * ground) / step, zz = (south + north - 2 * ground) / step;
            var diagonal = Vector2.One * step;
            float mixed = ((closest.Height(position + diagonal) + closest.Height(position - diagonal) - 2 * ground) / step - xx - zz) * .5f;
            float difference = xx - zz;
            float spread = new Vector2(difference, 2 * mixed).Length();
            float acrossCurvature = (xx + zz + spread) * .5f;
            if (acrossCurvature > .05f && spread > .04f)
            {
                float angle = .5f * Mathf.Atan2(2 * mixed, difference);
                var across = Vector2.FromAngle(angle);
                float atCenter = 1 - Mathf.SmoothStep(acrossCurvature * .2f, acrossCurvature * .55f,
                    Math.Abs(slope.Dot(across)));
                float channel = .65f * atCenter * Mathf.SmoothStep(.05f, .7f, acrossCurvature) *
                    Mathf.SmoothStep(.04f, .5f, spread);
                deflected = (deflected - across * (deflected.Dot(across) * channel)).Normalized();
            }
        }
        deflected = deflected.Lerp(forward, waterFetch).Normalized();
        float multiplier = 1 + exposure * .35f * (1 - waterFetch) - slowdown * .72f + waterFetch * .22f;
        var shaped = deflected * (speed * multiplier);
        var corrected = wind.Lerp(toWorld.Inverse() * (basis * new Vector3(shaped.X, localWind.Y, shaped.Y)), weight);
        return corrected.IsFinite() ? corrected : wind;
    }
}
