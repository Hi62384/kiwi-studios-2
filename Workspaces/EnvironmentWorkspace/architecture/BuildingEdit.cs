using Godot;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

[GlobalClass]
public partial class BuildingEdit : RefCounted
{
    private static BuildingEditOperations Operations =>
        (BuildingEditOperations)((MigrationBootstrap)Engine.GetSingleton("KiwiNativeServices")).service("building_edit");

    public static Resource? source(KiwiModelSession session, string id) => Operations.source(session, id);

    public static void cancel(KiwiModelSession session) => Operations.cancel(session);

    public static Variant request(KiwiModelSession session, string id, Resource authored, string label) =>
        GodotAsyncResult.StartVariant(Request(session, id, authored, label));

    internal static async Task<Variant> Request(KiwiModelSession session, string id, Resource authored, string label)
    {
        var operations = Operations;
        var state = operations.start(session, id, authored, label);
        if (state.TryGetValue("result", out var result))
            return result;

        var tree = (SceneTree)Engine.GetMainLoop();
        while (!operations.poll(session, state))
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        return operations.finish(session, state);
    }

    public static Variant flush(KiwiModelSession session) => GodotAsyncResult.Start(Flush(session));

    internal static async Task<bool> Flush(KiwiModelSession session)
    {
        var tree = (SceneTree)Engine.GetMainLoop();
        var operations = Operations;
        bool success = true;
        while (true)
        {
            var state = operations.pending(session);
            if (state.Count == 0)
                return success;
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            success &= state["success"].AsBool();
        }
    }
}
