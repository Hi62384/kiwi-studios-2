using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

public partial class CompositingEvaluator
{
    private List<CompositePixelFilters.BorderFrame>? StabilizationBorders(CompositeBuffer source, Resource layer,
        Settings settings, double[] projection, Vector2I canvas)
    {
        if (FootageReader is not { } reader || Text(layer, "processing_graph_id").Length > 0 ||
            CompositeStabilizationModel.Read(settings).Kind == CompositeStabilizationModel.CameraPath ||
            source.image is not { } image || source.FootagePath.Length == 0 ||
            !double.IsFinite(source.FootageTime) || !MightExposeBorder(layer, image.GetSize(), canvas, projection))
            return null;
        var tracking = ResolveTracking(settings);
        if (tracking == null || !CompositeFootageRelink.SameSource(tracking.footage, source.FootagePath))
            return null;
        using var format = ActorVideo.info(source.FootagePath);
        double fps = Math.Clamp(Value(format, "fps", 24d).AsDouble(), 1, 240);
        double length = Value(format, "duration", 0d).AsDouble();
        if (!double.IsFinite(fps) || !double.IsFinite(length) || length <= 0) return null;
        double time = source.FootageTime;
        var shot = SourceShotBounds(layer, time);
        double tolerance = 1.1 / fps;
        var current = MotionTrackingWorkspace.ProjectionAt(tracking, time, tolerance, shot.Start, shot.End);
        if (current == null || FootagePlanarSolver.Inverse(current) is not { } inverse) return null;
        var stabilized = FootagePlanarSolver.Multiply(inverse, projection);
        var candidates = new List<CompositePixelFilters.BorderFrame>(2);
        var fields = LayerFieldMode(layer);
        var inputColor = LayerInputColor(layer);
        double offset = Math.Clamp(Value(settings, "stabilize_border_offset", 4).AsInt32(), 1, 12) / fps;
        double previous = double.NaN;
        for (int side = -1; side <= 1; side += 2)
        {
            double at = time + side * offset;
            if (at < 0 || at >= length || at < shot.Start || at >= shot.End ||
                MotionTrackingWorkspace.ProjectionAt(tracking, at, tolerance, shot.Start, shot.End) == null)
                continue;
            var decoded = reader.Frame(source.FootagePath, at, 524_288, fields, inputColor);
            if (decoded.Image == null)
            {
                if (CompositeSceneRenderHost.Pending(decoded.Error)) last_error = decoded.Error;
                continue;
            }
            if (Math.Abs(decoded.Time - time) < .00001 || decoded.Time == previous ||
                decoded.Time < shot.Start || decoded.Time >= shot.End ||
                MotionTrackingWorkspace.ProjectionAt(tracking, decoded.Time, tolerance, shot.Start, shot.End) is not { } neighbor)
                continue;
            var map = FootagePlanarSolver.Multiply(neighbor, stabilized);
            candidates.Add(CompositePixelFilters.BorderFrame.From(decoded.Image, map));
            previous = decoded.Time;
        }
        return candidates.Count == 0 ? null : candidates;
    }

    private static bool MightExposeBorder(Resource layer, Vector2I source, Vector2I canvas, double[] projection)
    {
        var placement = new Transform2D(layer.Get("rotation").AsSingle(), layer.Get("position").AsVector2());
        var scale = layer.Get("scale").AsVector2();
        placement.X *= scale.X;
        placement.Y *= scale.Y;
        if (!placement.IsFinite() || Math.Abs(placement.Determinant()) < .000001f) return false;
        var inverse = placement.AffineInverse();
        var pivot = (Vector2)source * layer.Get("anchor").AsVector2();
        double reference = projection[8];
        for (int corner = 0; corner < 4; corner++)
        {
            var point = new Vector2(corner & 1, corner >> 1);
            double w = projection[6] * point.X + projection[7] * point.Y + projection[8];
            if (reference * w <= 0) return true;
            var local = inverse * (FootagePlanarSolver.Map(projection, point) * (Vector2)canvas) + pivot;
            if (!local.IsFinite() || local.X < 0 || local.Y < 0 || local.X > source.X || local.Y > source.Y)
                return true;
        }
        return false;
    }
}
