using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class AudioLinkedPatterns : RefCounted
{
    
    public static string validate(Variant definitions, Variant instances)
    {
        using var operations = new AudioLinkedPatternOperations();
        return operations.validate(definitions, instances);
    }

    public static Settings from_part(Settings part, GArray meter)
    {
        using var operations = new AudioLinkedPatternOperations();
        return operations.from_part(part, meter);
    }

    public static GArray notes(ActorData actor)
    {
        using var operations = new AudioLinkedPatternOperations();
        return operations.notes(actor);
    }

    public static void sync(ActorData actor)
    {
        using var operations = new AudioLinkedPatternOperations();
        operations.sync(actor);
    }

    public static void detach(ActorData actor)
    {
        using var operations = new AudioLinkedPatternOperations();
        operations.detach(actor);
    }
}
