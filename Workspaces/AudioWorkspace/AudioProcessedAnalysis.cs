using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class AudioProcessedAnalysis : RefCounted
{
    public const double MAX_SECONDS = 300;
    public const int MAX_CACHE_ENTRIES = 32;
    private static readonly object Gate = new();
    private static Settings? _cache;
    private static Godot.Mutex? _mutex;

    public static Settings rms(KiwiAudioDocument document, string id, RefCounted? job = null)
    {
        Settings cache;
        Godot.Mutex mutex;
        lock (Gate)
        {
            cache = _cache ??= new();
            mutex = _mutex ??= new();
        }
        using var operations = new AudioProcessedAnalysisOperations();
        return operations.rms(document, id, job, cache, mutex);
    }

    public static Settings alignment(KiwiAudioDocument document, GArray ids, RefCounted? job = null)
    {
        using var operations = new AudioProcessedAnalysisOperations();
        return operations.alignment(document, ids, job);
    }

    internal static void ClearResources()
    {
        lock (Gate)
        {
            _cache?.Dispose();
            _cache = null;
            _mutex?.Dispose();
            _mutex = null;
        }
    }
}
