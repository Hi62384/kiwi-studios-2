using Godot;
using System.Threading.Tasks;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

[GlobalClass]
public partial class KiwiPhysicsMeshSnapshot : RefCounted
{
    internal const int MaxVertices = 150000;
    private static readonly PhysicsMeshSnapshotOperations Operations = new();

    public static Settings capture(ActorTimelineEditor editor, ActorData actor) => capture(editor, actor, false);
    public static Settings capture(ActorTimelineEditor editor, ActorData actor, bool deposits_only) => Operations.capture(editor, actor, deposits_only);

    public static Variant prompt(Node owner, RefCounted model, ActorData actor) => prompt(owner, model, actor, false);
    public static Variant prompt(Node owner, RefCounted model, ActorData actor, bool deposits_only) =>
        GodotAsyncResult.StartVariant(Prompt(owner, model, actor, deposits_only, false));

    internal static Variant PromptBulk(Node owner, RefCounted model, ActorData actor) =>
        GodotAsyncResult.StartVariant(Prompt(owner, model, actor, false, true));

    internal static Settings CaptureBulk(ActorTimelineEditor editor, ActorData actor)
    {
        var clip = editor.model.clip_for_actor_id(actor.id);
        if (clip != null && editor._runtime_for_clip(clip.id) is KiwiPowderRuntime powder &&
            powder.IsVisibleInTree() && powder.Bulk.Snapshot() is { } surface)
            return new Settings { ["mesh"] = surface, ["error"] = "" };
        return new Settings { ["error"] = "Choose a continuous bulk rendering mode and seek to a visible surface under 150,000 vertices." };
    }

    private static async Task<Variant> Prompt(Node owner, RefCounted model, ActorData actor, bool depositsOnly, bool bulkOnly)
    {
        var result = bulkOnly ? CaptureSelectedBulk(owner, model, actor) : Operations.prompt_prepare(owner, model, actor, depositsOnly);
        if (result.GetValueOrDefault("missing", false).AsBool()) return default;
        if (result["error"].AsString().Length == 0)
        {
            var request = ActorProjectResourceSaveDialog.pick(owner, "Save evaluated mesh", actor.display_name + " Mesh",
                "tres", false, new[] { "tres" }, result["mesh"]);
            var destination = (await GodotRequest.Resolve(owner, request)).AsGodotDictionary();
            if (!GodotObject.IsInstanceValid(owner)) return default;
            result = Operations.prompt_finish(result, destination);
            if (result.GetValueOrDefault("done", false).AsBool()) return default;
        }
        Operations.show_error(owner, result["error"].AsString());
        return default;
    }

    private static Settings CaptureSelectedBulk(Node owner, RefCounted model, ActorData actor)
    {
        foreach (var node in owner.GetTree().GetNodesInGroup("actor_timeline_editors"))
            if (node is ActorTimelineEditor editor && editor.model == model) return CaptureBulk(editor, actor);
        return new Settings { ["missing"] = true };
    }
}

