using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiAudioEffects : RefCounted
{
    
    public static Settings parameter(string id, string label, double value, double minimum, double maximum, double step = .01)
    {
        using var operations = new AudioEffectsOperations();
        return operations.parameter(id, label, value, minimum, maximum, step);
    }

    public static Godot.Collections.Array<Settings> catalog()
    {
        using var operations = new AudioEffectsOperations();
        return operations.catalog();
    }

    public static Settings _entry(string id, string label, string category, bool realtime, GArray parameters)
    {
        using var operations = new AudioEffectsOperations();
        return operations.entry(id, label, category, realtime, parameters);
    }

    public static Settings definition(string id)
    {
        using var operations = new AudioEffectsOperations();
        return operations.definition(id);
    }

    public static Settings create(string id)
    {
        using var operations = new AudioEffectsOperations();
        return operations.create(id);
    }

    public static AudioEffect? native(Settings effect)
    {
        using var operations = new AudioEffectsOperations();
        return operations.native_effect(effect);
    }

    public static string offline_filter(Settings effect, int rate = 44100)
    {
        using var operations = new AudioEffectsOperations();
        return operations.offline_filter(effect, rate);
    }

    public static string number(Variant value)
    {
        using var operations = new AudioEffectsOperations();
        return operations.number(value);
    }

    public static string tempo_filter(double speed)
    {
        using var operations = new AudioEffectsOperations();
        return operations.tempo_filter(speed);
    }

    public static string pan_filter(double pan)
    {
        using var operations = new AudioEffectsOperations();
        return operations.pan_filter(pan);
    }

    public static string chain(GArray effects, int rate = 44100, string context = "effect")
    {
        using var operations = new AudioEffectsOperations();
        return operations.chain(effects, rate, context);
    }

    public static double tail_seconds(GArray effects)
    {
        using var operations = new AudioEffectsOperations();
        return operations.tail_seconds(effects);
    }

    public static void update_native_properties(AudioEffect target, AudioEffect source)
    {
        using var operations = new AudioEffectsOperations();
        operations.update_native_properties(target, source);
    }

    public static Settings automation_commands(string type)
    {
        using var operations = new AudioEffectsOperations();
        return operations.automation_commands(type);
    }

    public static GArray evaluated_stack(GArray stack, double time)
    {
        using var operations = new AudioEffectsOperations();
        return operations.evaluated_stack(stack, time);
    }

    public static string rendered_filter(Settings effect, int rate, string context)
    {
        using var operations = new AudioEffectsOperations();
        return operations.rendered_filter(effect, rate, context);
    }

    public static string automated_filter(Settings effect, int rate, string filter, string context)
    {
        using var operations = new AudioEffectsOperations();
        return operations.automated_filter(effect, rate, filter, context);
    }
}
