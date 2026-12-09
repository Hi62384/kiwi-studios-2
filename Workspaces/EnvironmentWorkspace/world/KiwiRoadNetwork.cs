using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class KiwiRoadNetwork : RefCounted
{
    private static readonly RoadNetworkOperations Operations = new();

    public static bool _cancel_requested(Settings state) => WorldGenerationCallbacks.Cancelled(state);

    public static Settings graph(Resource source, Variant cancel, Settings settlement_layout) => Operations.graph(source, WorldGenerationCallbacks.Cancellation(cancel), settlement_layout);
    public static Settings graph(Resource source) => graph(source, default, new Settings());
    public static Settings graph(Resource source, Variant cancel) => graph(source, cancel, new Settings());

    public static Settings _canonical(Settings input) => Operations.canonical(input);

    public static Settings _candidates(GArray paths, Variant cancel) => Operations.candidates(paths, WorldGenerationCallbacks.Cancellation(cancel));

    public static string _node(Settings nodes, Vector3 position, string prefix) => Operations.node(nodes, position, prefix);

    public static Settings generate(Resource source, Variant cancel, KiwiModelDocument? development) => Operations.generate(source, WorldGenerationCallbacks.Cancellation(cancel), development);
    public static Settings generate(Resource source) => generate(source, default, null);
    public static Settings generate(Resource source, Variant cancel) => generate(source, cancel, null);

    public static Settings _populate(KiwiModelDocument document, Resource source, Settings layout, Settings graph_data, Variant cancel) => Operations.populate(document, source, layout, graph_data, WorldGenerationCallbacks.Cancellation(cancel));

    public static Settings _junction_plan(Settings graph_data) => Operations.junction_plan(graph_data);

    public static KiwiModelComponent _item(KiwiModelDocument document, string id, string title, string parent, KiwiModelMesh mesh, Material material, string owner) => (KiwiModelComponent)Operations.item(document, id, title, parent, mesh, material, owner);
    public static KiwiModelComponent _item(KiwiModelDocument document, string id, string title, string parent, KiwiModelMesh mesh, Material material) => _item(document, id, title, parent, mesh, material, "");
}
