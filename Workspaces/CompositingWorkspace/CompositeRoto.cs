using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

internal static class CompositeRoto
{
    internal enum Interpolation { Linear, Smooth, Hold, Custom }
    internal enum Tangents { Corner, Independent, Smooth }

    internal readonly record struct Placement(Vector2 Offset = default, float Rotation = 0, Vector2? Scale = null, Vector2? Pivot = null)
    {
        internal Vector2 Size => Scale ?? Vector2.One;
        internal Vector2 Center => Pivot ?? Vector2.One / 2;

        internal Transform2D Matrix(Vector2 extent)
        {
            if (extent.X <= 0 || extent.Y <= 0) return Transform2D.Identity;
            var x = Vector2.Right.Rotated(Rotation) * Size.X * extent.X / extent;
            var y = Vector2.Down.Rotated(Rotation) * Size.Y * extent.Y / extent;
            return new Transform2D(x, y, Center + Offset - x * Center.X - y * Center.Y);
        }

        internal Placement Interpolate(Placement target, float weight)
        {
            var from = Pivot ?? target.Center;
            var to = target.Pivot ?? Center;
            return new Placement(Offset.Lerp(target.Offset, weight), Mathf.LerpAngle(Rotation, target.Rotation, weight),
                Size.Lerp(target.Size, weight), from.Lerp(to, weight));
        }
    }

    internal readonly record struct PathPose(Vector2[] Points, Vector2[] In, Vector2[] Out, float Feather, float Opacity,
        float[]? PointFeathers = null, float Falloff = 1, float Offset = 0, Interpolation Outgoing = Interpolation.Linear,
        string[]? PointIds = null, bool Closed = true, float StrokeWidth = .025f, int[]? PointModes = null,
        Placement Placement = default, bool Visible = true, Curve? Easing = null)
    {
        public float FeatherAt(int point)
        {
            float width = OverrideAt(point);
            return width >= 0 ? width : Feather;
        }
        internal float OverrideAt(int point) => PointFeathers is { } overrides && point >= 0 && point < overrides.Length
            ? overrides[point] : -1;
        internal Tangents ModeAt(int point) => PointModes != null && point < PointModes.Length
            ? (Tangents)Math.Clamp(PointModes[point], 0, (int)Tangents.Smooth)
            : In[point].IsZeroApprox() && Out[point].IsZeroApprox() ? Tangents.Corner : Tangents.Independent;

        internal PathPose WithTangents(int point, Tangents mode)
        {
            var incoming = In.ToArray();
            var outgoing = Out.ToArray();
            var modes = new int[Points.Length];
            for (int index = 0; index < modes.Length; index++) modes[index] = (int)ModeAt(index);
            modes[point] = (int)mode;
            if (mode == Tangents.Corner) incoming[point] = outgoing[point] = Vector2.Zero;
            if (mode == Tangents.Smooth || mode == Tangents.Independent &&
                incoming[point].IsZeroApprox() && outgoing[point].IsZeroApprox())
            {
                int prior = Closed ? (point + Points.Length - 1) % Points.Length : Math.Max(0, point - 1);
                int next = Closed ? (point + 1) % Points.Length : Math.Min(Points.Length - 1, point + 1);
                var along = Points[next] - Points[prior];
                var direction = outgoing[point].IsZeroApprox() ? -incoming[point].Normalized() : outgoing[point].Normalized();
                if (direction.IsZeroApprox()) direction = along.Normalized();
                float inLength = incoming[point].IsZeroApprox() ? Points[point].DistanceTo(Points[prior]) / 3 : incoming[point].Length();
                float outLength = outgoing[point].IsZeroApprox() ? Points[point].DistanceTo(Points[next]) / 3 : outgoing[point].Length();
                incoming[point] = -direction * inLength;
                outgoing[point] = direction * outLength;
            }
            return this with { In = incoming, Out = outgoing, PointModes = modes };
        }

        internal void MoveTangent(int point, bool incoming, Vector2 value)
        {
            var active = incoming ? In : Out;
            var opposite = incoming ? Out : In;
            active[point] = value;
            if (ModeAt(point) == Tangents.Smooth && !value.IsZeroApprox())
                opposite[point] = -value.Normalized() * opposite[point].Length();
        }

        internal PathPose WithPointFeather(int point, float width)
        {
            var widths = PointFeathers?.ToArray() ?? Enumerable.Repeat(-1f, Points.Length).ToArray();
            widths[point] = width < 0 ? -1 : FeatherWidth(width, Feather);
            return this with { PointFeathers = widths };
        }
    }
    internal const string Property = "roto_shapes";
    internal static bool IsGroup(Settings entry) => entry.GetValueOrDefault("children").VariantType == Variant.Type.Array;

