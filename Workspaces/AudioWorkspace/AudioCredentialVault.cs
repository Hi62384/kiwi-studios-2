using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class AudioCredentialVault : RefCounted
{
    public static bool available()
    {
        using var operations = new AudioCredentialVaultOperations();
        return operations.available();
    }

    public static bool valid_id(string id)
    {
        using var operations = new AudioCredentialVaultOperations();
        return operations.valid_id(id);
    }

    public static Settings request(string action, string id, string secret = "", RefCounted? job = null)
    {
        using var operations = new AudioCredentialVaultOperations();
        return operations.request(action, id, secret, job);
    }

    public static string read(string id)
    {
        using var operations = new AudioCredentialVaultOperations();
        return operations.read(id);
    }
}
