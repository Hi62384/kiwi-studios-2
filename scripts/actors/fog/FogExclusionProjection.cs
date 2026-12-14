using Godot;
using System;
using System.Runtime.CompilerServices;
using GArray = Godot.Collections.Array;

internal sealed class FogExclusionVoxels
{
    private static readonly ConditionalWeakTable<Texture3D, FogExclusionVoxels> Cache = new();
    private readonly byte[] _pixels;
    private readonly int _size;

    private FogExclusionVoxels(Texture3D texture, GArray slices)
    {
        // The CPU field is authoritative, even when the renderer cannot
        // allocate a native volumetric texture.
        _size = slices.Count;
        int sliceSize = _size * _size;
        _pixels = new byte[sliceSize * slices.Count];
        for (int slice = 0; slice < slices.Count; slice++)
            slices[slice].As<Image>().GetData().CopyTo(_pixels, slice * sliceSize);
    }

    internal static bool ValidSlices(GArray slices)
    {
        int size = slices.Count;
        if (size is < 1 or > 64) return false;
        foreach (var raw in slices)
            if (raw.AsGodotObject() is not Image image || image.GetWidth() != size ||
                image.GetHeight() != size || image.GetFormat() != Image.Format.R8) return false;
        return true;
    }

    internal static FogExclusionVoxels Read(Texture3D texture, GArray slices) =>
        Cache.GetValue(texture, item => new FogExclusionVoxels(item, slices));

    internal float Sample(Vector3 point)
    {
        var p = point * _size - Vector3.One * .5f;
        var lower = p.Floor();
        var blend = p - lower;
        int Index(int x, int y, int z) =>
            Math.Clamp((int)lower.X + x, 0, _size - 1) + _size * (Math.Clamp((int)lower.Y + y, 0, _size - 1) +
                _size * Math.Clamp((int)lower.Z + z, 0, _size - 1));
        float value = 0;
        for (int z = 0; z < 2; z++)
        for (int y = 0; y < 2; y++)
        for (int x = 0; x < 2; x++)
            value += _pixels[Index(x, y, z)] * (x == 1 ? blend.X : 1 - blend.X) *
                (y == 1 ? blend.Y : 1 - blend.Y) * (z == 1 ? blend.Z : 1 - blend.Z);
        return value / 255f;
    }
}

internal sealed record FogExclusionProfile(int Shape, Vector3 Size, Aabb Bounds, float Softness, float Strength,
    Texture3D? Mesh, FogExclusionVoxels? Voxels);

internal readonly record struct FogExclusionProjection(FogExclusionProfile Profile, Transform3D ToLocal)
{
    internal long Signature()
    {
        using var parts = new GArray { ToLocal, Profile.Shape, Profile.Size, Profile.Bounds, Profile.Softness, Profile.Strength,
            unchecked((long)(Profile.Mesh?.GetInstanceId() ?? 0)) };
        return GD.Hash(parts);
    }

    internal float Transmission(FogFieldOperations field, Vector3 world)
    {
        var local = ToLocal * world;
        if (Profile.Voxels is not { } voxels)
        {
            float inside = (float)-field.shape_distance(local, Profile.Size, Profile.Shape);
            return 1 - Mathf.SmoothStep(0, Profile.Softness, inside) * Profile.Strength;
        }

        var point = (local / Profile.Size - Profile.Bounds.Position) / Profile.Bounds.Size;
        if (!new Aabb(Vector3.Zero, Vector3.One).HasPoint(point)) return 1;
        var edge = point.Min(Vector3.One - point) * Profile.Bounds.Size * Profile.Size;
        float border = Mathf.SmoothStep(0, Profile.Softness, Math.Min(edge.X, Math.Min(edge.Y, edge.Z)));
        return 1 - border * voxels.Sample(point) * Profile.Strength;
    }
}
