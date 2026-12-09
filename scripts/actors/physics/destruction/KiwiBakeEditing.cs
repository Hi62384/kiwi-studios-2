using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiBakeEditing : RefCounted
{
    private static readonly BakeEditingOperations Operations = new();

    public static string prefix_signature(RefCounted model, double time) => Operations.prefix_signature(model, time);

    public static Settings group_cache(ActorData actor) => Operations.group_cache(actor);

    public static Settings remap_frame(Settings frame, Settings ids, Transform3D offset) => Operations.remap_frame(frame, ids, offset);

    public static string remap_id(string id, Settings ids) => Operations.remap_id(id, ids);

    public static string portable_signature(ActorData actor) => Operations.portable_signature(actor);

    public static Settings portable_scene(ActorTimelineEditor editor) => Operations.portable_scene(editor);

    public static double portable_time(Settings bake, ActorClip clip, double time) => Operations.portable_time(bake, clip, time);

    public static double current_time(Settings bake, ActorClip clip, double time) => Operations.current_time(bake, clip, time);

    public static Settings portable_state(Settings state, Settings bake, ActorClip clip, Transform3D offset) => Operations.portable_state(state, bake, clip, offset);
}
