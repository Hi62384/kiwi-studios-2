using Godot;
using System;
using Settings = Godot.Collections.Dictionary;

[GlobalClass]
public partial class KiwiFluidSolver : RefCounted
{
    private static readonly FluidSolverOperations Operations = new();

    public static void initialize(Settings state, Settings values, Vector3[] points) =>
        Operations.initialize(state, values, points);

    public static void emit(Settings state, Settings values, Transform3D pose, Vector3 velocity, double local, double dt) =>
        Operations.emit(state, values, pose, velocity, local, dt);

    internal static void EmitMesh(Settings state, Settings values, Transform3D pose, Transform3D previous,
        Vector3 velocity, ParticleMeshEmission.Samples samples, double local, double dt, bool inheritMotion,
        Func<Vector3,long,bool>? acceptBirth = null) =>
        Operations.Emit(state, values, pose, velocity, local, dt, samples, previous, inheritMotion, true, acceptBirth);

    internal static void EmitMoving(Settings state, Settings values, Transform3D pose, Transform3D previous,
        Vector3 velocity, double local, double dt, bool inheritMotion, Func<Vector3,long,bool>? acceptBirth = null) =>
        Operations.Emit(state, values, pose, velocity, local, dt, null, previous, inheritMotion, true, acceptBirth);

    public static double random(long seed) => Operations.random(seed);
    public static Settings neighbors(Vector3[] points, double radius) => Operations.neighbors(points, radius);
    public static double kernel(double distance_squared, double radius) => Operations.kernel(distance_squared, radius);
    public static Vector3 gradient(Vector3 delta, double radius) => Operations.gradient(delta, radius);

    public static void step(Settings state, Settings values, Vector3 gravity, Vector3 impulse, double dt, Variant collide) =>
        step(state, values, gravity, impulse, dt, collide, null);

    public static void step(Settings state, Settings values, Vector3 gravity, Vector3 impulse, double dt, Variant collide, KiwiFluidCompute? compute) =>
        Operations.step(state, values, gravity, impulse, dt, collide, compute);

    internal static void Solve(Settings state, Settings values, Vector3 gravity, Vector3 impulse, double dt,
        FluidSolverOperations.CollisionQuery collide, KiwiFluidCompute? compute,
        FluidSolverOperations.BodyReaction? react = null, FluidContactAbsorption? absorption = null) =>
        Operations.Step(state, values, gravity, impulse, dt, collide, compute, react, absorption);

    public static void _gpu_step(Settings state, Settings values, Vector3 gravity, Vector3 impulse, double dt, Variant collide, KiwiFluidCompute compute) =>
        Operations.gpu_step(state, values, gravity, impulse, dt, collide, compute);
}
