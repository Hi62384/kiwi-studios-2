using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiAudioProvider : RefCounted
{
    public static readonly string[] TASKS = { "sound_effect", "music", "speech", "transform", "extend", "variation", "restore" };
    public virtual Settings descriptor()
    {
        using var operations = new AudioProviderContractOperations();
        return operations.descriptor();
    }

    public virtual Settings estimate(Settings request)
    {
        using var operations = new AudioProviderContractOperations();
        return operations.estimate();
    }

    public Settings generate(Settings request, string credential) => generate(request, credential, null);

    public virtual Settings generate(Settings request, string credential, RefCounted? job)
    {
        using var operations = new AudioProviderContractOperations();
        return operations.generate();
    }

    public virtual void cancel(string request_id) { }
}
