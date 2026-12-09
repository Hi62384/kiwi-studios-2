using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class FogGroundSampler : RefCounted
{
    private static readonly FogGroundSamplerOperations Operations = new();
    internal static Settings cache { get; set; } = new();

    public static Settings prepare(RefCounted? controller, Transform3D pose, Vector3 size, Settings settings) => Operations.prepare(controller, pose, size, settings);

    public static double sample_height(Image image, Vector3 unit) => Operations.sample_height(image, unit);

    public static void sync(Node runtime, ShaderMaterial material) => Operations.sync(runtime, material);
}