    internal static Settings NewShape(string name)
    {
        return NewShape(name, new PathPose(
            [new Vector2(.32f, .3f), new Vector2(.69f, .3f), new Vector2(.69f, .71f), new Vector2(.32f, .71f)],
            new Vector2[4], new Vector2[4], .008f, 1));
    }

    internal static Settings NewShape(string name, PathPose pose)
    {
        var shape = new Settings { ["id"] = ActorData.new_id(), ["title"] = name, ["mode"] = 0 };
        Write(shape, pose);
        return shape;
    }

    internal static Settings NewEllipse(string name)
    {
        var center = new Vector2(.5f, .5f);
        var radius = new Vector2(.19f, .21f);
        const float circleTangent = .55228475f;
        Vector2[] points = [center + new Vector2(radius.X, 0), center + new Vector2(0, radius.Y),
            center - new Vector2(radius.X, 0), center - new Vector2(0, radius.Y)];
        Vector2[] outgoing = [new Vector2(0, radius.Y), new Vector2(-radius.X, 0),
            new Vector2(0, -radius.Y), new Vector2(radius.X, 0)];
        for (int i = 0; i < outgoing.Length; i++) outgoing[i] *= circleTangent;
        return NewShape(name, new PathPose(points, outgoing.Select(handle => -handle).ToArray(), outgoing, .008f, 1,
            PointModes: Enumerable.Repeat((int)Tangents.Smooth, 4).ToArray()));
    }

    private static PathPose Read(Settings data)
    {
        Vector2[] points = data.GetValueOrDefault("points", Array.Empty<Vector2>()).AsVector2Array();
        Vector2[] incoming = data.GetValueOrDefault("incoming", Array.Empty<Vector2>()).AsVector2Array();
        Vector2[] outgoing = data.GetValueOrDefault("outgoing", Array.Empty<Vector2>()).AsVector2Array();
        float[] widths = data.GetValueOrDefault("point_feathers", Array.Empty<float>()).AsFloat32Array();
        float falloff = data.GetValueOrDefault("feather_falloff", 1f).AsSingle();
        float offset = data.GetValueOrDefault("edge_offset", 0f).AsSingle();
        float opacity = data.GetValueOrDefault("opacity", 1f).AsSingle();
        int outgoingMode = Math.Clamp(data.GetValueOrDefault("interpolation", 0).AsInt32(), 0, (int)Interpolation.Custom);
        var curve = data.GetValueOrDefault("easing_curve", default(Variant));
        string[] ids = data.GetValueOrDefault("point_ids", Array.Empty<string>()).AsStringArray();
        int[] modes = data.GetValueOrDefault("point_modes", Array.Empty<int>()).AsInt32Array();
        var translation = data.GetValueOrDefault("translation", Vector2.Zero).AsVector2();
        var rotation = data.GetValueOrDefault("rotation", 0f).AsSingle();
        var scale = data.GetValueOrDefault("scale", Vector2.One).AsVector2();
        var pivot = data.GetValueOrDefault("pivot", new Vector2(float.NaN, float.NaN)).AsVector2();
        var placement = new Placement(translation.IsFinite() ? translation : Vector2.Zero,
            float.IsFinite(rotation) ? rotation : 0, scale.IsFinite() ? scale.Clamp(Vector2.One * .01f, Vector2.One * 20) : Vector2.One,
            pivot.IsFinite() ? pivot : null);
        if (!ValidIds(ids, points.Length))
            ids = Enumerable.Range(0, points.Length).Select(index => $"legacy-{points.Length}-{index}").ToArray();
        return new PathPose(points, incoming.Length == points.Length ? incoming : new Vector2[points.Length],
            outgoing.Length == points.Length ? outgoing : new Vector2[points.Length],
            FeatherWidth(data.GetValueOrDefault("feather", .008f).AsSingle(), .008f),
            float.IsFinite(opacity) ? Math.Clamp(opacity, 0, 1) : 1,
            widths.Length == points.Length ? widths.Select(width => width >= 0 ? FeatherWidth(width, -1) : -1).ToArray() : null,
            float.IsFinite(falloff) ? Math.Clamp(falloff, .25f, 4) : 1,
            float.IsFinite(offset) ? Math.Clamp(offset, -.25f, .25f) : 0, (Interpolation)outgoingMode, ids,
            data.GetValueOrDefault("closed", true).AsBool(), FeatherWidth(data.GetValueOrDefault("stroke_width", .025f).AsSingle(), .025f),
            modes.Length == points.Length ? modes : null, placement, data.GetValueOrDefault("visible", true).AsBool(),
            curve.VariantType == Variant.Type.Object ? curve.As<Curve>() : null);
    }

