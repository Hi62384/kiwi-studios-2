using Godot;
using Settings = Godot.Collections.Dictionary;

[GlobalClass]
public partial class KiwiModelSourceLink : RefCounted
{
    internal static ModelSourceLink Operations =>
        (ModelSourceLink)((MigrationBootstrap)Engine.GetSingleton("KiwiNativeServices")).service("model_source_link");

    public static string _path(string path) => Operations._path(path);
    public static void invalidate(string path) => Operations.invalidate(path);
    public static Resource? load_resource(string path) => Operations.load_resource(path);
    public static Resource? resolved_resource(string path) => Operations.resolved_resource(path);
    public static bool register_actor(ActorData actor) => register_actor(actor, null);
    public static bool register_actor(ActorData actor, Node? runtime) => Operations.register_actor(actor, runtime);
    public static ActorData? _actor(Settings entry) => Operations._actor(entry) as ActorData;
    public static bool refresh(ActorData actor, string path) => Operations.refresh(actor, path);
    public static Settings _mapped_structure(Settings settings, Settings mapping) => Operations._mapped_structure(settings, mapping);
    public static Variant _reconcile(ActorData actor, Variant old, Variant next, Variant current, string[] path) =>
        Operations._reconcile(actor, old, next, current, path);
    public static bool _same(Variant one, Variant two) => Operations._same(one, two);
}
