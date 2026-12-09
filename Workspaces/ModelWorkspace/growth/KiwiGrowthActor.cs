using Godot;
using System;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiGrowthActor : RefCounted
{

    public static void extend_actor(ActorDefinition definition)
    {
        using var operations = new GrowthActorOperations();
        operations.extend_actor(definition);
    }
    public static void initialize(ActorData actor, KiwiSurfaceGrowthData data)
    {
        using var operations = new GrowthActorOperations();
        operations.initialize(actor, data);
    }
    public static void apply(ActorRuntime runtime, Settings values)
    {
        using var operations = new GrowthActorOperations();
        operations.apply(runtime, values);
    }
}
