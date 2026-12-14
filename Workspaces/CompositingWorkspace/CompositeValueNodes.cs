using Godot;
using System;
using Settings = Godot.Collections.Dictionary;

internal static class CompositeValueNodes
{
    internal const string Scalar = "Scalar Value", Integer = "Integer Value", Boolean = "Boolean Value",
        ColorValue = "Color Value", Vector2Value = "Vector2 Value", Vector3Value = "Vector3 Value",
        TransformValue = "Transform Value", ResourceValue = "Resource Reference", SelectImage = "Select Image";

    internal static readonly string[] Names =
        [Scalar, Integer, Boolean, ColorValue, Vector2Value, Vector3Value, TransformValue, ResourceValue, SelectImage];

    internal static string Type(string kind) => kind switch
    {
        Scalar => "scalar", Integer => "integer", Boolean => "boolean", ColorValue => "color",
        Vector2Value => "vector2", Vector3Value => "vector3", TransformValue => "transform",
        ResourceValue => "resource", _ => ""
    };

    internal static string InputType(string kind, string port) => (kind, port) switch
    {
        ("Solid Color", "tint") => "color",
        ("Solid Color", "rgb") => "vector3",
        ("Merge", "opacity") => "scalar",
        ("Blur", "radius") => "integer",
        ("Motion Blur", "exposure_seconds" or "shutter_center") => "scalar",
        ("Motion Blur", "samples") => "integer",
        ("Image Source", "resource") => "resource",
        (CompositeWarpNodes.Reframe, "offset") => "vector2",
        (CompositeWarpNodes.Reframe, "transform") => "transform",
        (SelectImage, "condition") => "boolean",
        (SelectImage, "when_true" or "when_false") => "image",
        _ => ""
    };

    internal static string[] InputNames(string kind) => kind switch
    {
        "Solid Color" => ["tint", "rgb"],
        "Merge" => ["opacity"],
        "Blur" => ["radius"],
        "Motion Blur" => ["exposure_seconds", "shutter_center", "samples"],
        "Image Source" => ["resource"],
        CompositeWarpNodes.Reframe => ["offset", "transform"],
        SelectImage => ["condition", "when_true", "when_false"],
        _ => []
    };

    internal static CompositeBuffer? Evaluate(string kind, Settings settings, double time)
    {
        string type = Type(kind);
        if (type.Length == 0) return null;
        Variant Read(string key, Variant fallback) => settings.GetValueOrDefault(key, fallback);
        float Number(string key, float fallback = 0)
        {
            float number = Read(key, fallback).AsSingle();
            return float.IsFinite(number) ? number : fallback;
        }

        Variant value = kind switch
        {
            Scalar => Number("value"),
            Integer => Read("value", 0).AsInt32(),
            Boolean => Read("value", false).AsBool(),
            ColorValue => Read("value", Colors.White).AsColor(),
            Vector2Value => new Vector2(Number("x"), Number("y")),
            Vector3Value => new Vector3(Number("x"), Number("y"), Number("z")),
            TransformValue => new Transform2D(Mathf.DegToRad(Number("rotation")),
                new Vector2(Number("scale_x", 1), Number("scale_y", 1)), 0, new Vector2(Number("x"), Number("y"))),
            ResourceValue => Read("value", "").AsString(),
            _ => default
        };
        return new CompositeBuffer
        {
            ValueType = type, Value = value, channel_layout = type, color_space = "data",
            coordinate_domain = "value", frame_time = time
        };
    }

    internal static string Describe(CompositeBuffer signal)
    {
        string value = signal.ValueType == "resource" && signal.Value.AsString().Length == 0
            ? "Unassigned" : signal.Value.ToString();
        return signal.ValueType.Capitalize() + " · " + value;
    }
}
