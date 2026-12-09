using Godot;
using System;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

[GlobalClass]
public partial class WorldEdit : RefCounted
{
    internal static readonly Settings Pending = new();

    public static void _invoke_cancel(Settings state)
    {
        using var arguments = new Godot.Collections.Array();
        if (state.TryGetValue("callback", out var callback))
            EngineVariantDispatch.InvokeCallable(callback, arguments);
    }

    public static Resource? source(KiwiEnvironmentSession session, string id)
    {
        using var operations = new WorldEditOperations();
        return operations.source(session, id, Pending);
    }

    public static void cancel(KiwiModelSession session)
    {
        using var operations = new WorldEditOperations();
        operations.cancel(session, Pending);
    }

    public static Variant request(KiwiEnvironmentSession session, string id, Resource authored) =>
        request(session, id, authored, "Edit world");

    public static Variant request(KiwiEnvironmentSession session, string id, Resource authored, string label) =>
        GodotAsyncResult.StartVariant(Request(session, id, authored, label));

    internal static async Task<Variant> Request(KiwiEnvironmentSession session, string id, Resource authored, string label)
    {
        using var operations = new WorldEditOperations();
        long sessionKey = unchecked((long)session.GetInstanceId());
        var weak = new WeakReference<KiwiEnvironmentSession>(session);
        var callback = Callable.From(() =>
        {
            if (weak.TryGetTarget(out var owner) && IsInstanceValid(owner))
                cancel(owner);
        });
        var state = operations.begin_request(session, id, authored, label, Pending, new Settings { ["callback"] = callback });
        if (state.TryGetValue("done", out var done) && done.AsBool())
            return state["result"];
        var tree = (SceneTree)Engine.GetMainLoop();
        var job = state["job"].As<WorldGenerationJob>();
        while (!job.complete())
        {
            if (!IsInstanceValid(session)) job.cancel();
            else if (!job.cancelled()) operations.poll(session, state);
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        }
        if (!IsInstanceValid(session))
        {
            job.collect();
            if (Pending.TryGetValue(sessionKey, out var entry) &&
                entry.AsGodotDictionary()["job"].AsGodotObject() == job)
                Pending.Remove(sessionKey);
            return new Settings { ["errors"] = System.Array.Empty<string>(), ["warnings"] = System.Array.Empty<string>(), ["cancelled"] = true };
        }
        return operations.finish(session, state, Pending);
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
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            success &= state["success"].AsBool();
        }
        return success;
    }
}
