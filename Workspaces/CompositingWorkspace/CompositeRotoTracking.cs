using Godot;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

internal readonly record struct CompositeRotoMapping(Transform2D Transform, Vector2 Pivot,
    Vector2 Extent, double[]? FrameToLayer, double[]? LayerToFrame, Vector2 SourceExtent = default)
{
    internal Vector2 RasterExtent => SourceExtent == Vector2.Zero ? Extent : SourceExtent;

    internal static CompositeRotoMapping At(CompositingEvaluator renderer, Resource document, Resource layer, double time)
    {
        using var sampled = renderer._animated_layer(document, layer, time);
        return FromLayer(renderer, document, sampled, time, out _);
    }

    internal static CompositeRotoMapping FromLayer(CompositingEvaluator renderer, Resource document, Resource sampled, double time,
        out bool hidden, Vector2 sourceExtent = default, float aspectScale = 1)
    {
        var transform = new Transform2D(sampled.Get("rotation").AsSingle(), sampled.Get("position").AsVector2());
        var scale = sampled.Get("scale").AsVector2();
        transform.X *= scale.X * aspectScale;
        transform.Y *= scale.Y;
        var fromFrame = renderer.TrackingProjection(document, sampled, time, out hidden);
        var toFrame = fromFrame == null ? null : FootagePlanarSolver.Inverse(fromFrame);
        return new CompositeRotoMapping(transform, sampled.Get("anchor").AsVector2(),
            document.Get("canvas_size").AsVector2I(), fromFrame, toFrame, sourceExtent);
    }

    internal Vector2 ToFrame(Vector2 local)
    {
        var point = (Transform * ((local - Pivot) * RasterExtent)) / Extent;
        return LayerToFrame == null ? point : FootagePlanarSolver.Map(LayerToFrame, point);
    }

    internal Vector2 ToLayer(Vector2 frame)
    {
        var point = FrameToLayer == null ? frame : FootagePlanarSolver.Map(FrameToLayer, frame);
        return Transform.AffineInverse() * (point * Extent) / RasterExtent + Pivot;
    }

    internal CompositeRoto.PathPose Project(CompositeRoto.PathPose pose, bool toFrame, CompositeRoto.Placement restore = default)
    {
        var transform = toFrame ? pose.Placement.Matrix(RasterExtent) : restore.Matrix(RasterExtent).AffineInverse();
        Func<Vector2, Vector2> map = toFrame ? ToFrame : ToLayer;
        Vector2 Apply(Vector2 point) => toFrame ? map(transform * point) : transform * map(point);
        int count = pose.Points.Length;
        var points = new Vector2[count];
        var incoming = new Vector2[count];
        var outgoing = new Vector2[count];
        for (int i = 0; i < count; i++)
        {
            var point = pose.Points[i];
            points[i] = Apply(point);
            incoming[i] = Apply(point + pose.In[i]) - points[i];
            outgoing[i] = Apply(point + pose.Out[i]) - points[i];
        }
        return pose with { Points = points, In = incoming, Out = outgoing, Placement = toFrame ? default : restore };
    }
}

internal static class CompositeRotoTracking
{
    private const int MaximumFrames = 120;

    internal readonly record struct Sample(double Time, CompositeRoto.PathPose Pose);
    internal readonly record struct Result(List<Sample> Samples, string StopReason);

