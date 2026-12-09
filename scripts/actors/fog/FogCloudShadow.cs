using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class FogCloudShadow : RefCounted
{
    private static readonly FogCloudShadowOperations Operations = new();

    public static double grid_sample(Settings grid, Vector3 unit) => Operations.grid_sample(grid, unit);

    public static double sample_density(Vector3 world, Transform3D pose, Vector3 size, Settings source, Settings grid) => Operations.sample_density(world, pose, size, source, grid);

    public static Vector2 interval(Vector3 origin, Vector3 direction, Transform3D pose, Vector3 size) => Operations.interval(origin, direction, pose, size);

    public static void sync(Node runtime, DirectionalLight3D? sun, double scene_time, bool exact) => Operations.sync(runtime, sun, scene_time, exact);
    public static void sync(Node runtime, DirectionalLight3D? sun, double scene_time) => sync(runtime, sun, scene_time, false);
}
