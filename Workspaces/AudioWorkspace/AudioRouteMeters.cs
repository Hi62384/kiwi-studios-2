using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class AudioRouteMeters : RefCounted
{
    public const int HZ=20,MAX_ROUTES=32,MAX_LOG_BYTES=4*1024*1024; public const double MAX_SECONDS=600;
    public static bool enabled(KiwiAudioDocument document, Settings options)
    {
        using var operations = new AudioRouteMetersOperations();
        return operations.enabled(document, options);
    }

    public static Settings tap(string[] filters, string label, long index, string directory, double start, double duration, long rate)
    {
        using var operations = new AudioRouteMetersOperations();
        return operations.tap(filters, label, (int)index, directory, start, duration, (int)rate);
    }

    public static Settings read(GArray routes, double duration)
    {
        using var operations = new AudioRouteMetersOperations();
        return operations.read(routes, duration);
    }
}
