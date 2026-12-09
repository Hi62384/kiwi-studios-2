using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class KiwiWorldProps : RefCounted
{
    private static readonly WorldPropOperations Operations = new();
    internal static readonly GArray Modes = new GArray { "Roadside", "Region", "Clusters", "Grid", "Anchors" };
    public static GArray modes_options() => Modes.Duplicate();

    public static bool _cancel_requested(Settings state) => WorldGenerationCallbacks.Cancelled(state);

    public static Resource create(Resource source, Variant model, string mode) => Operations.create(source, model, mode);
    public static Resource create(Resource source, Variant model) => create(source, model, "Roadside");

    public static Settings build(KiwiModelDocument document, Resource source, Settings layout, Settings graph, Variant cancel) => Operations.build(document, source, layout, graph, WorldGenerationCallbacks.Cancellation(cancel));
    public static Settings build(KiwiModelDocument document, Resource source, Settings layout, Settings graph) => build(document, source, layout, graph, default);

    public static Settings _anchors(Settings rule, Settings graph, Variant cancel) => Operations.anchors(rule, graph, WorldGenerationCallbacks.Cancellation(cancel));
}
