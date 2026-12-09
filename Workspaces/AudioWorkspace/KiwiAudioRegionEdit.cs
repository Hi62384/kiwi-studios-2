using Godot;
using Settings = Godot.Collections.Dictionary;

[GlobalClass]
public partial class KiwiAudioRegionEdit : RefCounted
{
    public const int MAX_WORKING_BYTES = 32 * 1024 * 1024;
    public const double EPSILON = .000000001;
    public static readonly string[] OPERATIONS =
    {
        "copy", "cut", "paste", "trim", "silence", "amplify", "normalize", "reverse",
        "fade_in", "fade_out", "repair", "invert", "mono", "time_stretch", "pitch_shift", "set_amplitude"
    };

    public static Settings prepare(ActorClip? clip, ActorData? actor, AudioStream? stream, string operation,
        Vector2I selection, int rate, double amount = 0, int channel = -1, Vector2[]? clipboard = null,
        int clipboard_rate = 0, RefCounted? job = null)
    {
        using var operations = new AudioRegionEditOperations();
        return operations.prepare(clip, actor, stream, operation, selection, rate, amount, channel,
            clipboard ?? System.Array.Empty<Vector2>(), clipboard_rate, job);
    }

    public static string unsupported_reason(ActorClip clip, ActorData actor, string operation)
    {
        using var operations = new AudioRegionEditOperations();
        return operations.unsupported_reason(clip, actor, operation);
    }

    public static Settings apply(KiwiAudioEditSession session, Settings result)
    {
        using var operations = new AudioRegionEditOperations();
        return operations.apply(session, result);
    }

    public static Settings _piece(ActorData actor, ActorClip clip, double at, double offset, double duration)
    {
        using var operations = new AudioRegionEditOperations();
        return operations.piece(actor, clip, at, offset, duration);
    }

    public static Vector2[] _resample(Vector2[] samples, int from_rate, int to_rate, int count)
    {
        using var operations = new AudioRegionEditOperations();
        return operations.resample(samples, from_rate, to_rate, count);
    }

    public static bool _cancelled(RefCounted? job) => job?.Call("is_cancelled").AsBool() ?? false;
    public static Settings _failure(string message) => new() { ["error"] = message };
}
