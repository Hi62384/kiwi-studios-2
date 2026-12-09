using Godot;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Guide = CompositeShotInspection.Guide;
using Mode = CompositeShotInspection.Mode;
using Overlay = CompositeShotInspection.Overlay;

public partial class CompositingEvaluator
{
    private readonly record struct RepairDelta(Vector2I Size, Vector4[] Pixels, FootageLumaFrame Guide, float Aspect, StringName Domain);

    private CompositeBuffer? InspectRepairChange(Resource document, Resource graph, string nodeId, double time,
        Mode mode, out Overlay? overlay)
    {
        overlay = null;
        var plan = new GraphDependencies(this, document, graph);
        if (plan.InputWire(nodeId, "image") is not { } wire)
            return Fail("Connect an image to the selected repair node.");

        RepairDelta? Read(double at)
        {
            using var before = EvaluateOwnedGraphBranch(document, graph, plan, wire.Node, at, false, output: wire.Output);
            if (before?.image is not { } source) return null;
            using var input = source;
            using var after = evaluate_node_output(document, graph, nodeId, at);
            if (after?.image is not { } repaired) return null;
            using var output = ReferenceEquals(source, repaired) ? null : repaired;
            if (source.GetSize() != repaired.GetSize()) return null;
            var size = CompositeFootageGeometry.Fit(source.GetSize(), 262_144);
            using var sourceCopy = (Image)source.Duplicate();
            using var targetCopy = (Image)repaired.Duplicate();
            if (sourceCopy.GetSize() != size)
            {
                sourceCopy.Resize(size.X, size.Y, Image.Interpolation.Bilinear);
                targetCopy.Resize(size.X, size.Y, Image.Interpolation.Bilinear);
            }
            var a = MemoryMarshal.Cast<byte, Vector4>(TemporalPixels(sourceCopy));
            var b = MemoryMarshal.Cast<byte, Vector4>(TemporalPixels(targetCopy));
            var delta = new Vector4[checked(size.X * size.Y)];
            for (int i = 0; i < delta.Length; i++)
            {
                var left = StraightLinear(a[i], before.color_space == "srgb", before.alpha_association == "premultiplied");
                var right = StraightLinear(b[i], after.color_space == "srgb", after.alpha_association == "premultiplied");
                delta[i] = Premultiplied(right) - Premultiplied(left);
            }
            return new RepairDelta(size, delta, CompositeTemporalAlignment.Proxy(sourceCopy), before.pixel_aspect_ratio, before.coordinate_domain);
        }

        if (Read(time) is not { } current)
            return last_error.Length > 0 ? null : Fail("The repair input and output need matching frames.");
        RepairDelta? previous = null;
        double[]? mapping = null;
        string summary = "Brighter areas show a stronger change from the unprocessed image.";
        if (mode is Mode.RepairFlicker or Mode.RepairMotion)
        {
            double fps = Number(document, "frame_rate");
            if (!double.IsFinite(fps) || fps <= 0) return Fail("Set a valid frame rate before inspecting flicker.");
            var node = plan.Node(nodeId)!;
            using var options = Options(node);
            var clip = TemporalClipBounds(document, graph, time, options);
            double at = TemporalSampleTime(clip.Layer, time, -1, fps);
            if (!double.IsFinite(at) || at < Math.Max(0, clip.Start) - 1e-7 || at >= time - 1e-7)
                return Fail("No previous frame in this shot. Move the playhead forward.");
            previous = Read(at);
            if (previous is not { } prior || prior.Size != current.Size)
                return last_error.Length > 0 ? null : Fail("The previous repair frame is unavailable.");
            var features = FootagePointTracker.Detect(current.Guide, 16);
            mapping = CompositeTemporalAlignment.Match(current.Guide, features, prior.Guide, 12);
            summary = mapping == null ? "Unaligned change in repair. Motion may also be highlighted."
                : "Motion-aligned change in repair. Bright regions may flicker.";
        }
        var raster = current.Size;
        var bytes = new byte[checked(raster.X * raster.Y * 4)];
        for (int y = 0; y < raster.Y; y++)
        for (int x = 0; x < raster.X; x++)
        {
            int i = y * raster.X + x;
            var delta = current.Pixels[i];
            if (previous is { } previousFrame)
            {
                var point = new Vector2(x + .5f, y + .5f);
                if (mapping != null) point = FootagePlanarSolver.Map(mapping, point / (Vector2)raster) * (Vector2)raster;
                if (!point.IsFinite() || point.X < 0 || point.Y < 0 || point.X >= raster.X || point.Y >= raster.Y)
                {
                    bytes[i * 4 + 3] = 255;
                    continue;
                }
                delta -= ReadSurfacePixel(previousFrame.Pixels, raster, point, clamp: true);
            }
            float weight = Coverage((Math.Abs(delta.X) * .3f + Math.Abs(delta.Y) * .5f + Math.Abs(delta.Z) * .2f + Math.Abs(delta.W)) * 6);
            bytes[i * 4] = (byte)(weight * 255);
            bytes[i * 4 + 1] = (byte)(weight * weight * 194);
            bytes[i * 4 + 2] = (byte)(weight * weight * weight * 74);
            bytes[i * 4 + 3] = 255;
        }
        var buffer = Buffer(Image.CreateFromData(raster.X, raster.Y, false, Image.Format.Rgba8, bytes),
            time, "repair diagnostic:" + nodeId, document);
        buffer.color_space = "data";
        buffer.coordinate_domain = current.Domain;
        buffer.pixel_aspect_ratio = current.Aspect;
        var vectors = new List<Guide>();
        if (mode == Mode.RepairMotion && mapping != null)
        {
            var color = new Color("81f3d9");
            var metric = (Vector2)raster * new Vector2(current.Aspect, 1);
            for (int y = 1; y <= 6; y++)
            for (int x = 1; x <= 10; x++)
            {
                var from = new Vector2(x / 11f, y / 7f);
                var to = FootagePlanarSolver.Map(mapping, from);
                if (!to.IsFinite()) continue;
                var delta = (to - from) * metric;
                if (delta.LengthSquared() < 1) continue;
                var arrow = delta.Normalized() * Math.Min(6, delta.Length() * .6f);
                vectors.Add(new Guide(from, to, color));
                vectors.Add(new Guide(to, to - arrow.Rotated(.55f) / metric, color));
                vectors.Add(new Guide(to, to - arrow.Rotated(-.55f) / metric, color));
            }
            summary = vectors.Count > 0 ? "Arrows show estimated camera motion from the current frame back to the previous frame."
                : "Estimated camera motion is under one diagnostic pixel.";
        }
        overlay = new Overlay(summary, vectors.ToArray());
        return buffer;
    }

    private static Vector4 Premultiplied(Vector4 color) => new(color.X * color.W, color.Y * color.W, color.Z * color.W, color.W);
}
