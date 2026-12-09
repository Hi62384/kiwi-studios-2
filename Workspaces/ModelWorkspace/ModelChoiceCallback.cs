using Godot;
using GArray = Godot.Collections.Array;

internal partial class ModelChoiceCallback : RefCounted
{
    internal Variant callback { get; set; }

    public void invoke(Variant value)
    {
        using var args = new GArray { value };
        EngineVariantDispatch.InvokeCallable(callback, args);
    }

    public void invoke_no_args()
    {
        using var args = new GArray();
        EngineVariantDispatch.InvokeCallable(callback, args);
    }

    public void release() => callback = default;
}
