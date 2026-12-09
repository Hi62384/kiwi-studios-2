using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class ImageValues : RefCounted
{
    public static string[] operation_types() => (string[])Types.Clone();

    internal static readonly string[] Types = { "add", "multiply", "subtract", "divide", "power", "snap", "clamp", "lerp", "minimum", "maximum", "absolute", "invert", "smoothstep" };

    public static Settings new_operation(string kind)
    {
        using var operations = new ImageValueOperations();
        return operations.new_operation(kind);
    }

    public static Vector4 operand_value(Settings operand, Vector4 pixel)
    {
        using var operations = new ImageValueOperations();
        return operations.operand_value(operand, pixel);
    }

    public static string operand_code(Settings operand)
    {
        using var operations = new ImageValueOperations();
        return operations.operand_code(operand);
    }

    public static string operation_code(Settings op)
    {
        using var operations = new ImageValueOperations();
        return operations.operation_code(op);
    }

    public static Vector4 evaluate_operation(Vector4 pixel, Settings op)
    {
        using var operations = new ImageValueOperations();
        return operations.evaluate_operation(pixel, op);
    }

    public static GArray operations(KiwiImageLayer layer)
    {
        using var operations = new ImageValueOperations();
        return operations.operations(layer);
    }

    public static string expression(string kind, double amount)
    {
        using var operations = new ImageValueOperations();
        return operations.expression(kind, amount);
    }

    public static string shader_code(KiwiImageLayer layer)
    {
        using var operations = new ImageValueOperations();
        return operations.shader_code(layer);
    }

    public static Vector3 evaluate(Vector3 value, GArray ops)
    {
        using var operations = new ImageValueOperations();
        return operations.evaluate(value, ops);
    }

    public static Vector4 evaluate_rgba(Vector4 value, GArray ops)
    {
        using var operations = new ImageValueOperations();
        return operations.evaluate_rgba(value, ops);
    }

    public static Vector3 _legacy_evaluate(Vector3 value, GArray ops)
    {
        using var operations = new ImageValueOperations();
        return operations.legacy_evaluate(value, ops);
    }

    public static Color inverse_color(Color color, KiwiImageLayer layer)
    {
        using var operations = new ImageValueOperations();
        return operations.inverse_color(color, layer);
    }

}
