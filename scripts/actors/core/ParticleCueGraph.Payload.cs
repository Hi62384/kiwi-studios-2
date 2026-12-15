using Godot;
using System;

internal sealed partial class ParticleCueGraph
{
    // Common payloads remain inline. Transforms and references keep
    // immutable managed snapshots. No historical cue owns a native resource
    // or an arbitrary mutable Variant dictionary.
    internal enum PayloadType
    {
        Number = 1, Boolean = 2, Vector2 = 3, Vector3 = 4, Color = 5, Vector4 = 6,
        Transform2D = 7, Transform3D = 8, Quaternion = 9, ResourceReference = 10
    }

    internal const int MaximumEventReferenceLength = 384;

    private static string ResourceIdentity(string path)
    {
        if (path.Length == 0 || path.Length > MaximumEventReferenceLength || path.Contains("::", StringComparison.Ordinal)) return "";
        string identity = ParticleLinkedSubgraph.Identity(path);
        if (identity.Length == 0 || identity.StartsWith("uid://", StringComparison.Ordinal)) return "";
        identity = ProjectAssetReference.Encode(identity, ProjectAssetReference.Root());
        if (!ProjectAssetReference.IsProjectRelative(identity))
        {
            string userRoot = ProjectAssetReference.Normalize("user://").TrimEnd('/') + "/";
            identity = identity.StartsWith(userRoot, ProjectAssetReference.Comparison)
                ? "user://" + identity[userRoot.Length..] : ProjectSettings.LocalizePath(identity);
        }
        return identity.Length <= MaximumEventReferenceLength ? identity : "";
    }

    internal sealed record TransformFields(Transform3D Matrix, bool TwoDimensional)
    {
        internal const int FirstField = 5, LastField = 16;

        internal double Read(int field)
        {
            if (field is < FirstField or > LastField) return double.NaN;
            int column = (field-FirstField)/3, component = (field-FirstField)%3;
            // Do not fabricate a 2D Z coordinate or a third basis axis.
            if (TwoDimensional && (component == 2 || column == 3)) return double.NaN;
            Vector3 value = column switch
            {
                0 => Matrix.Origin, 1 => Matrix.Basis.X, 2 => Matrix.Basis.Y, _ => Matrix.Basis.Z
            };
            float number = value[component];
            return float.IsFinite(number) ? number : double.NaN;
        }
    }

    internal readonly record struct SceneEventPayload(PayloadType Type, double X, double Y, double Z, double W,
        TransformFields? Transform = null, string? ResourceId = null)
    {
        internal double Read(int field)
        {
            if (field == 4) return (int)Type;
            if (field >= TransformFields.FirstField)
                return Type is PayloadType.Transform2D or PayloadType.Transform3D
                    ? Transform?.Read(field) ?? double.NaN : double.NaN;
            int components = Type switch
            {
                PayloadType.Number or PayloadType.Boolean => 1,
                PayloadType.Vector2 => 2,
                PayloadType.Vector3 => 3,
                PayloadType.Color or PayloadType.Vector4 or PayloadType.Quaternion => 4,
                _ => 0
            };
            if (field < 0 || field >= components) return double.NaN;
            double value = field switch { 0 => X, 1 => Y, 2 => Z, _ => W };
            return double.IsFinite(value) ? value : double.NaN;
        }

        internal static SceneEventPayload? From(Variant value)
        {
            switch (value.VariantType)
            {
                case Variant.Type.Object when value.AsGodotObject() is Resource resource:
                    string identity = ResourceIdentity(resource.ResourcePath);
                    return identity.Length == 0 ? null : new(PayloadType.ResourceReference, 0, 0, 0, 0, ResourceId: identity);
                case Variant.Type.Float:
                case Variant.Type.Int:
                    double number = value.AsDouble();
                    return double.IsFinite(number) ? new(PayloadType.Number, number, 0, 0, 0) : null;
                case Variant.Type.Bool:
                    return new(PayloadType.Boolean, value.AsBool() ? 1 : 0, 0, 0, 0);
                case Variant.Type.Vector2:
                    var v2 = value.AsVector2();
                    return v2.IsFinite() ? new(PayloadType.Vector2, v2.X, v2.Y, 0, 0) : null;
                case Variant.Type.Vector2I:
                    var grid2 = value.AsVector2I();
                    return new(PayloadType.Vector2, grid2.X, grid2.Y, 0, 0);
                case Variant.Type.Vector3:
                    var v3 = value.AsVector3();
                    return v3.IsFinite() ? new(PayloadType.Vector3, v3.X, v3.Y, v3.Z, 0) : null;
                case Variant.Type.Vector3I:
                    var grid3 = value.AsVector3I();
                    return new(PayloadType.Vector3, grid3.X, grid3.Y, grid3.Z, 0);
                case Variant.Type.Vector4:
                    var v4 = value.AsVector4();
                    return float.IsFinite(v4.X) && float.IsFinite(v4.Y) && float.IsFinite(v4.Z) && float.IsFinite(v4.W)
                        ? new(PayloadType.Vector4, v4.X, v4.Y, v4.Z, v4.W) : null;
                case Variant.Type.Vector4I:
                    var grid4 = value.AsVector4I();
                    return new(PayloadType.Vector4, grid4.X, grid4.Y, grid4.Z, grid4.W);
                case Variant.Type.Quaternion:
                    var rotation = value.AsQuaternion();
                    return rotation.IsFinite()
                        ? new(PayloadType.Quaternion, rotation.X, rotation.Y, rotation.Z, rotation.W) : null;
                case Variant.Type.Color:
                    var c = value.AsColor();
                    return float.IsFinite(c.R) && float.IsFinite(c.G) && float.IsFinite(c.B) && float.IsFinite(c.A)
                        ? new(PayloadType.Color, c.R, c.G, c.B, c.A) : null;
                case Variant.Type.Transform2D:
                    var matrix2 = value.AsTransform2D();
                    if (!matrix2.Origin.IsFinite() || !matrix2.X.IsFinite() || !matrix2.Y.IsFinite()) return null;
                    var expanded = new Transform3D(
                        new Basis(new Vector3(matrix2.X.X,matrix2.X.Y,0),
                            new Vector3(matrix2.Y.X,matrix2.Y.Y,0),Vector3.Back),
                        new Vector3(matrix2.Origin.X,matrix2.Origin.Y,0));
                    return new(PayloadType.Transform2D,0,0,0,0,new TransformFields(expanded,true));
                case Variant.Type.Transform3D:
                    var matrix3 = value.AsTransform3D();
                    return matrix3.IsFinite()
                        ? new(PayloadType.Transform3D,0,0,0,0,new TransformFields(matrix3,false)) : null;
                default:
                    return null;
            }
        }
    }
}
