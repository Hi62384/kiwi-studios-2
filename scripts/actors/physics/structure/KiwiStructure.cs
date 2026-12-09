using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiStructure : RefCounted
{
    private static readonly StructureDefinitionOperations Operations = new();

    internal static readonly GArray Types = new GArray { "Weld / fixed", "Hinge", "Slider", "Cable / distance", "Spring" };

    internal static readonly GArray Roles = new GArray { "Dynamic element", "Fixed foundation", "Animated support" };

    public static void extend_actor(ActorDefinition d) => Operations.extend_actor(d);

    public static Settings connection(string target, Vector3 pivot, Vector3 target_pivot, int kind) => Operations.connection(target, pivot, target_pivot, kind);
    public static Settings connection(string target) => connection(target, Vector3.Zero, Vector3.Zero, 0);
    public static Settings connection(string target, Vector3 pivot) => connection(target, pivot, Vector3.Zero, 0);
    public static Settings connection(string target, Vector3 pivot, Vector3 target_pivot) => connection(target, pivot, target_pivot, 0);

    public static void assign(WeakRef reference, GArray entries) => Operations.assign(reference, entries);

    public static void commit(RefCounted model, GArray actors, GArray updates, string label) => Operations.commit(model, actors, updates, label);

    public static void set_value(RefCounted model, ActorData actor, string id, string key, Variant value, bool preview) => Operations.set_value(model, actor, id, key, value, preview);
    public static void set_value(RefCounted model, ActorData actor, string id, string key, Variant value) => set_value(model, actor, id, key, value, false);

    public static string connect_actors(RefCounted model, ActorData a, ActorData b, Vector3 point, Transform3D pose_a, Transform3D pose_b, int kind) => Operations.connect_actors(model, a, b, point, pose_a, pose_b, kind);
    public static string connect_actors(RefCounted model, ActorData a, ActorData b, Vector3 point, Transform3D pose_a, Transform3D pose_b) => connect_actors(model, a, b, point, pose_a, pose_b, 0);

    public static void remap_actor(ActorData actor, Settings ids, bool clear_external) => Operations.remap_actor(actor, ids, clear_external);
    public static void remap_actor(ActorData actor, Settings ids) => remap_actor(actor, ids, true);

    public static Godot.Collections.Array<Settings> candidates(GArray actors, Settings bounds, double tolerance) => new(Operations.candidates(actors, bounds, tolerance));
}
