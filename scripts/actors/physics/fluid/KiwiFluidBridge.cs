using Godot;
using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiFluidBridge : RefCounted
{
    private static readonly FluidBridgeOperations Operations = new();

    public KiwiPhysicsCollisionWorld proxies { get; set; } = new();
    public Settings proxy_owners { get; set; } = new();
    public KiwiFluidCompute? compute { get; set; }
    public Settings environment_documents { get; set; } = new();
    public GArray environment_water { get; set; } = new();
    internal readonly Dictionary<(string Source, int Shape, Aabb? Region, string Mask, ulong Stamp, float Threshold),
        ParticleMeshEmission.Samples> EmissionSamples = new();
    internal readonly Dictionary<string, long> EmissionShapeSignatures = new();
    internal readonly Dictionary<string, Dictionary<ulong, (Mesh Mesh, Action Changed)>> EmissionMeshWatches = new();
    internal readonly ConcurrentDictionary<string, byte> DirtyEmissionSources = new();
    internal readonly Dictionary<string, Transform3D> PreviousProxyPoses = new();
    internal double ProxyTime = double.NaN;
    internal double PreviousProxyTime = double.NaN;

    public void reset() => Operations.reset(this);
    public void ensure_compute() => Operations.ensure_compute(this);

    public void prepare_environment(KiwiTimelinePhysics controller, double time) =>
        Operations.prepare_environment(this, controller, time);
    public Settings environment_at(Vector3 point) => Operations.environment_at(this, point);
    public Vector3 rigid_water_acceleration(KiwiTimelinePhysics controller, string id, Settings state, Settings config, double step) =>
        Operations.rigid_water_acceleration(this, controller, id, state, config, step);

    public static Settings values(KiwiTimelinePhysics controller, string id, double time) => Operations.values(controller, id, time);
    public static Transform3D source(KiwiTimelinePhysics controller, string id, Settings config, double time) =>
        Operations.source(controller, id, config, time);
    public static void initialize(KiwiTimelinePhysics controller, string id, Settings state, Settings config, double time) =>
        Operations.initialize(controller, id, state, config, time);

    public void update_proxies(KiwiTimelinePhysics controller, double time) => Operations.update_proxies(this, controller, time);
    public void _proxy(string key, string owner, Transform3D pose, double radius) => _proxy(key, owner, pose, radius, 1, 1);
    public void _proxy(string key, string owner, Transform3D pose, double radius, int layer) => _proxy(key, owner, pose, radius, layer, 1);
    public void _proxy(string key, string owner, Transform3D pose, double radius, int layer, int mask) =>
        Operations.proxy(this, key, owner, pose, radius, layer, mask);
    public void step(KiwiTimelinePhysics controller, string id, Settings state, Settings config, double time, double dt) =>
        Operations.Step(this, controller, id, state, config, time, dt);
}
