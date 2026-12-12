using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

internal readonly record struct EnvironmentClimateRegion(string Shape, Vector3 Center, Vector3 Size, float Blend, Vector2[] Polygon)
{
    internal Vector3 Motion { get; init; }
    // A painted mask is an XZ scalar lattice; a custom volume adds Y slices.
    // Values are normalized coverage, not binary occupancy. Only the compiled
    // field is sampled in the precipitation/history hot loops.
    internal float[]? Coverage { get; init; }
    internal int CoverageSide { get; init; }
    internal bool IsCoverageField => Shape is "PaintedMask" or "CustomVolume";

    internal static bool ValidCoverage(string shape, int side, float[] values)
    {
        if (side is < 2 or > 16) return false;
        int expected = shape == "CustomVolume" ? side * side * side : side * side;
        if (values.Length != expected) return false;
        foreach (float value in values)
            if (!float.IsFinite(value) || value < 0 || value > 1) return false;
        return true;
    }

    internal static float[] NewCoverage(string shape, int side)
    {
        var values = new float[shape == "CustomVolume" ? side * side * side : side * side];
        Array.Fill(values, 1f);
        return values;
    }

    private float CoverageAt(Vector3 delta)
    {
        if (Coverage is not { } values || CoverageSide is < 2 or > 16) return 0;
        int side = CoverageSide;
        int expected = Shape == "CustomVolume" ? side * side * side : side * side;
        if (values.Length != expected || !delta.IsFinite() || !Size.IsFinite() ||
            Size.X <= 0 || Size.Y <= 0 || Size.Z <= 0) return 0;
        var uvw = delta / Size + Vector3.One * .5f;
        if (uvw.X < 0 || uvw.X > 1 || uvw.Z < 0 || uvw.Z > 1 ||
            Shape == "CustomVolume" && (uvw.Y < 0 || uvw.Y > 1)) return 0;
        float x = uvw.X * (side - 1), z = uvw.Z * (side - 1);
        float y = Shape == "CustomVolume" ? uvw.Y * (side - 1) : 0;
        int ix = Math.Min((int)x, side - 2), iz = Math.Min((int)z, side - 2);
        int iy = Shape == "CustomVolume" ? Math.Min((int)y, side - 2) : 0;
        // X varies fastest, followed by Z and then height.
        float a = CoverageSlice(values, side, iy, ix, iz, x - ix, z - iz);
        float value = Shape == "CustomVolume"
            ? Mathf.Lerp(a, CoverageSlice(values, side, iy + 1, ix, iz, x - ix, z - iz), y - iy)
            : a;
        return float.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;
    }

    private static float CoverageSlice(float[] values, int side, int layer, int x, int z, float fx, float fz)
    {
        int i = layer * side * side + z * side + x;
        return Mathf.Lerp(Mathf.Lerp(values[i], values[i + 1], fx),
            Mathf.Lerp(values[i + side], values[i + side + 1], fx), fz);
    }
    internal double MotionStart { get; init; }
    internal double MotionEnd { get; init; }
    internal bool Moving => Motion != Vector3.Zero && MotionEnd > MotionStart;
    internal Vector3 Offset(double time) => Moving && double.IsFinite(time)
        ? Motion * (float)Math.Clamp((time-MotionStart)/(MotionEnd-MotionStart),0,1) : Vector3.Zero;
    internal Vector3 CenterAt(double time) => Center + Offset(time);

    internal static EnvironmentClimateRegion Read(Settings region)
    {
        string shape = region.GetValueOrDefault("shape", "Sphere").AsString();
        var motion=region.GetValueOrDefault("region_motion_offset",Vector3.Zero).AsVector3();
        double start=region.GetValueOrDefault("region_motion_start",0.0).AsDouble(),end=region.GetValueOrDefault("region_motion_end",1.0).AsDouble();
        if(!region.GetValueOrDefault("region_motion_enabled",false).AsBool() || !motion.IsFinite() ||
            !double.IsFinite(start)||!double.IsFinite(end)||end<=start)motion=Vector3.Zero;
        int side = region.GetValueOrDefault("coverage_side", 5).AsInt32();
        float[]? coverage = null;
        if (shape is "PaintedMask" or "CustomVolume")
        {
            var values = region.GetValueOrDefault("coverage_values", Array.Empty<float>()).AsFloat32Array();
            if (ValidCoverage(shape, side, values)) coverage = values;
        }
        return new(shape, region.GetValueOrDefault("center", Vector3.Zero).AsVector3(),
            region.GetValueOrDefault("size", Vector3.One).AsVector3(), region.GetValueOrDefault("blend_distance", 0f).AsSingle(),
            shape == "Polygon" ? region.GetValueOrDefault("polygon", Array.Empty<Vector2>()).AsVector2Array() : Array.Empty<Vector2>())
            { Motion=motion, MotionStart=start, MotionEnd=end, Coverage=coverage, CoverageSide=side };
    }

    internal bool Intersects(Aabb bounds, double time=0)
    {
        if (Shape == "Polygon") return true;
        if (Shape == "PaintedMask")
        {
            // Terrain masks extend vertically: a camera above a storm must
            // still see the precipitation. Cull only by the horizontal bounds.
            var center = CenterAt(time);
            return center.X - Size.X * .5f <= bounds.End.X && center.X + Size.X * .5f >= bounds.Position.X &&
                center.Z - Size.Z * .5f <= bounds.End.Z && center.Z + Size.Z * .5f >= bounds.Position.Z;
        }
        var size = Shape == "Sphere" ? Vector3.One * Size.X : Size;
        return new Aabb(CenterAt(time) - size / 2, size).Grow(.001f).Intersects(bounds);
    }

    internal float Weight(Vector3 point,double time=0)
    {
        point -= Offset(time);
        var delta = point - Center;
        float edge;
        if (IsCoverageField)
        {
            float coverage = CoverageAt(delta);
            var margin = Size * .5f - delta.Abs();
            edge = Shape == "PaintedMask" ? Math.Min(margin.X, margin.Z) :
                Math.Min(margin.X, Math.Min(margin.Y, margin.Z));
            return edge < 0 ? 0 : coverage * (Blend <= 0 ? 1 : Mathf.SmoothStep(0f, Blend, edge));
        }
        switch (Shape)
        {
            case "Sphere":
                edge = Size.X * .5f - delta.Length();
                break;
            case "Ellipsoid":
                var radii = (Size * .5f).Max(Vector3.One * .001f);
                edge = (1 - (delta / radii).Length()) * Math.Min(radii.X, Math.Min(radii.Y, radii.Z));
                break;
            case "Box":
                var margin = Size * .5f - delta.Abs();
                edge = Math.Min(margin.X, Math.Min(margin.Y, margin.Z));
                break;
            case "Polygon":
                var position = new Vector2(point.X, point.Z);
                if (Polygon.Length < 3 || !Geometry2D.IsPointInPolygon(position, Polygon)) return 0;
                if (Blend <= 0) return 1;
                edge = float.PositiveInfinity;
                for (int index = 0; index < Polygon.Length; index++)
                    edge = Math.Min(edge, position.DistanceTo(Geometry2D.GetClosestPointToSegment(position,
                        Polygon[index], Polygon[(index + 1) % Polygon.Length])));
                break;
            default:
                return 0;
        }
        return edge < 0 ? 0 : Blend <= 0 ? 1 : Mathf.SmoothStep(0f, Blend, edge);
    }
}
