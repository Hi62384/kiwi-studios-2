using Godot;

[GlobalClass]
public partial class KiwiImageWarpBrush : RefCounted
{
    public static bool stroke(KiwiImageWarpData data, Vector2 extent, Vector2 from, Vector2 to,
        double diameter, double strength, double hardness, string kind, double elapsed)
    {
        using var brush = new ImageWarpOperations();
        return brush.stroke(data, extent, from, to, diameter, strength, hardness, kind, elapsed);
    }

    public static bool stroke(KiwiImageWarpData data, Vector2 extent, Vector2 from, Vector2 to,
        double diameter, double strength, double hardness, string kind) =>
        stroke(data, extent, from, to, diameter, strength, hardness, kind, 1);

    public static void _dab(KiwiImageWarpData data, Vector2 extent, Vector2 center, Vector2 movement,
        double radius, double strength, double hardness, string kind, double elapsed)
    {
        using var brush = new ImageWarpOperations();
        brush.dab(data, extent, center, movement, radius, strength, hardness, kind, elapsed);
    }
}
