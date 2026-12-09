using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class AudioDialogueBatch : RefCounted
{
    public const int MAX_CLIPS=64;
    public static Settings analyze(KiwiAudioDocument document, GArray ids, double threshold, double minimum, RefCounted? job = null)
    {
        using var operations = new AudioDialogueBatchOperations();
        return operations.analyze(document,ids,threshold,minimum,job);
    }

    public static Settings prepare(KiwiAudioEditSession session, GArray entries, double keep)
    {
        using var operations = new AudioDialogueBatchOperations();
        return operations.prepare(session,entries,keep);
    }

    public static Settings review(KiwiAudioEditSession session, GArray plans, GArray choices, string scope, double overlap)
    {
        using var operations = new AudioDialogueBatchOperations();
        return operations.review(session,plans,choices,scope,overlap);
    }

    public static Settings apply(KiwiAudioEditSession session, GArray plans, GArray choices, string scope, double overlap)
    {
        using var operations = new AudioDialogueBatchOperations();
        return operations.apply(session,plans,choices,scope,overlap);
    }
}
