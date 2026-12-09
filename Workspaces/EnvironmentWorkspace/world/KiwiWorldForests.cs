using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class KiwiWorldForests : RefCounted
{
    private static readonly WorldForestOperations Operations = new();
    internal static readonly GArray Profiles = new GArray
    {
        "Temperate Forest",
        "Conifer Forest",
        "Tropical Jungle",
        "Alpine Forest",
        "Sparse Woodland",
        "Swamp Forest",
        "Dry Woodland",
        "Custom Forest"
    };
    public static GArray profiles_options() => Profiles.Duplicate();
    internal static readonly Settings Species = new Settings { ["Temperate Forest"] = new GArray
    {
        new GArray { "Tree / Oak", "Tree / Birch" },
        new GArray { "Tree / Maple" },
        new GArray { "Plant / Bush", "Plant / Fern" },
        new GArray { "Plant / Grass", "Plant / Mushroom" }
    }, ["Conifer Forest"] = new GArray
    {
        new GArray { "Tree / Pine", "Tree / Spruce" },
        new GArray { "Tree / Fir" },
        new GArray { "Plant / Fern" },
        new GArray { "Plant / Grass", "Prop / Log" }
    }, ["Tropical Jungle"] = new GArray
    {
        new GArray { "Tree / Tropical", "Tree / Palm" },
        new GArray { "Tree / Tropical" },
        new GArray { "Plant / Fern", "Plant / Bush" },
        new GArray { "Plant / Grass", "Prop / Root" }
    }, ["Alpine Forest"] = new GArray
    {
        new GArray { "Tree / Fir", "Tree / Pine" },
        new GArray { "Tree / Spruce" },
        new GArray { "Plant / Bush" },
        new GArray { "Plant / Grass", "Rock / Granite" }
    }, ["Sparse Woodland"] = new GArray
    {
        new GArray { "Tree / Oak", "Tree / Birch" },
        new GArray { "Tree / Maple" },
        new GArray { "Plant / Bush" },
        new GArray { "Plant / Grass", "Plant / Flower" }
    }, ["Swamp Forest"] = new GArray
    {
        new GArray { "Tree / Mangrove", "Tree / Willow" },
        new GArray { "Tree / Willow" },
        new GArray { "Plant / Reed", "Plant / Fern" },
        new GArray { "Plant / Mushroom", "Prop / Log" }
    }, ["Dry Woodland"] = new GArray
    {
        new GArray { "Tree / Acacia", "Tree / Desert" },
        new GArray { "Tree / Acacia" },
        new GArray { "Plant / Succulent" },
        new GArray { "Rock / Sandstone", "Prop / Stump" }
    }, ["Custom Forest"] = new GArray
    {
        new GArray { "Tree / Oak" },
        new GArray { "Tree / Birch" },
        new GArray { "Plant / Bush" },
        new GArray { "Plant / Grass" }
    } };
    internal static readonly GArray Layers = new GArray { "Canopy", "Subcanopy", "Understory", "Ground" };
    public static GArray layers_options() => Layers.Duplicate();

    public static bool _cancel_requested(Settings state) => WorldGenerationCallbacks.Cancelled(state);

    public static Resource create(Resource source, Vector3 center, string profile) => Operations.create(source, center, profile, Species);
    public static Resource create(Resource source, Vector3 center) => create(source, center, "Temperate Forest");

    public static Settings build(KiwiModelDocument document, Resource source, Settings layout, Settings graph, Variant cancel) => Operations.build(document, source, layout, graph, WorldGenerationCallbacks.Cancellation(cancel));
    public static Settings build(KiwiModelDocument document, Resource source, Settings layout, Settings graph) => build(document, source, layout, graph, default);

    public static KiwiModelComponent _component(Resource source, string key, string title, string parent) => (KiwiModelComponent)Operations.component(source, key, title, parent);

    public static Settings baseline(KiwiEnvironmentScatter rules) => Operations.baseline(rules);

    public static void preserve(KiwiEnvironmentScatter old, KiwiEnvironmentScatter rules, Settings defaults) => Operations.preserve(old, rules, defaults);

    public static Vector2[] _rectangle(Rect2 bounds, Transform3D pose) => Operations.rectangle(bounds, pose);

    public static Vector2[] _polygon(Vector2[] polygon, Transform3D pose) => Operations.polygon(polygon, pose);

    public static GArray _development(Resource source, Settings layout, Settings graph, Transform3D pose, bool sidewalks) => (GArray)Operations.development(source, layout, graph, pose, sidewalks);
    public static GArray _development(Resource source, Settings layout, Settings graph, Transform3D pose) => _development(source, layout, graph, pose, false);
}
