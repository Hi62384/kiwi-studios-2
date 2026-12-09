using Godot;
using System;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiGrowthMotionUI : RefCounted
{

    public static void open(ActorTimelineEditor editor, ActorData actor, Node owner)
    {
        using var operations = new GrowthPhysicsOperations();
        operations.open(editor, actor, owner);
    }
}
