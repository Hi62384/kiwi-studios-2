using Godot;
using System;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiSurfaceGrowth : RefCounted
{

    public static Settings base_settings(KiwiSurfaceGrowthData data)
    {
        using var operations = new SurfaceGrowthSettings();
        return operations.base_settings(data);
    }
    public static void prepare_regions(KiwiSurfaceGrowthData data)
    {
        using var operations = new SurfaceGrowthSettings();
        operations.prepare_regions(data);
    }
    public static Settings root_settings(KiwiSurfaceGrowthData data, Settings root)
    {
        using var operations = new SurfaceGrowthSettings();
        return operations.root_settings(data, root);
    }
    public static Material? region_material(KiwiSurfaceGrowthData data, int index)
    {
        using var operations = new SurfaceGrowthSettings();
        return operations.region_material(data, index);
    }
    public static Settings defaults(int kind)
    {
        using var operations = new SurfaceGrowthSettings();
        return operations.defaults(kind);
    }
    public static Settings defaults() => defaults(0);
    public static string add(KiwiModelSession session, int kind)
    {
        using var operations = new SurfaceGrowthGeometry();
        return operations.add(session, kind);
    }
    public static string add_layered_fur(KiwiModelSession session)
    {
        using var operations = new SurfaceGrowthGeometry();
        return operations.add_layered_fur(session);
    }
    public static string prepare(KiwiModelDocument document, KiwiModelComponent item, KiwiModelComponent source)
    {
        using var operations = new SurfaceGrowthGeometry();
        return operations.prepare(document, item, source);
    }
    public static string triangle_key(Vector3 a, Vector3 b, Vector3 c)
    {
        using var operations = new SurfaceGrowthGeometry();
        return operations.triangle_key(a, b, c);
    }
    public static Transform3D point_frame(KiwiSurfaceGrowthData data, Settings root, Vector3[] positions)
    {
        using var operations = new SurfaceGrowthGeometry();
        return operations.point_frame(data, root, positions);
    }
    public static Vector3[] posed_points(KiwiSurfaceGrowthData data, Skeleton3D skeleton)
    {
        using var operations = new SurfaceGrowthGeometry();
        return operations.posed_points(data, skeleton);
    }
    public static Settings style(KiwiSurfaceGrowthData data, Settings root)
    {
        using var operations = new SurfaceGrowthGeometry();
        return operations.style(data, root);
    }
    public static Vector3[] curve(KiwiSurfaceGrowthData data, Settings root, int segments)
    {
        using var operations = new SurfaceGrowthGeometry();
        return operations.curve(data, root, segments);
    }
    public static Vector3[] curve(KiwiSurfaceGrowthData data, Settings root) => curve(data, root, -1);
    public static Vector3 motion_delta(KiwiSurfaceGrowthData data, Settings root, double t)
    {
        using var operations = new SurfaceGrowthGeometry();
        return operations.motion_delta(data, root, t);
    }
    public static Vector3[] resample_curve(Vector3[] points, int count)
    {
        using var operations = new SurfaceGrowthGeometry();
        return operations.resample_curve(points, count);
    }
    public static int cut_plane(KiwiSurfaceGrowthData data, Plane plane)
    {
        using var operations = new SurfaceGrowthGeometry();
        return operations.cut_plane(data, plane);
    }
    public static ArrayMesh render(KiwiSurfaceGrowthData data, Vector3[] positions)
    {
        using var operations = new SurfaceGrowthGeometry();
        return operations.render(data, positions);
    }
    public static ArrayMesh render(KiwiSurfaceGrowthData data) => render(data, Array.Empty<Vector3>());
    public static ArrayMesh render_chunk(KiwiSurfaceGrowthData data, Vector3[] positions, int first, int last)
    {
        using var operations = new SurfaceGrowthGeometry();
        return operations.render_chunk(data, positions, first, last);
    }
    public static ArrayMesh render_roots(KiwiSurfaceGrowthData data, Vector3[] positions, int first, int last, int region)
    {
        using var operations = new SurfaceGrowthGeometry();
        return operations.render_roots(data, positions, first, last, region);
    }
}
