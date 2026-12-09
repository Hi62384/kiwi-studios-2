using Godot;

public partial class KiwiWorldSpatialIndex : WorldSpatialIndex
{
    public static new Rect2 polygon_bounds(Vector2[] polygon)
    {
        using var index = new WorldSpatialIndex();
        return index.polygon_bounds(polygon);
    }
}
