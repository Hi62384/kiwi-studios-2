using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class FogMotionBridge : RefCounted
{
    private static readonly FogMotionBridgeOperations Operations = new();

    public static Settings values(KiwiTimelinePhysics controller, string id, double time) => Operations.values(controller, id, time);

    public static void initialize(KiwiTimelinePhysics controller, string id, Settings state, Settings _config, double time) => Operations.initialize(controller, id, state, _config, time);

    public static double mask_value(Settings source, Vector3 unit, Vector3 world) => Operations.mask_value(source, unit, world);

    public static Transform3D source_pose(KiwiTimelinePhysics controller, string id, Settings v, double time) => Operations.source_pose(controller, id, v, time);

    public static void emit_sources(KiwiTimelinePhysics controller, string id, Settings state, Settings v, double time, double dt) => Operations.emit_sources(controller, id, state, v, time, dt);

    public static bool contains(Shape3D shape, Vector3 p, Vector3 padding) => Operations.contains(shape, p, padding);

    public static Aabb bounds(Shape3D shape) => Operations.bounds(shape);

    public static void obstacles(KiwiTimelinePhysics controller, string id, Settings state, Settings v, double dt) => Operations.obstacles(controller, id, state, v, dt);

    public static void step(KiwiTimelinePhysics controller, string id, Settings state, Settings config, double time, double dt) => Operations.step(controller, id, state, config, time, dt);

    internal static void step_with_vfx(KiwiTimelinePhysics controller, string id, Settings state, Settings config, double time, double dt, System.Collections.Generic.IReadOnlyList<ParticleFogInjection.Sample>? particles, float velocityScale) =>
        Operations.step_with_vfx(controller, id, state, config, time, dt, particles, velocityScale);

    public static void apply(KiwiTimelinePhysics controller, string id, Settings state, double time) => Operations.apply(controller, id, state, time);

    public static void interpolate(Settings result, Settings left, Settings right, double fraction) => Operations.interpolate(result, left, right, fraction);
}
