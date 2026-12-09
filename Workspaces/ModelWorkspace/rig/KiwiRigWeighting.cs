using Godot;
using System;
using System.Linq;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiRigWeighting : RefCounted
{
    public static Settings geometry(Mesh source, Transform3D transform)
    {
        using var operations = new RigGeometry();
        return operations.geometry(source, transform);
    }

    public static KiwiRigBinding? compute(Mesh source, GArray bones, Transform3D transform, string method, int count, int iterations, RefCounted? cancellation)
    {
        using var operations = new RigWeighting();
        return operations.compute(source, bones, transform, method, count, iterations, cancellation) as KiwiRigBinding;
    }
    public static KiwiRigBinding? compute(Mesh source, GArray bones, Transform3D transform) => compute(source, bones, transform, "Smooth", 4, 8, null);
    public static KiwiRigBinding? compute(Mesh source, GArray bones, Transform3D transform, string method) => compute(source, bones, transform, method, 4, 8, null);
    public static KiwiRigBinding? compute(Mesh source, GArray bones, Transform3D transform, string method, int count) => compute(source, bones, transform, method, count, 8, null);
    public static KiwiRigBinding? compute(Mesh source, GArray bones, Transform3D transform, string method, int count, int iterations) => compute(source, bones, transform, method, count, iterations, null);

    public static Settings corrected(KiwiRigBinding binding, int surface, int vertex, int bone, string mode, double amount, Settings neighbor_values)
    {
        using var operations = new RigWeighting();
        return operations.corrected(binding, surface, vertex, bone, mode, amount, neighbor_values);
    }
    public static Settings corrected(KiwiRigBinding binding, int surface, int vertex, int bone, string mode, double amount) => corrected(binding, surface, vertex, bone, mode, amount, new Settings());

}
