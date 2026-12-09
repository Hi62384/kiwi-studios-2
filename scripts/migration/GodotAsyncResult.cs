using Godot;
using System;
using System.Threading.Tasks;

internal partial class GodotAsyncResult : RefCounted
{
    [Signal] public delegate void completedEventHandler(Variant value);

    public static Variant Start(Task<Image?> operation) => StartVariant(Convert(operation));
    public static Variant Start(Task<bool> operation) => StartVariant(Convert(operation));

    private static async Task<Variant> Convert(Task<Image?> operation) => Variant.From(await operation);
    private static async Task<Variant> Convert(Task<bool> operation) => Variant.From(await operation);

    internal static Variant StartVariant(Task<Variant> operation)
    {
        if (operation.IsCompletedSuccessfully)
            return operation.Result;

        var completion = new GodotAsyncResult();
        completion.Finish(operation);
        return Variant.From(new Signal(completion, SignalName.completed));
    }

    private async void Finish(Task<Variant> operation)
    {
        Variant result = default;
        try { result = await operation; }
        catch (Exception error) { GD.PushError(error.ToString()); }
        Callable.From(() => EmitSignal(SignalName.completed, result)).CallDeferred();
    }
}
