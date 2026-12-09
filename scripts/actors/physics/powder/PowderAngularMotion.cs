using Godot;
using System;
using Settings = Godot.Collections.Dictionary;

internal static class PowderAngularMotion
{
    internal const string Enabled = "powder_spin";
    internal const string Orientations = "powder_orientations";
    internal const string BirthOrientations = "powder_birth_orientations";
    internal const string Spins = "powder_angular_velocities";
    internal static readonly Vector4 Identity = new(0, 0, 0, 1);

    internal static Vector4[] ReadOrientations(Settings state, int count)
    {
        var data = state.TryGetValue(Orientations, out var packed) && packed.VariantType == Variant.Type.PackedVector4Array
            ? packed.AsVector4Array() : Array.Empty<Vector4>();
        if (data.Length == count) return data;
        int previous = data.Length;
        Array.Resize(ref data, count);
        if (previous < count) Array.Fill(data, Identity, previous, count - previous);
        return data;
    }

    internal static Vector3[] ReadSpins(Settings state, int count)
    {
        var data = state.TryGetValue(Spins, out var packed) && packed.VariantType == Variant.Type.PackedVector3Array
            ? packed.AsVector3Array() : Array.Empty<Vector3>();
        if (data.Length != count) Array.Resize(ref data, count);
        return data;
    }

    internal static Vector4[] ReadBirthOrientations(Settings state, int count)
    {
        var data = state.TryGetValue(BirthOrientations, out var packed) && packed.VariantType == Variant.Type.PackedVector4Array
            ? packed.AsVector4Array() : Array.Empty<Vector4>();
        if (data.Length == count) return data;
        var fallback = ReadOrientations(state, count);
        Array.Copy(data, fallback, Math.Min(data.Length, count));
        return fallback;
    }

    internal static Quaternion Orientation(Vector4 value)
    {
        var rotation = new Quaternion(value.X, value.Y, value.Z, value.W);
        return value.IsFinite() && value.LengthSquared() > 1e-10f ? rotation.Normalized() : Quaternion.Identity;
    }

    internal static Vector4 Pack(Quaternion value) => new(value.X, value.Y, value.Z, value.W);
}
