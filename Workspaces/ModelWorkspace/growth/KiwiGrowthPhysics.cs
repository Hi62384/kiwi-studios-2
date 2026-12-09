using Godot;
using System;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiGrowthPhysics : RefCounted
{

    public static KiwiSurfaceGrowthData? data(ActorData actor)
    {
        using var operations = new GrowthPhysicsOperations();
        return operations.data(actor) as KiwiSurfaceGrowthData;
    }
    public static Vector3[] points(RefCounted controller, string id, double time)
    {
        using var operations = new GrowthPhysicsOperations();
        return operations.points(controller, id, time);
    }
    public static Transform3D world(RefCounted controller, string id, double time)
    {
        using var operations = new GrowthPhysicsOperations();
        return operations.world(controller, id, time);
    }
    public static void initialize(RefCounted controller, string id, Settings state, Settings config, double time)
    {
        using var operations = new GrowthPhysicsOperations();
        operations.initialize(controller, id, state, config, time);
    }
    public static Settings targets(RefCounted controller, string id, double time)
    {
        using var operations = new GrowthPhysicsOperations();
        return operations.targets(controller, id, time);
    }
    public static Settings pins(RefCounted controller, string id, double time)
    {
        using var operations = new GrowthPhysicsOperations();
        return operations.pins(controller, id, time);
    }
    public static void apply(RefCounted controller, string id, Settings state, Settings config, double time)
    {
        using var operations = new GrowthPhysicsOperations();
        operations.apply(controller, id, state, config, time);
    }
}
