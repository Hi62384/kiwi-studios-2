using Godot;
using System;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

[GlobalClass]
public partial class KiwiModelGeometry : RefCounted
{
    public static KiwiModelMesh remove_faces(KiwiModelMesh mesh, int[] selected)
    {
        using var operations = new ModelGeometryOperations();
        return (KiwiModelMesh)operations.remove_faces(mesh, selected);
    }

    public static KiwiModelMesh compact(KiwiModelMesh mesh)
    {
        using var operations = new ModelGeometryOperations();
        return (KiwiModelMesh)operations.compact(mesh);
    }

    public static Settings extrude(KiwiModelMesh mesh, int[] selected, double distance, bool individual)
    {
        using var operations = new ModelGeometryOperations();
        return operations.extrude(mesh, selected, distance, individual);
    }

    public static Settings extrude(KiwiModelMesh mesh, int[] selected, double distance) => extrude(mesh, selected, distance, false);

    public static Settings inset(KiwiModelMesh mesh, int[] selected, double width)
    {
        using var operations = new ModelGeometryOperations();
        return operations.inset(mesh, selected, width);
    }

    public static KiwiModelMesh subdivide(KiwiModelMesh mesh, int[] selected)
    {
        using var operations = new ModelGeometryOperations();
        return (KiwiModelMesh)operations.subdivide(mesh, selected);
    }

    public static KiwiModelMesh subdivide(KiwiModelMesh mesh) => subdivide(mesh, Array.Empty<int>());

    public static KiwiModelMesh subdivide_edges(KiwiModelMesh mesh, int[] selected)
    {
        using var operations = new ModelGeometryOperations();
        return (KiwiModelMesh)operations.subdivide_edges(mesh, selected);
    }

    public static KiwiModelMesh smooth_mesh(KiwiModelMesh mesh, double strength, int iterations)
    {
        using var operations = new ModelGeometryOperations();
        return (KiwiModelMesh)operations.smooth_mesh(mesh, strength, iterations);
    }

    public static KiwiModelMesh smooth_mesh(KiwiModelMesh mesh) => smooth_mesh(mesh, .5, 1);

    public static KiwiModelMesh smooth_mesh(KiwiModelMesh mesh, double strength) => smooth_mesh(mesh, strength, 1);

    public static KiwiModelMesh clip_plane(KiwiModelMesh mesh, Vector3 normal, double distance)
    {
        using var operations = new ModelGeometryOperations();
        return (KiwiModelMesh)operations.clip_plane(mesh, normal, distance);
    }

    public static bool convex(KiwiModelMesh mesh)
    {
        using var operations = new ModelGeometryOperations();
        return operations.convex(mesh);
    }

    public static KiwiModelMesh? bevel(KiwiModelMesh mesh, int[] selected_edges, double width, int segments = 1, double profile = .5)
    {
        using var operations = new ModelGeometryOperations();
        return operations.bevel(mesh, selected_edges, width, segments, profile) as KiwiModelMesh;
    }

    public static KiwiModelMesh weld(KiwiModelMesh mesh, double distance)
    {
        using var operations = new ModelGeometryOperations();
        return (KiwiModelMesh)operations.weld(mesh, distance);
    }

    public static KiwiModelMesh weld(KiwiModelMesh mesh) => weld(mesh, .0001);

}
