using Godot;
using System.Collections.Generic;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

[GlobalClass]
public partial class WorldRecipes : RefCounted
{
    internal static readonly Settings Pending = new();
    private static readonly string[] Names =
    {
        "Modern City", "Suburban Town", "Rural Countryside", "Medieval Village",
        "Mountain Region", "Tropical Island", "Fantasy World",
    };

    public static string[] names() => (string[])Names.Clone();

    private static Settings Presets => BuildingStyles.Presets;

    private static Settings Species => KiwiWorldForests.Species;

    public static bool empty(Resource? source)
    {
        using var operations = new WorldRecipeOperations();
        return operations.empty(source);
    }

    public static Settings configure(Resource source, string name)
    {
        using var operations = new WorldRecipeOperations();
        return operations.configure(source, name, Presets, Species);
    }

    public static bool _has_cancel(KiwiModelSession session) => session._pending_source_valid();

    public static void _clear_cancel(KiwiModelSession session, Settings state)
    {
        if (session.pending_source_cancel.AsCallable().Equals(state["cancel_callback"].AsCallable()))
            session.pending_source_cancel = default;
    }

    public static void cancel(KiwiModelSession session)
    {
        using var operations = new WorldRecipeOperations();
        operations.cancel(session, Pending);
    }

    public static Variant flush(KiwiModelSession session) => GodotAsyncResult.Start(Flush(session));

    internal static async Task<bool> Flush(KiwiModelSession session)
    {
        var tree = (SceneTree)Engine.GetMainLoop();
        long key = unchecked((long)session.GetInstanceId());
        bool success = true;
        while (Pending.TryGetValue(key, out var entry))
        {
            var state = entry.AsGodotDictionary();
            do
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            while (!state.GetValueOrDefault("finished", false).AsBool() && Pending.ContainsKey(key));
            success &= state.GetValueOrDefault("success", false).AsBool();
        }
        return success;
    }

    public static Variant request(Control workspace, string id, string name) =>
        GodotAsyncResult.Start(Request(workspace, id, name));

    private static async Task<bool> Request(Control workspace, string id, string name)
    {
        using var operations = new WorldRecipeOperations();
        var session = workspace.Get("session").As<KiwiEnvironmentSession>();
        if (session == null || !operations.can_start(workspace, session, Pending) ||
            !await WorldEdit.Flush(session) || !operations.same_workspace(workspace, session))
            return false;

        var weak = WeakRef(session)!;
        var callback = Callable.From(() =>
        {
            if (weak.GetRef().As<KiwiModelSession>() is KiwiModelSession owner)
                cancel(owner);
        });
        var state = operations.begin_recipe(workspace, session, id, name, Pending, new Settings { ["callback"] = callback },
            Presets, Species);
        if (state.Count == 0)
            return false;

        var tree = (SceneTree)Engine.GetMainLoop();
        while (!state["finished"].AsBool())
        {
            operations.poll_recipe(IsInstanceValid(workspace) ? workspace : null, session, state, Pending);
            if (!state["finished"].AsBool())
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        }
        return state["success"].AsBool();
    }
}
