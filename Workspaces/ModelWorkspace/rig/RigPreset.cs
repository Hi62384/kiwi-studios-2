using Godot;

[GlobalClass]
public partial class RigPreset : Resource
{
    public static bool accepts(Resource? value) => value is RigPreset;

    [Export] public string title { get; set; } = "Custom rig";
    [Export] public Godot.Collections.Array<Godot.Collections.Dictionary> bones { get; set; } = new();
    [Export] public Godot.Collections.Dictionary metadata { get; set; } = new();
}
