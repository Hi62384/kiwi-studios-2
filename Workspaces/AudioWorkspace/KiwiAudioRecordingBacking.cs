using Godot;
using Settings = Godot.Collections.Dictionary;

[GlobalClass]
public partial class KiwiAudioRecordingBacking : RefCounted
{
    public string path { get; set; } = "";
    public Settings info { get; set; } = new();
    public string _directory { get; set; } = "";

    public KiwiAudioRecordingBacking() { }

    public KiwiAudioRecordingBacking(string directory)
    {
        using var operations = new AudioRecordingPrepareOperations();
        operations.initialize_backing(this, directory);
    }

    public bool valid()
    {
        using var operations = new AudioRecordingPrepareOperations();
        return operations.backing_valid(this);
    }

    internal void Release()
    {
        var directory = _directory;
        _directory = "";
        using var operations = new AudioRecordingPrepareOperations();
        operations.release_directory(directory);
    }

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete && _directory.Length != 0) Release();
    }
}
