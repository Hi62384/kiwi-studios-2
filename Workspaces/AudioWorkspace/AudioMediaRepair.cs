using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class AudioMediaRepair : RefCounted
{
    
    public static Settings scan(KiwiAudioDocument document)
    {
        using var operations = new AudioMediaRepairOperations();
        return operations.scan(document);
    }

    public static long _actor_index(string label)
    {
        using var operations = new AudioMediaRepairOperations();
        return operations.actor_index(label);
    }

    public static string apply(KiwiAudioEditSession session, KiwiAudioDocument owner, long revision, string source, Settings replacement)
    {
        using var operations = new AudioMediaRepairOperations();
        return operations.apply(session,owner,revision,source,replacement);
    }
}
