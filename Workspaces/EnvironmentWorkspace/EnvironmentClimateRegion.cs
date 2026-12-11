using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

internal readonly record struct EnvironmentClimateRegion(string Shape, Vector3 Center, Vector3 Size, float Blend, Vector2[] Polygon)
{
    internal Vector3 Motion { get; init; }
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
        return new(shape, region.GetValueOrDefault("center", Vector3.Zero).AsVector3(),
            region.GetValueOrDefault("size", Vector3.One).AsVector3(), region.GetValueOrDefault("blend_distance", 0f).AsSingle(),
            shape == "Polygon" ? region.GetValueOrDefault("polygon", Array.Empty<Vector2>()).AsVector2Array() : Array.Empty<Vector2>())
            { Motion=motion, MotionStart=start, MotionEnd=end };
    }

    internal bool Intersects(Aabb bounds, double time=0)
    {
        if (Shape == "Polygon") return true;
        var size = Shape == "Sphere" ? Vector3.One * Size.X : Size;
        return new Aabb(CenterAt(time) - size / 2, size).Grow(.001f).Intersects(bounds);
    }

    internal float Weight(Vector3 point,double time=0)
    {
        point -= Offset(time);
        var delta = point - Center;
        float edge;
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
