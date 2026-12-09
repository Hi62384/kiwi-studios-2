using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiAudioMIDITimeline : RefCounted
{
    public const int MAX_CLIPS=128,MAX_CYCLES=4096,MAX_EVALUATIONS=1000000;
    public static string preflight(KiwiAudioDocument document)
    {
        using var operations = new AudioMidiTimelineOperations();
        return operations.preflight(document);
    }

    public static Settings build(KiwiAudioDocument document, RefCounted? job = null)
    {
        using var operations = new AudioMidiTimelineOperations();
        return operations.build(document,job);
    }

    public static Settings _failure(string message) => new() { ["error"]=message, ["parts"]=new GArray(), ["tempos"]=new GArray(), ["meters"]=new GArray() };
}
