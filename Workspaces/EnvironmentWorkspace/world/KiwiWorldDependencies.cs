using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class KiwiWorldDependencies : RefCounted
{
    private static readonly WorldDependencyOperations Operations = new();

    public static Settings state(Control workspace) => Operations.state(workspace);

    public static void suspend(Control workspace) => Operations.suspend(workspace);

    public static void poll(Control workspace) => Operations.poll(workspace);

    public static void _update(Control workspace, KiwiEnvironmentSession session, string id, Resource desired, long key) => Operations.update(workspace, session, id, desired, key);

    public static long _cost(Settings snapshot) => Operations.cost(snapshot);

    public static void _invoke_callback(Settings callbacks, string key) => EngineVariantDispatch.InvokeCallable(callbacks[key], new GArray());
}
