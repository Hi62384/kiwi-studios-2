using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

internal sealed class EnvironmentCanopyWind
{
    private sealed class Patch(Node3D node, Rect2 bounds, float spacing, int width, int height)
    {
        internal readonly Node3D Node = node;
        internal readonly Transform3D ToLocal = node.Transform.AffineInverse();
        internal readonly Rect2 Bounds = bounds;
        private readonly Vector2[] _canopy = new Vector2[width * height];

        internal void Add(Vector3 position)
        {
            if (!position.IsFinite()) return;
            var flat = new Vector2(position.X, position.Z);
            if (!Bounds.HasPoint(flat)) return;
            var cell = Cell(flat);
            ref var sample = ref _canopy[cell.Y * width + cell.X];
            sample += new Vector2(1, position.Y);
        }

        internal float Coverage(Vector3 local)
        {
            var flat = new Vector2(local.X, local.Z);
            if (!local.IsFinite() || !Bounds.HasPoint(flat)) return 0;
            var cell = (flat - Bounds.Position) / spacing - Vector2.One * .5f;
            int x = Mathf.FloorToInt(cell.X), z = Mathf.FloorToInt(cell.Y);
            float a = Mathf.Lerp(Read(x, z, local.Y), Read(x + 1, z, local.Y), cell.X - x);
            float b = Mathf.Lerp(Read(x, z + 1, local.Y), Read(x + 1, z + 1, local.Y), cell.X - x);
            return Mathf.Lerp(a, b, cell.Y - z);
        }

        private Vector2I Cell(Vector2 point)
        {
            var relative = (point - Bounds.Position) / spacing;
            return new Vector2I(Math.Clamp((int)relative.X, 0, width - 1), Math.Clamp((int)relative.Y, 0, height - 1));
        }

        private float Read(int x, int z, float heightAboveOrigin)
        {
            if (x < 0 || x >= width || z < 0 || z >= height) return 0;
            var sample = _canopy[z * width + x];
            if (sample.X <= 0) return 0;
            float altitude = heightAboveOrigin - sample.Y / sample.X;
            float density = sample.X / (spacing * spacing);
            float vertical = (1 - Mathf.SmoothStep(8, 20, altitude)) * Mathf.SmoothStep(-7, -1, altitude);
            return (1 - MathF.Exp(-density * 75)) * vertical;
        }
    }

    private readonly Dictionary<ulong, Patch> _patches = new();

    internal void Clear() => _patches.Clear();

    internal void Register(Node3D node, Rect2 region, Settings data)
    {
        ulong id = node.GetInstanceId();
        _patches.Remove(id);
        if (!region.Position.IsFinite() || !region.Size.IsFinite() || !region.HasArea() ||
            Math.Abs(node.Transform.Basis.Determinant()) < 1e-7f ||
            !data.TryGetValue("batches", out var raw) || raw.VariantType != Variant.Type.Dictionary) return;

        const int maxSide = 64;
        float spacing = Math.Max(12, Math.Max(region.Size.X, region.Size.Y) / maxSide);
        var patch = new Patch(node, region, spacing, Math.Clamp(Mathf.CeilToInt(region.Size.X / spacing), 1, maxSide),
            Math.Clamp(Mathf.CeilToInt(region.Size.Y / spacing), 1, maxSide));
        using var batches = raw.AsGodotDictionary();
        foreach (var batch in batches.Values)
        {
            using var poses = batch.AsGodotArray();
            foreach (var pose in poses) patch.Add(pose.AsTransform3D().Origin);
        }
        _patches[id] = patch;
    }

    internal Vector3 Sample(Vector3 position, Vector3 wind, Vector3 direction, float strength)
    {
        if (_patches.Count == 0 || !wind.IsFinite() || !direction.IsFinite() || !float.IsFinite(strength)) return wind;
        var horizontal = new Vector3(direction.X, 0, direction.Z).Normalized();
        if (horizontal.IsZeroApprox()) return wind;
        float cover = 0;
        foreach (var patch in _patches.Values)
        {
            if (!GodotObject.IsInstanceValid(patch.Node) || !patch.Node.Visible) continue;
            var local = patch.ToLocal * position;
            var upstream = patch.ToLocal.Basis * horizontal * 12;
            float density = patch.Coverage(local) * .6f + patch.Coverage(local - upstream) * .3f +
                patch.Coverage(local - upstream * 2) * .1f;
            cover = Math.Max(cover, density);
        }

        float factor = 1 - cover * Math.Clamp(strength, 0, 1) * .65f;
        return new Vector3(wind.X * factor, wind.Y, wind.Z * factor);
    }
}