    private static void Write(Settings data, PathPose pose)
    {
        data["points"] = pose.Points;
        data["point_ids"] = ValidIds(pose.PointIds, pose.Points.Length) ? pose.PointIds! :
            Enumerable.Range(0, pose.Points.Length).Select(_ => ActorData.new_id()).ToArray();
        data["incoming"] = pose.In;
        data["outgoing"] = pose.Out;
        data["feather"] = pose.Feather;
        data["opacity"] = pose.Opacity;
        data["feather_falloff"] = pose.Falloff;
        data["edge_offset"] = pose.Offset;
        data["interpolation"] = (int)pose.Outgoing;
        data["closed"] = pose.Closed;
        data["stroke_width"] = pose.StrokeWidth;
        data["translation"] = pose.Placement.Offset;
        data["rotation"] = pose.Placement.Rotation;
        data["scale"] = pose.Placement.Size;
        if (pose.Placement.Pivot is { } pivot) data["pivot"] = pivot;
        else data.Remove("pivot");
        data["visible"] = pose.Visible;
        if (pose.Easing != null) data["easing_curve"] = pose.Easing;
        else data.Remove("easing_curve");
        if (pose.PointModes?.Length == pose.Points.Length) data["point_modes"] = pose.PointModes;
        else data.Remove("point_modes");
        if (pose.PointFeathers?.Any(width => width >= 0) == true) data["point_feathers"] = pose.PointFeathers;
        else data.Remove("point_feathers");
    }

    private static bool ValidIds(string[]? ids, int pointCount) => ids != null && ids.Length == pointCount &&
        ids.All(id => !string.IsNullOrEmpty(id)) && ids.Distinct(StringComparer.Ordinal).Count() == ids.Length;

    private static float FeatherWidth(float value, float fallback) => float.IsFinite(value) ? Math.Clamp(value, 0, .25f) : fallback;

    private static float BlendWidths(PathPose a, int first, PathPose b, int second, float t) =>
        a.OverrideAt(first) < 0 && b.OverrideAt(second) < 0 ? -1 : Mathf.Lerp(a.FeatherAt(first), b.FeatherAt(second), t);

    internal static PathPose At(Settings shape, double time) => At(shape, time, out _);

