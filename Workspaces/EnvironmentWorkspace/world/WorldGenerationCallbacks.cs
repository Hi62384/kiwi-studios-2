using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

internal static class WorldGenerationCallbacks
{
    internal static Settings Cancellation(Variant callback) => new()
    {
        ["enabled"] = EngineVariantDispatch.CallableValid(callback),
        ["callback"] = callback,
    };

    internal static bool Cancelled(Settings state) =>
        state.TryGetValue("enabled", out var enabled) && enabled.AsBool()
        && state.TryGetValue("callback", out var callback)
        && EngineVariantDispatch.InvokeCallable(callback, new GArray()).AsBool();
}
