using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class FogControl : VBoxContainer
{
    private static readonly FogControlOperations Operations = new();

    public static void layer_actions(ActorInspector host, ActorData actor, ActorObjectData target, ActorProperty property, VBoxContainer parent) => Operations.layer_actions(host, actor, target, property, parent);

    public void setup(ActorInspector host, ActorData actor) => Operations.setup(this, host, actor);
}
