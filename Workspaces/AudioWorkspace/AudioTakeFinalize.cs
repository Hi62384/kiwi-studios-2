using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class AudioTakeFinalize : RefCounted
{
    public const string ROOT="user://audio_workspace/takes"; public const long MAX_BYTES=2L*1024*1024*1024-44; public static string root()=>ROOT;
    public static Settings finalize(Settings capture, RefCounted? job = null)
    {
        using var operations = new AudioTakeFinalizeOperations();
        return operations.finalize(capture,job);
    }

    public static Godot.Collections.Array<Settings> recoverable()
    {
        using var operations = new AudioTakeFinalizeOperations();
        return operations.recoverable(ActorAudioRecorder.active_directories());
    }
}
