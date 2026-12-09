using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class FogMotionRender : RefCounted
{
    private static readonly FogMotionRenderOperations Operations = new();

    public static void procedural(Node runtime, Settings values, double time) => Operations.procedural(runtime, values, time);

    public static void clear(Node? runtime) => Operations.clear(runtime);

    public static Settings apply(Node runtime, Settings state, Settings values) => Operations.apply(runtime, state, values);
}