    internal static double[] Range(Settings shape, double start, double duration, double fps, int direction,
        CompositeRotoTiming? timing = null, CompositeFootageDecoder.Index? cadence = null)
    {
        if (!double.IsFinite(start) || !double.IsFinite(duration) || !double.IsFinite(fps) || fps <= 0 ||
            direction is not (1 or -1) || start < 0 || start > duration ||
            timing is { } clip && !clip.Contains(start)) return Array.Empty<double>();
        double limit = direction > 0 ? Math.Min(duration, timing?.End ?? duration) : Math.Max(0, timing?.Start ?? 0);
        bool boundaryKey = false;
        using var keys = shape.GetValueOrDefault("keys", new GArray()).AsGodotArray();
        var keyedTimes = new List<double>(keys.Count);
        foreach (var marker in keys)
        {
            using var key = marker.AsGodotDictionary();
            double stored = key["time"].AsDouble();
            keyedTimes.Add(stored);
            if (key.GetValueOrDefault(CompositeRoto.TrackedKey, false).AsBool()) continue;
            double at = timing?.CompositionTime(stored) ?? stored;
            if (direction * (at - start) > 1e-6 && direction * (at - limit) <= 0)
            {
                limit = at;
                boundaryKey = true;
            }
        }
        bool HasKey(double time)
        {
            double stored = timing?.SourceTime(time) ?? time;
            return keyedTimes.Exists(key => Math.Abs(key - stored) < .000001);
        }
        int freeKeys = 2048 - keys.Count - (HasKey(start) ? 0 : 1);
        if (freeKeys < 0) return Array.Empty<double>();
        var frames = new List<double>();
        for (int index = 1; index <= MaximumFrames; index++)
        {
            double time = timing is { } source && cadence != null
                ? source.CompositionTime(cadence.Offset(source.SourceTime(start), direction * index))
                : start + direction * index / fps;
            if (!double.IsFinite(time)) break;
            bool firstFrame = direction < 0 && !boundaryKey && Math.Abs(time - limit) < 1e-6;
            if (firstFrame) time = limit;
            else if (direction * (time - limit) >= -1e-6) break;
            if (!HasKey(time) && freeKeys-- <= 0) break;
            frames.Add(time);
            if (firstFrame) break;
        }
        return frames.ToArray();
    }

    internal readonly record struct Job(CompositeRoto.PathPose Pose, double[] Times);

    internal static async Task<Result[]> FollowLinked(CompositingWorkspace workspace, IReadOnlyList<Job> jobs,
        Func<double, double[]?> projection, Vector2 raster, double start, Action<int> progress, CancellationToken cancel)
    {
        var outputs = new List<Sample>[jobs.Count];
        var stopped = new string?[jobs.Count];
        for (int job = 0; job < jobs.Count; job++) outputs[job] = new List<Sample>(jobs[job].Times.Length);
        string unavailable = "The linked track has no reliable observation at this frame.";
        var initial = projection(start);
        var inverse = initial == null ? null : FootagePlanarSolver.Inverse(initial);
        for (int frame = 0; inverse != null; frame++)
        {
            cancel.ThrowIfCancellationRequested();
            double time = double.NaN;
            for (int job = 0; job < jobs.Count; job++)
                if (stopped[job] == null && frame < jobs[job].Times.Length)
                {
                    time = jobs[job].Times[frame];
                    break;
                }
            if (!double.IsFinite(time) || projection(time) is not { } current) break;
            var change = FootagePlanarSolver.Multiply(current, inverse);
            for (int job = 0; job < jobs.Count; job++)
            {
                if (stopped[job] != null || frame >= jobs[job].Times.Length) continue;
                if (MoveByProjection(jobs[job].Pose, raster, change) is { } pose)
                    outputs[job].Add(new(time, pose));
                else stopped[job] = "The linked track moved this contour through an invalid perspective.";
            }
            progress(frame + 1);
            if ((frame & 7) == 7) await workspace.ToSignal(workspace.GetTree(), SceneTree.SignalName.ProcessFrame);
        }
        var result = new Result[jobs.Count];
        for (int job = 0; job < jobs.Count; job++)
            result[job] = new Result(outputs[job], stopped[job] ??
                (outputs[job].Count < jobs[job].Times.Length ? unavailable : ""));
        return result;
    }

