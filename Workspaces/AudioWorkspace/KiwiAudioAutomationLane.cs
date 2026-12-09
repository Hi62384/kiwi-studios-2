using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiAudioAutomationLane : RefCounted
{
    
    public static Settings _effect_definition(string type)
    {
        using var operations = new AudioAutomationLaneOperations();
        return operations.effect_definition(type);
    }

    public static bool is_lane(Settings track)
    {
        using var operations = new AudioAutomationLaneOperations();
        return operations.is_lane(track);
    }

    public static string key(Settings target)
    {
        using var operations = new AudioAutomationLaneOperations();
        return operations.key(target);
    }

    public static Settings resolve(KiwiAudioDocument document, Settings target)
    {
        using var operations = new AudioAutomationLaneOperations();
        return operations.resolve(document, target);
    }

    public static Settings lane_info(KiwiAudioDocument document, string lane_id)
    {
        using var operations = new AudioAutomationLaneOperations();
        return operations.lane_info(document, lane_id);
    }

    public static bool editable(KiwiAudioDocument document, string lane_id)
    {
        using var operations = new AudioAutomationLaneOperations();
        return operations.editable(document, lane_id);
    }

    public static GArray points(Settings info)
    {
        using var operations = new AudioAutomationLaneOperations();
        return operations.points(info);
    }

    public static Godot.Collections.Array<Settings> options(KiwiAudioDocument document)
    {
        using var operations = new AudioAutomationLaneOperations();
        return operations.options(document);
    }

    public static double value(GArray points_value, double time, double fallback)
    {
        using var operations = new AudioAutomationLaneOperations();
        return operations.value(points_value, time, fallback);
    }

    public static string binding_error(KiwiAudioDocument document, string lane_id)
    {
        using var operations = new AudioAutomationLaneOperations();
        return operations.binding_error(document, lane_id);
    }
}
