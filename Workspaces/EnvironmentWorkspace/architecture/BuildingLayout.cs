using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class BuildingLayout : RefCounted
{
    private static readonly BuildingLayoutOperations Operations = new();

    public static Settings generate(Resource authored, int room_count, double corridor_width, string[] types, float[] weights) => Operations.generate(authored, room_count, corridor_width, types, weights);
    public static Settings generate(Resource authored) => generate(authored, 5, 1.2, System.Array.Empty<string>(), System.Array.Empty<float>());
    public static Settings generate(Resource authored, int room_count) => generate(authored, room_count, 1.2, System.Array.Empty<string>(), System.Array.Empty<float>());
    public static Settings generate(Resource authored, int room_count, double corridor_width) => generate(authored, room_count, corridor_width, System.Array.Empty<string>(), System.Array.Empty<float>());
    public static Settings generate(Resource authored, int room_count, double corridor_width, string[] types) => generate(authored, room_count, corridor_width, types, System.Array.Empty<float>());

    public static bool _rectangle(Vector2[] polygon, Rect2 bounds) => Operations.rectangle(polygon, bounds);

    public static Vector2[] _polygon(Rect2 rect) => Operations.polygon(rect);

    public static Settings connectivity(Resource source) => Operations.connectivity(source);

    public static Vector2[] stair_endpoints(Settings stair) => Operations.stair_endpoints(stair);

    public static string _region(Settings floor, Vector2 point, Resource source) => Operations.region(floor, point, source);
}
