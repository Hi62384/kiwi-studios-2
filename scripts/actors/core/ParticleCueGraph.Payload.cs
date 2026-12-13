using Godot;
using System;

internal sealed partial class ParticleCueGraph
{
    // Four scalar components form a small immutable event value. Unlike
    // Variant references, this payload is safe to keep in historical cues
    // without owning a native resource or an arbitrary mutable dictionary.
    internal enum PayloadType { Number = 1, Boolean = 2, Vector2 = 3, Vector3 = 4, Color = 5, Vector4 = 6 }

    internal readonly record struct SceneEventPayload(PayloadType Type, double X, double Y, double Z, double W)
    {
        internal double Read(int field)
        {
            if (field == 4) return (int)Type;
            int components = Type switch
            {
                PayloadType.Number or PayloadType.Boolean => 1,
                PayloadType.Vector2 => 2,
                PayloadType.Vector3 => 3,
                PayloadType.Color or PayloadType.Vector4 => 4,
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
                case Variant.Type.Float:
                case Variant.Type.Int:
                    double number = value.AsDouble();
                    return double.IsFinite(number) ? new(PayloadType.Number, number, 0, 0, 0) : null;
                case Variant.Type.Bool:
                    return new(PayloadType.Boolean, value.AsBool() ? 1 : 0, 0, 0, 0);
                case Variant.Type.Vector2:
                    var v2 = value.AsVector2();
                    return v2.IsFinite() ? new(PayloadType.Vector2, v2.X, v2.Y, 0, 0) : null;
                case Variant.Type.Vector3:
                    var v3 = value.AsVector3();
                    return v3.IsFinite() ? new(PayloadType.Vector3, v3.X, v3.Y, v3.Z, 0) : null;
                case Variant.Type.Vector4:
                    var v4 = value.AsVector4();
                    return float.IsFinite(v4.X) && float.IsFinite(v4.Y) && float.IsFinite(v4.Z) && float.IsFinite(v4.W)
                        ? new(PayloadType.Vector4, v4.X, v4.Y, v4.Z, v4.W) : null;
                case Variant.Type.Color:
                    var c = value.AsColor();
                    return float.IsFinite(c.R) && float.IsFinite(c.G) && float.IsFinite(c.B) && float.IsFinite(c.A)
                        ? new(PayloadType.Color, c.R, c.G, c.B, c.A) : null;
                default:
                    return null;
            }
        }
    }
}