    private static CompositeRoto.PathPose? MoveByProjection(CompositeRoto.PathPose pose, Vector2 raster, double[] projection)
    {
        var placement = pose.Placement.Matrix(raster);
        var inverse = placement.AffineInverse();
        double AtPlane(Vector2 point) => projection[6] * point.X + projection[7] * point.Y + projection[8];
        double side = AtPlane(placement * pose.Points[0]);
        Vector2 Map(Vector2 point)
        {
            var placed = placement * point;
            return AtPlane(placed) * side > 0 ? inverse * FootagePlanarSolver.Map(projection, placed)
                : new Vector2(float.NaN, float.NaN);
        }
        int count = pose.Points.Length;
        var points = new Vector2[count];
        var incoming = new Vector2[count];
        var outgoing = new Vector2[count];
        for (int i = 0; i < count; i++)
        {
            var point = pose.Points[i];
            points[i] = Map(point);
            incoming[i] = Map(point + pose.In[i]) - points[i];
            outgoing[i] = Map(point + pose.Out[i]) - points[i];
            if (!points[i].IsFinite() || !incoming[i].IsFinite() || !outgoing[i].IsFinite()) return null;
        }
        return pose with { Points = points, In = incoming, Out = outgoing };
    }

    internal static async Task<Result[]> Follow(CompositingWorkspace workspace, CompositingEvaluator renderer,
        Resource backing, Resource original, Resource layer, IReadOnlyList<Job> jobs, double start,
        Action<int> progress, CancellationToken cancel, Func<double, CompositeRotoMapping>? mappingAt = null)
    {
        CompositeRotoMapping Mapping(double time) => mappingAt?.Invoke(time) ?? CompositeRotoMapping.At(renderer, original, layer, time);
        var startMapping = Mapping(start);
        var mapped = new CompositeRoto.PathPose[jobs.Count];
        var outputs = new List<Sample>[jobs.Count];
        var stopped = new string?[jobs.Count];
        var active = new List<int>(jobs.Count);
        var tracked = new CompositeRoto.PathPose?[jobs.Count];
        for (int job = 0; job < jobs.Count; job++)
        {
            mapped[job] = startMapping.Project(jobs[job].Pose, true);
            outputs[job] = new List<Sample>();
        }

        async Task<FootageLumaFrame?> Frame(double time)
        {
            ulong deadline = Time.GetTicksMsec() + 12000;
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                var buffer = renderer.evaluate(backing, time, false);
                if (buffer?.image is { } image) return CompositeTemporalAlignment.Proxy(image, buffer.alpha_association == "premultiplied");
                if (!CompositeSceneRenderHost.Pending(renderer.last_error) || Time.GetTicksMsec() >= deadline) return null;
                await workspace.ToSignal(workspace.GetTree(), SceneTree.SignalName.ProcessFrame);
            }
        }

        var before = await Frame(start);
        string failedFrame = before == null ? "The current source frame is unavailable." : "";
        for (int frame = 0; before != null; frame++)
        {
            cancel.ThrowIfCancellationRequested();
            active.Clear();
            for (int job = 0; job < jobs.Count; job++)
                if (stopped[job] == null && frame < jobs[job].Times.Length) active.Add(job);
            if (active.Count == 0) break;
            // Tracking ranges share the same start and cadence. Decode their common
            // frame only once, while letting each outline stop at its own next key.
            double time = jobs[active[0]].Times[frame];
            var next = await Frame(time);
            if (next == null)
            {
                failedFrame = "The next source frame is unavailable.";
                break;
            }
            var prior = before;
            await Task.Run(() =>
            {
                foreach (int job in active)
                {
                    cancel.ThrowIfCancellationRequested();
                    tracked[job] = CompositeRotoMotion.Follow(prior, next, mapped[job], 22, cancel);
                }
            }, cancel);
            cancel.ThrowIfCancellationRequested();

            var mapping = Mapping(time);
            foreach (int job in active)
            {
                if (tracked[job] is not { } poseInFrame)
                {
                    stopped[job] = "Tracking stopped where the image features changed.";
                    continue;
                }
                var pose = mapping.Project(poseInFrame, false, jobs[job].Pose.Placement);
                if (Array.Exists(pose.Points, point => !point.IsFinite()))
                {
                    stopped[job] = "The mask transform could not be followed.";
                    continue;
                }
                mapped[job] = poseInFrame;
                outputs[job].Add(new(time, pose));
            }
            progress(frame + 1);
            before = next;
        }

        var results = new Result[jobs.Count];
        for (int job = 0; job < jobs.Count; job++)
            results[job] = new Result(outputs[job], stopped[job] ??
                (outputs[job].Count < jobs[job].Times.Length ? failedFrame : ""));
        return results;
    }
}
