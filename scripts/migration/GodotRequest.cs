using Godot;
using System.Threading.Tasks;

internal static class GodotRequest
{
    internal static async Task<Variant> Resolve(Node owner, Variant value)
    {
        if (value.VariantType != Variant.Type.Signal)
            return value;
        var signal = value.AsSignal();
        if (!GodotObject.IsInstanceValid(signal.Owner))
            return default;
        var arguments = await owner.ToSignal(signal.Owner, signal.Name);
        return arguments.Length > 0 ? arguments[0] : default;
    }
}
