using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class KiwiWorldInstanceStream : RefCounted
{
    private static readonly EnvironmentInstanceStream Operations = new();

    public static void install(KiwiEnvironmentRuntime runtime, Node3D node, Settings result, KiwiEnvironmentScatter source) => Operations.install(runtime, node, result, source);

    public static void refresh(KiwiEnvironmentRuntime runtime, Node3D node) => Operations.refresh(runtime, node);
}
