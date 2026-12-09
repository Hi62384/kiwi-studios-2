using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class KiwiRoadEditing : RefCounted
{
    private static readonly RoadEditingOperations Operations = new();

    public static Settings reverse(Resource source, int index) => Operations.reverse(source, index);

    public static Settings remove_point(Resource source, int index, int point) => Operations.remove_point(source, index, point);

    public static Settings split(Resource source, int index, int point) => Operations.split(source, index, point);
    public static Settings split(Resource source, int index) => split(source, index, -1);

    public static Settings join(Resource source, int index, int other) => Operations.join(source, index, other);

    public static void _cleanup(Resource source) => Operations.cleanup(source);

    public static Settings _result(Resource source, int index) => Operations.result(source, index);

    public static Settings _error(string message) => Operations.error(message);
}
