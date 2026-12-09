using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiDestructionDefinition : RefCounted
{
    private static readonly DestructionDefinitionOperations Operations = new();

    public static void extend_actor(ActorDefinition d) => Operations.extend_actor(d);

    public static Settings operation(int kind, double time) => Operations.operation(kind, time);
    public static Settings operation(int kind) => operation(kind, 0);

    public static void assign(WeakRef reference, ActorData actor, Settings values) => Operations.assign(reference, actor, values);

    public static void edit(RefCounted model, ActorData actor, Settings operations, string label) => Operations.edit(model, actor, operations, label);
    public static void edit(RefCounted model, ActorData actor, Settings operations) => edit(model, actor, operations, "Edit destruction");

    public static void restore_animation(WeakRef reference, ActorData actor, Settings values, GArray tracks) => Operations.restore_animation(reference, actor, values, tracks);
}
