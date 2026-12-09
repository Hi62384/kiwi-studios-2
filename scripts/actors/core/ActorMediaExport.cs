using Godot;
using System.Threading.Tasks;

[GlobalClass]
public partial class ActorMediaExport : RefCounted
{
    public static Variant write_async(Node owner, Variant value, string path, ActorProperty property) =>
        GodotAsyncResult.Start(WriteAsync(value, path, property));

    internal static Task<bool> WriteAsync(Variant value, string path, ActorProperty property) =>
        Task.Run(() => write(value, path, property));

    public static string[] formats(ActorProperty property, Variant value)
    {
        using var operations = new ActorMediaExportOperations();
        return operations.formats(property, value);
    }

    public static bool write(Variant value, string path, ActorProperty property)
    {
        using var operations = new ActorMediaExportOperations();
        return operations.write(value, path, property);
    }
}
