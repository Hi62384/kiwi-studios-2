using Godot;
using Settings = Godot.Collections.Dictionary;

[GlobalClass]
public partial class KiwiAudioRecordingPrepare : RefCounted
{
    public const int MAX_PREPARED_FILE_BYTES = 512 * 1024 * 1024;
    public const int RATE = 44100;

    public static string signature(KiwiAudioDocument document)
    {
        using var operations = new AudioRecordingPrepareOperations();
        return operations.signature(document);
    }

    public static Variant _stable_value(Variant value, int depth)
    {
        using var operations = new AudioRecordingPrepareOperations();
        return operations.stable_value(value, depth);
    }

    public static Settings prepare(KiwiAudioDocument document, double start, double end = -1, RefCounted? job = null)
    {
        using var operations = new AudioRecordingPrepareOperations();
        return operations.prepare(document, start, end, job);
    }

    public static KiwiAudioRecordingBacking _new_backing(string directory) => new(directory);
}