    internal static PathPose At(Settings shape, double time, out bool topologyHold)
    {
        topologyHold = false;
        using var keys = shape.GetValueOrDefault("keys", new GArray()).AsGodotArray();
        if (keys.Count == 0) return Read(shape);
        using var first = keys[0].AsGodotDictionary();
        if (!double.IsFinite(time) || time <= first["time"].AsDouble()) return Read(first);
        using var last = keys[^1].AsGodotDictionary();
        if (time >= last["time"].AsDouble()) return Read(last);
        int lo = 1, hi = keys.Count - 1;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            using var key = keys[mid].AsGodotDictionary();
            if (key["time"].AsDouble() < time) lo = mid + 1;
            else hi = mid;
        }
        using var right = keys[lo].AsGodotDictionary();
        var b = Read(right);
        double end = right["time"].AsDouble();
        if (time >= end) return b;
        using var left = keys[lo - 1].AsGodotDictionary();
        var a = Read(left);
        topologyHold = a.Closed != b.Closed || !a.PointIds!.SequenceEqual(b.PointIds!, StringComparer.Ordinal);
        if (a.Outgoing == Interpolation.Hold || topologyHold) return a;
        double start = left["time"].AsDouble();
        float t = (float)((time - start) / Math.Max(.000001, end - start));
        if (a.Outgoing == Interpolation.Smooth) t = t * t * (3 - 2 * t);
        else if (a.Outgoing == Interpolation.Custom && a.Easing is { PointCount: > 1 } curve)
        {
            float weight = curve.Sample(t);
            if (float.IsFinite(weight)) t = Math.Clamp(weight, 0, 1);
        }
        Vector2[] Blend(Vector2[] x, Vector2[] y) => x.Zip(y, (p, q) => p.Lerp(q, t)).ToArray();
        return new PathPose(Blend(a.Points, b.Points), Blend(a.In, b.In), Blend(a.Out, b.Out),
            Mathf.Lerp(a.Feather, b.Feather, t), Mathf.Lerp(a.Opacity, b.Opacity, t),
            a.PointFeathers == null && b.PointFeathers == null ? null :
                Enumerable.Range(0, a.Points.Length).Select(index => BlendWidths(a, index, b, index, t)).ToArray(),
            Mathf.Lerp(a.Falloff, b.Falloff, t), Mathf.Lerp(a.Offset, b.Offset, t), a.Outgoing, a.PointIds,
            a.Closed, Mathf.Lerp(a.StrokeWidth, b.StrokeWidth, t), a.PointModes,
            a.Placement.Interpolate(b.Placement, t), a.Visible, a.Easing);
    }

    internal const string TrackedKey = "tracked_pose";

    internal static void SetPose(Settings shape, PathPose pose, double time, bool insertKey = false, bool tracked = false)
    {
        if (!ValidIds(pose.PointIds, pose.Points.Length))
        {
            var prior = At(shape, time);
            if (prior.Points.Length == pose.Points.Length) pose = pose with { PointIds = prior.PointIds };
        }
        using var keys = shape.GetValueOrDefault("keys", new GArray()).AsGodotArray();
        if (!insertKey && keys.Count == 0) { Write(shape, pose); return; }
        int index = 0, end = keys.Count;
        while (index < end)
        {
            int middle = (index + end) / 2;
            using var marker = keys[middle].AsGodotDictionary();
            if (marker["time"].AsDouble() < time - .000001) index = middle + 1;
            else end = middle;
        }
        using var entry = new Settings { ["time"] = time };
        if (tracked) entry[TrackedKey] = true;
        Write(entry, pose);
        using var existing = index < keys.Count ? keys[index].AsGodotDictionary() : null;
        if (existing != null && Math.Abs(existing["time"].AsDouble() - time) < .000001) keys[index] = entry;
        else if (keys.Count < 2048) keys.Insert(index, entry);
        shape["keys"] = keys;
    }

    internal static (double? Previous, double? Current, double? Next) NearbyKeys(Settings shape, double time, double tolerance = .00051)
    {
        using var keys = shape.GetValueOrDefault("keys", new GArray()).AsGodotArray();
        double? previous = null, current = null, next = null;
        foreach (var value in keys)
        {
            using var key = value.AsGodotDictionary();
            double at = key["time"].AsDouble();
            if (at < time - tolerance) previous = at;
            else if (at > time + tolerance) { next = at; break; }
            else if (current == null || Math.Abs(at - time) < Math.Abs(current.Value - time)) current = at;
        }
        return (previous, current, next);
    }

    internal static void RemoveKey(Settings shape, double at)
    {
        using var keys = shape.GetValueOrDefault("keys", new GArray()).AsGodotArray();
        for (int index = 0; index < keys.Count; index++)
        {
            using var key = keys[index].AsGodotDictionary();
            if (key["time"].AsDouble() != at) continue;
            if (keys.Count == 1) Write(shape, Read(key));
            keys.RemoveAt(index);
            return;
        }
    }

    internal static string? InsertPoint(Settings shape, int edge, float t, double time = 0)
    {
        var active = At(shape, time);
        if (edge < 0 || edge >= active.Points.Length - (active.Closed ? 0 : 1) ||
            active.Points.Length >= 64 || !float.IsFinite(t)) return null;
        string first = active.PointIds![edge], last = active.PointIds[(edge + 1) % active.Points.Length];
        string id = ActorData.new_id();
        t = Math.Clamp(t, .001f, .999f);
        EditTopology(shape, pose =>
        {
            var ids = pose.PointIds!;
            int start = Array.IndexOf(ids, first);
            if (start < 0 || start >= pose.Points.Length - (pose.Closed ? 0 : 1) || pose.Points.Length >= 64) return pose;
            int end = (start + 1) % pose.Points.Length;
            if (!string.Equals(ids[end], last, StringComparison.Ordinal)) return pose;
            var a = pose.Points[start];
            var b = a + pose.Out[start];
            var d = pose.Points[end];
            var c = d + pose.In[end];
            var ab = a.Lerp(b, t);
            var bc = b.Lerp(c, t);
            var cd = c.Lerp(d, t);
            var left = ab.Lerp(bc, t);
            var right = bc.Lerp(cd, t);
            var p = left.Lerp(right, t);
            pose.Out[start] = ab - a;
            pose.In[end] = cd - d;
            int slot = start + 1;
            T[] Insert<T>(T[] array, T value) => array.Take(slot).Append(value).Concat(array.Skip(slot)).ToArray();
            var widths = pose.PointFeathers;
            if (widths != null)
                widths = Insert(widths, BlendWidths(pose, start, pose, end, t));
            return pose with
            {
                Points = Insert(pose.Points, p), In = Insert(pose.In, left - p), Out = Insert(pose.Out, right - p),
                PointFeathers = widths, PointIds = Insert(ids, id),
                PointModes = pose.PointModes == null ? null : Insert(pose.PointModes, (int)Tangents.Smooth)
            };
        });
        return id;
    }

    internal static void RemovePoint(Settings shape, int index, double time = 0)
    {
        var active = At(shape, time);
        if (index < 0 || index >= active.Points.Length || active.Points.Length <= (active.Closed ? 3 : 2)) return;
        string id = active.PointIds![index];
        EditTopology(shape, pose =>
        {
            int slot = Array.IndexOf(pose.PointIds!, id);
            if (slot < 0 || pose.Points.Length <= (pose.Closed ? 3 : 2)) return pose;
            T[] Remove<T>(T[] values) => values.Where((_, i) => i != slot).ToArray();
            return pose with
            {
                Points = Remove(pose.Points), In = Remove(pose.In), Out = Remove(pose.Out),
                PointFeathers = pose.PointFeathers == null ? null : Remove(pose.PointFeathers),
                PointIds = Remove(pose.PointIds!),
                PointModes = pose.PointModes == null ? null : Remove(pose.PointModes)
            };
        });
    }

    private static void EditTopology(Settings shape, Func<PathPose, PathPose> edit)
    {
        Write(shape, edit(Read(shape)));
        using var keys = shape.GetValueOrDefault("keys", new GArray()).AsGodotArray();
        foreach (var value in keys)
        {
            using var key = value.AsGodotDictionary();
            Write(key, edit(Read(key)));
        }
    }

    internal static Vector2[] Outline(PathPose pose) => SampleOutline(pose).Select(sample => sample.Position).ToArray();

    private readonly record struct OutlineSample(Vector2 Position, float Feather);
    private readonly record struct OutlineEdge(Vector2 Start, Vector2 End, Vector2 Direction, float SquaredLength,
        float Left, float Right, float Top, float Bottom, float FirstFeather, float LastFeather);

    private static List<OutlineSample> SampleOutline(PathPose pose, Transform2D? raster = null)
    {
        var samples = new List<OutlineSample>(pose.Points.Length * 6);
        for (int index = 0; index < pose.Points.Length - (pose.Closed ? 0 : 1); index++)
        {
            int end = (index + 1) % pose.Points.Length;
            var a = pose.Points[index];
            var b = a + pose.Out[index];
            var d = pose.Points[end];
            var c = d + pose.In[end];
            float firstFeather = pose.FeatherAt(index), lastFeather = pose.FeatherAt(end);
            if (raster is { } transform)
            {
                Tessellate(transform * a, transform * b, transform * c, transform * d, firstFeather, lastFeather, 0, samples);
                continue;
            }
            int subdivisions = pose.Out[index].IsZeroApprox() && pose.In[end].IsZeroApprox() && firstFeather == lastFeather ? 1 : 12;
            for (int step = 0; step < subdivisions; step++)
            {
                float t = (float)step / subdivisions, u = 1 - t;
                var position = a * (u * u * u) + b * (3 * u * u * t) + c * (3 * u * t * t) + d * (t * t * t);
                samples.Add(new(position, Mathf.Lerp(firstFeather, lastFeather, t)));
            }
        }
        if (!pose.Closed && pose.Points.Length > 0)
        {
            var last = pose.Points[^1];
            samples.Add(new(raster is { } transform ? transform * last : last, pose.FeatherAt(pose.Points.Length - 1)));
        }
        return samples;
    }

    private static void Tessellate(Vector2 a, Vector2 b, Vector2 c, Vector2 d, float firstFeather, float lastFeather,
        int depth, List<OutlineSample> samples)
    {
        var delta = d - a;
        float length = delta.LengthSquared();
        float Distance(Vector2 point)
        {
            var relative = point - a;
            float t = length > 0 ? Math.Clamp(relative.Dot(delta) / length, 0, 1) : 0;
            return (relative - delta * t).LengthSquared();
        }
        bool flat = Distance(b) < .09f && Distance(c) < .09f;
        if (depth >= 6 || flat && (depth >= 3 || firstFeather == lastFeather))
        {
            samples.Add(new(a, firstFeather));
            return;
        }
        var ab = (a + b) / 2;
        var bc = (b + c) / 2;
        var cd = (c + d) / 2;
        var abc = (ab + bc) / 2;
        var bcd = (bc + cd) / 2;
        var middle = (abc + bcd) / 2;
        float feather = (firstFeather + lastFeather) / 2;
        Tessellate(a, ab, abc, middle, firstFeather, feather, depth + 1, samples);
        Tessellate(middle, bcd, cd, d, feather, lastFeather, depth + 1, samples);
    }

    internal static Image Render(Vector2I size, GArray shapes, double time)
    {
        int width = size.X, height = size.Y;
        var alpha = new float[checked(width * height)];
        Rasterize(size, shapes, time, alpha, includeGroups: true);
        var bytes = new byte[checked(alpha.Length * 4 * sizeof(float))];
        var matrix = MemoryMarshal.Cast<byte, float>(bytes.AsSpan());
        for (int i = 0; i < alpha.Length; i++)
        {
            matrix[i * 4] = matrix[i * 4 + 1] = matrix[i * 4 + 2] = 1;
            matrix[i * 4 + 3] = alpha[i];
        }
        return Image.CreateFromData(width, height, false, Image.Format.Rgbaf, bytes);
    }

    private static bool Rasterize(Vector2I size, GArray shapes, double time, float[] alpha, bool includeGroups)
    {
        int width = size.X, height = size.Y;
        float[]? groupAlpha = null;
        bool drawn = false;
        foreach (var item in shapes)
        {
            if (item.VariantType != Variant.Type.Dictionary) continue;
            using var shape = item.AsGodotDictionary();
            int mode = shape.GetValueOrDefault("mode", 0).AsInt32();
            bool invert = shape.GetValueOrDefault("invert", false).AsBool();
            if (IsGroup(shape))
            {
                if (!shape.GetValueOrDefault("visible", true).AsBool()) continue;
                if (!includeGroups) continue;
                using var members = shape["children"].AsGodotArray();
                if (members.Count == 0) continue;
                if (groupAlpha == null) groupAlpha = new float[alpha.Length];
                else Array.Clear(groupAlpha);
                if (!Rasterize(size, members, time, groupAlpha, includeGroups: false)) continue;
                float groupOpacity = shape.GetValueOrDefault("opacity", 1f).AsSingle();
                groupOpacity = float.IsFinite(groupOpacity) ? Math.Clamp(groupOpacity, 0, 1) : 1;
                if (!drawn && mode is 2 or 5 or 6) mode = 0;
                for (int index = 0; index < alpha.Length; index++)
                    alpha[index] = Combine(alpha[index], (invert ? 1 - groupAlpha[index] : groupAlpha[index]) * groupOpacity, mode);
                drawn = true;
                continue;
            }
            var pose = At(shape, time);
            if (!pose.Visible || pose.Points.Length < (pose.Closed ? 3 : 2) || pose.Points.Length > 64 || pose.Points.Any(point => !point.IsFinite()) ||
                pose.In.Any(point => !point.IsFinite()) || pose.Out.Any(point => !point.IsFinite())) continue;
            int extent = Math.Min(width, height);
            var placement = pose.Placement.Matrix(size);
            var raster = new Transform2D(placement.X * (Vector2)size, placement.Y * (Vector2)size, placement.Origin * (Vector2)size);
            var outline = SampleOutline(pose, raster).Select(sample =>
                new OutlineSample(sample.Position, Math.Max(.5f, sample.Feather * extent))).ToArray();
            float margin = outline.Max(sample => sample.Feather);
            float radius = pose.Closed ? 0 : pose.StrokeWidth * extent / 2;
            float offset = pose.Offset * extent, reach = margin + Math.Abs(offset) + radius;
            Vector2 boundMin = outline.Select(sample => sample.Position).Aggregate((a, b) => a.Min(b)) - Vector2.One * reach;
            Vector2 boundMax = outline.Select(sample => sample.Position).Aggregate((a, b) => a.Max(b)) + Vector2.One * reach;
            int x0 = Math.Clamp((int)Math.Floor(boundMin.X), 0, width);
            int y0 = Math.Clamp((int)Math.Floor(boundMin.Y), 0, height);
            int x1 = Math.Clamp((int)Math.Ceiling(boundMax.X), 0, width);
            int y1 = Math.Clamp((int)Math.Ceiling(boundMax.Y), 0, height);
            var edges = new OutlineEdge[outline.Length - (pose.Closed ? 0 : 1)];
            for (int index = 0; index < edges.Length; index++)
            {
                var first = outline[index];
                var last = outline[(index + 1) % outline.Length];
                var a = first.Position;
                var b = last.Position;
                var direction = b - a;
                edges[index] = new(a, b, direction, Math.Max(.000001f, direction.LengthSquared()),
                    Math.Min(a.X, b.X) - reach, Math.Max(a.X, b.X) + reach,
                    Math.Min(a.Y, b.Y) - reach, Math.Max(a.Y, b.Y) + reach, first.Feather, last.Feather);
            }
            if (!drawn && mode is 2 or 5 or 6) mode = 0;
            drawn = true;
            if (mode is 2 or 5 or 6 or 8 || invert)
            {
                Outside(0, y0 * width);
                Outside(y1 * width, (height - y1) * width);
            }
            var crossings = new List<float>();
            var nearest = new float[x1 - x0];
            var widths = new float[nearest.Length];
            for (int row = y0; row < y1; row++)
            {
                if (mode is 2 or 5 or 6 or 8 || invert)
                {
                    Outside(row * width, x0);
                    Outside(row * width + x1, width - x1);
                }
                float y = row + .5f;
                crossings.Clear();
                Array.Fill(nearest, reach * reach);
                Array.Fill(widths, margin);
                foreach (var edge in edges)
                {
                    var a = edge.Start;
                    var b = edge.End;
                    if (pose.Closed && (a.Y > y) != (b.Y > y)) crossings.Add(a.X + (b.X - a.X) * (y - a.Y) / (b.Y - a.Y));
                    if (y < edge.Top || y > edge.Bottom) continue;
                    int start = Math.Max(x0, (int)Math.Ceiling(edge.Left - .5f));
                    int end = Math.Min(x1 - 1, (int)Math.Floor(edge.Right - .5f));
                    for (int column = start; column <= end; column++)
                    {
                        int slot = column - x0;
                        var point = new Vector2(column + .5f, y);
                        float t = Math.Clamp((point - a).Dot(edge.Direction) / edge.SquaredLength, 0, 1);
                        float distance = point.DistanceSquaredTo(a + edge.Direction * t);
                        if (distance >= nearest[slot]) continue;
                        nearest[slot] = distance;
                        widths[slot] = Mathf.Lerp(edge.FirstFeather, edge.LastFeather, t);
                    }
                }
                crossings.Sort();
                int crossing = 0;
                for (int column = x0; column < x1; column++)
                {
                    float x = column + .5f;
                    while (crossing < crossings.Count && crossings[crossing] <= x) crossing++;
                    bool inside = (crossing & 1) != 0;
                    int slot = column - x0;
                    float feather = widths[slot];
                    float distance = MathF.Sqrt(nearest[slot]);
                    float d = (pose.Closed ? distance * (inside ? 1 : -1) : radius - distance) + offset;
                    float coverage = Mathf.SmoothStep(-feather, feather, d);
                    if (pose.Falloff != 1 && coverage is > 0 and < 1)
                    {
                        float signed = 2 * coverage - 1;
                        coverage = .5f + .5f * MathF.CopySign(MathF.Pow(Math.Abs(signed), pose.Falloff), signed);
                    }
                    coverage = (invert ? 1 - coverage : coverage) * pose.Opacity;
                    int index = row * width + column;
                    alpha[index] = Combine(alpha[index], coverage, mode);
                }
            }

            void Outside(int start, int length)
            {
                if (!invert) Array.Clear(alpha, start, length);
                else
                    for (int index = start; index < start + length; index++)
                        alpha[index] = Combine(alpha[index], pose.Opacity, mode);
            }
        }
        return drawn;
    }

    private static float Combine(float under, float shape, int mode) => mode switch
    {
        1 => under * (1 - shape),
        2 => under * shape,
        3 => Math.Max(under, shape),
        4 => under * (1 - shape) + shape * (1 - under),
        5 => under * shape,
        6 => Math.Min(under, shape),
        7 => Math.Max(under, shape),
        8 => shape,
        9 => Math.Min(1, under + shape),
        10 => Math.Max(0, under - shape),
        _ => under + (1 - under) * shape
    };
}
