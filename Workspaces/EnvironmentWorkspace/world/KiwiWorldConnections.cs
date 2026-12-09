using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class KiwiWorldConnections : RefCounted
{
    private static readonly WorldConnectionOperations Operations = new();

    public static bool _cancel_requested(Settings state) => WorldGenerationCallbacks.Cancelled(state);

    public static Settings augment(Resource source, Settings nodes, GArray roads, Variant cancel) => Operations.augment(source, nodes, roads, WorldGenerationCallbacks.Cancellation(cancel));
    public static Settings augment(Resource source, Settings nodes, GArray roads) => augment(source, nodes, roads, default);

    public static Settings _parts(Resource source, Settings pair, Vector3[] path, Settings profile, Variant cancel) => Operations.parts(source, pair, path, profile, WorldGenerationCallbacks.Cancellation(cancel));

    public static string _root(Settings groups, string id) => Operations.root(groups, id);

    public static void _union(Settings groups, string a, string b) => Operations.union(groups, a, b);

    public static Resource make_editable(Resource source, Settings connection) => Operations.make_editable(source, connection);
}
