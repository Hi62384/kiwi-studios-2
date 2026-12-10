using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class SurfaceGrowthGeometry
{
    internal static readonly (string Name, string[] Fields)[] ResetChannels =
    {
        ("All brush edits", Array.Empty<string>()),
        ("Length", new[] { "length", "trim_fraction", "trim_curve", "trim_length", "trim_nominal", "trim_guide_reference" }),
        ("Direction and shape", new[] { "direction", "offset", "width" }),
        ("Curl", new[] { "curl", "frequency" }),
        ("Clump", new[] { "clump", "clump_target", "clump_id", "clump_start", "clump_end", "clump_variation" }),
        ("Density", new[] { "density" }),
        ("Color", new[] { "color" })
    };

    public void build_grid(GodotObject data)
    {
        var grid = Dict(data, "candidate_grid"); if (grid.Count > 0) return;
        var roots = data.Get("roots").AsGodotArray(); float size = data.Get("grid_size").AsSingle();
        if (!float.IsFinite(size) || size <= 0) return;
        for (int i = 0; i < roots.Count; i++)
        {
            var position = roots[i].AsGodotDictionary()["position"].AsVector3();
            if (!position.IsFinite()) continue;
            var scaled = position / size;
            if (!scaled.IsFinite() || Math.Abs((double)scaled.X) >= int.MaxValue - 32.0 || Math.Abs((double)scaled.Y) >= int.MaxValue - 32.0 || Math.Abs((double)scaled.Z) >= int.MaxValue - 32.0) continue;
            var cell = (Vector3I)scaled.Floor();
            if (!grid.ContainsKey(cell)) grid[cell] = new GArray(); grid[cell].AsGodotArray().Add(i);
        }
    }
    public Godot.Collections.Array<int> query(GodotObject data, Vector3 center, double localRadius)
    {
        var result = new Godot.Collections.Array<int>();
        if (!center.IsFinite() || !double.IsFinite(localRadius) || localRadius < 0) return result;
        var roots = data.Get("roots").AsGodotArray();
        float size = data.Get("grid_size").AsSingle();
        var scaledCenter = size > 0 ? center / size : Vector3.Zero;
        if (!float.IsFinite(size) || size <= 0 || localRadius / size > 12 || !scaledCenter.IsFinite() ||
            Math.Abs((double)scaledCenter.X) >= int.MaxValue - 64.0 || Math.Abs((double)scaledCenter.Y) >= int.MaxValue - 64.0 || Math.Abs((double)scaledCenter.Z) >= int.MaxValue - 64.0)
        {
            for (int i = 0; i < roots.Count; i++) if (GrowthDistance(roots[i].AsGodotDictionary()["position"].AsVector3(), center) <= localRadius) result.Add(i);
            return result;
        }
        build_grid(data); int extent = (int)Math.Ceiling(localRadius / size); var cell = (Vector3I)scaledCenter.Floor();
        var grid = Dict(data, "candidate_grid");
        for (int x = -extent; x <= extent; x++) for (int y = -extent; y <= extent; y++) for (int z = -extent; z <= extent; z++)
        {
            if (!grid.TryGetValue(cell + new Vector3I(x, y, z), out var values)) continue;
            foreach (var value in values.AsGodotArray()) { int i = value.AsInt32(); if ((uint)i < (uint)roots.Count && GrowthDistance(roots[i].AsGodotDictionary()["position"].AsVector3(), center) <= localRadius) result.Add(i); }
        }
        return result;
    }
    public int apply_at(GodotObject tool, GodotObject data, Vector3 center, Vector3 movement, Vector3 normal, bool invert,
        int mirrorAxis = -1, float mirrorPlane = 0, int mirrorSide = 0, bool includePlane = true)
        => ApplyBrush(tool, data, center, movement, normal, invert, mirrorAxis, mirrorPlane, mirrorSide, includePlane);

    // Brush coordinates are in the posed surface for the visible dab and
    // in the authored surface for its rest-space symmetric counterpart.
    // The rest-space grid remains valid across animated poses; the posed
    // candidate array is bounded by the existing root budget.
    internal int ApplyBrush(GodotObject tool, GodotObject data, Vector3 center, Vector3 movement, Vector3 normal, bool invert,
        int mirrorAxis = -1, float mirrorPlane = 0, int mirrorSide = 0, bool includePlane = true,
        Vector3[]? brushPoints = null, Vector3[]? posedAnchors = null, bool checkVisibility = true)
    {
        ulong started = Time.GetTicksUsec();
        float radius = tool.Get("radius").AsSingle();
        if (!center.IsFinite() || !movement.IsFinite() || !normal.IsFinite() || !float.IsFinite(radius) || radius <= 0) return 0;
        var roots = data.Get("roots").AsGodotArray();
        if (brushPoints != null && (posedAnchors == null || posedAnchors.Length != roots.Count)) return 0;
        var indices = brushPoints == null ? query(data, center, radius) : new Godot.Collections.Array<int>();
        if (brushPoints != null)
            for (int i = 0; i < posedAnchors!.Length; i++)
                if (GrowthDistance(posedAnchors[i], center) <= radius) indices.Add(i);
        int count = 0;
        _settings.prepare_regions(data);
        Vector3[] source = data.Get("source_points").AsVector3Array();
        Vector3[] framePoints = brushPoints ?? source;
        Vector3 Position(int index, Settings root) => posedAnchors != null && brushPoints != null ? posedAnchors[index] : root["position"].AsVector3();
        string kind = tool.Get("tool").AsString(); var settings = Dict(data, "settings");
        bool resetting = kind == "Reset region";
        int resetChannel = resetting ? Math.Clamp(tool.Get("reset_channel").AsInt32(), 0, ResetChannels.Length - 1) : 0;
        var mask = tool is KiwiGroomTool groom && data is KiwiSurfaceGrowthData growth ? groom.MaskFor(growth) : null;
        bool InsideMask(Settings root)
        {
            if (mask != null && !mask.Contains(root["id"].AsInt64())) return false;
            if (mirrorAxis < 0) return true;
            float side = (root["position"].AsVector3()[mirrorAxis] - mirrorPlane) * mirrorSide;
            return includePlane ? side >= 0 : side > 0;
        }
        if (mask is { Count: 0 }) return 0;
        var protectedFaces = new HashSet<int>(data.Get("protected_faces").AsInt32Array());
        bool through = tool.Get("through").AsBool(), replace = tool.Get("replace").AsBool(), targetCut = tool.Get("target_cut").AsBool();
        float strength = tool.Get("strength").AsSingle(), falloff = tool.Get("falloff").AsSingle(), value = tool.Get("value").AsSingle(), frequency = tool.Get("frequency").AsSingle(), sign = invert ? -1 : 1;
        var metric = tool.Get("distance_metric").AsBasis();
        var normalMetric = metric.IsFinite() && metric.Determinant() != 0 ? metric.Inverse().Transposed() : Basis.Identity;
        var brushNormal = (normalMetric * normal).Normalized();
        var canvas = tool.Get("canvas").As<Control>(); var triangles = tool.Get("occlusion_mesh").As<TriangleMesh>() ?? tool.Get("triangle_mesh").As<TriangleMesh>(); var hit = Dict(tool, "last_hit");
        Vector3[]? posed = null; Transform3D surfaceWorld = Transform3D.Identity, surfaceInverse = Transform3D.Identity;
        if (checkVisibility && !through && canvas != null && triangles != null && hit.Count > 0)
        { posed = hit["points"].AsVector3Array(); surfaceWorld = hit["transform"].AsTransform3D(); surfaceInverse = surfaceWorld.AffineInverse(); }
        var brushMembership = new Dictionary<int, bool>();
        bool InBrush(int index, Settings root)
        {
            if (brushMembership.TryGetValue(index, out bool cached)) return cached;
            if (!InsideMask(root)) return brushMembership[index] = false;
            if (!through)
            {
                var localNormal = brushPoints != null ? point_frame(data, root, framePoints).Basis.Y : root["normal"].AsVector3();
                var rootNormal = (normalMetric * localNormal).Normalized();
                if (!rootNormal.IsFinite() || !brushNormal.IsFinite() || rootNormal.IsZeroApprox() ||
                    brushNormal.IsZeroApprox() || rootNormal.Dot(brushNormal) < .1f) return brushMembership[index] = false;
            }
            var position = Position(index, root);
            if (!position.IsFinite() || (metric * (position - center)).Length() > radius) return brushMembership[index] = false;
            if (posed == null) return brushMembership[index] = true;
            Vector3 point = point_frame(data, root, posed).Origin;
            var camera = canvas!.Get("camera").As<Camera3D>();
            Vector3 worldPoint = surfaceWorld * point;
            if (camera.IsPositionBehind(worldPoint)) return brushMembership[index] = false;
            using var screenRay = _picking.ray(canvas, _picking.project(canvas, worldPoint));
            Vector3 origin = surfaceInverse * screenRay["origin"].AsVector3();
            var direction = point - origin;
            if (direction.IsZeroApprox()) return brushMembership[index] = true;
            using var visible = triangles!.IntersectRay(origin, direction.Normalized());
            return brushMembership[index] = visible.Count == 0 || origin.DistanceTo(visible["position"].AsVector3()) + Math.Max(.0001f, radius * .01f) >= direction.Length();
        }
        Vector3 averageDirection = Vector3.Zero, averageOffset = Vector3.Zero; double averageLength = 0, averageDensity = 0;
        if (kind == "Smooth" && indices.Count > 0)
        {
            double totalWeight = 0;
            foreach (int index in indices)
            {
                using var root = roots[index].AsGodotDictionary();
                if (!InBrush(index, root) || protectedFaces.Contains(root["face"].AsInt32())) continue;
                using var edit = Style(data, root, ResolvedSettings(data, root));
                if (Get(edit, "locked", false).AsBool()) continue;
                var frame = point_frame(data, root, framePoints);
                float distance = (metric * (Position(index, root) - center)).Length() / radius;
                float sampleWeight = Mathf.Pow(Math.Clamp(1 - distance, 0, 1), Mathf.Lerp(.05f, 4, falloff));
                if (sampleWeight <= 0) continue;
                averageDirection += frame.Basis * Get(edit, "direction", Vector3.Up).AsVector3() * sampleWeight;
                averageOffset += frame.Basis * Get(edit, "offset", Vector3.Zero).AsVector3() * sampleWeight;
                averageLength += edit["length"].AsDouble() * sampleWeight;
                averageDensity += edit["density"].AsDouble() * sampleWeight;
                totalWeight += sampleWeight;
            }
            if (totalWeight <= 0) return 0;
            averageDirection = averageDirection.Normalized(); averageOffset /= (float)totalWeight; averageLength /= totalWeight; averageDensity /= totalWeight;
        }
        var pending = Dict(data, "pending"); var dirty = Dict(data, "dirty_chunks");
        foreach (int index in indices)
        {
            using var root = roots[index].AsGodotDictionary();
            if (!InBrush(index, root)) continue;
            if (protectedFaces.Contains(root["face"].AsInt32()) && kind != "Protect") continue;
            Vector3 position = Position(index, root); float distance = (metric * (position - center)).Length() / radius;
            if (distance > 1) continue;
            float weight = resetting ? 1 : strength * Mathf.Pow(Math.Clamp(1 - distance, 0, 1), Mathf.Lerp(.05f, 4, falloff)); if (weight < .0001f) continue;
            string id = root["id"].AsInt64().ToString(System.Globalization.CultureInfo.InvariantCulture); using var edit = Style(data, root, ResolvedSettings(data, root)); var frame = point_frame(data, root, framePoints); Basis inverse = frame.Basis.Inverse();
            Vector3 delta = inverse * movement, offset = Get(edit, "offset", Vector3.Zero).AsVector3(), direction = Get(edit, "direction", Vector3.Up).AsVector3();
            float length = edit["length"].AsSingle(), density = edit["density"].AsSingle(); var change = new Settings();
            switch (kind)
            {
                case "Color paint": change["color"] = Get(edit, "color", Colors.White).AsColor().Lerp(invert ? Colors.White : tool.Get("paint_color").AsColor(), weight); break;
                case "Brush": change["offset"] = offset + delta * weight * sign; break;
                case "Comb": if (delta.IsFinite() && delta.LengthSquared() > 0) change["direction"] = direction.Slerp(delta.Normalized(), Math.Clamp(weight, 0, 1)).Normalized(); break;
                case "Cut": change["length"] = Math.Max(0, targetCut ? Mathf.Lerp(length, invert ? Math.Max(length, value) : Math.Min(length, value), weight) : length - weight * Math.Max(.01f, value) * sign); break;
                case "Grow": change["length"] = Math.Max(0, length + weight * Math.Max(.01f, value) * sign); break;
                case "Length": change["length"] = Math.Max(0, replace ? Mathf.Lerp(length, value, weight) : length + value * weight * sign); break;
                case "Curl":
                    if (Get(settings, "type", 0).AsInt32() == 2) change["offset"] = offset + new Vector3(0, 0, value * weight * sign);
                    else { change["curl"] = Math.Clamp(Get(edit, "curl", 0).AsSingle() + weight * sign, -4, 4); change["frequency"] = frequency; } break;
                case "Clump":
                    float gridSize = Math.Max(.02f, value);
                    // Keep clump membership stable in the saved rest space.
                    Vector3 restPosition = root["position"].AsVector3();
                    Vector3 clumpCenter = restPosition.Snapped(Vector3.One * gridSize);
                    var restInverse = point_frame(data, root, source).Basis.Inverse();
                    change["clump"] = Math.Clamp(Get(edit, "clump", 0).AsSingle() + weight * sign, 0, 1); change["clump_target"] = restInverse * (clumpCenter - restPosition) + Vector3.Up * length; change["clump_id"] = ((Vector3I)(clumpCenter / gridSize)).ToString();
                    change["clump_start"] = tool.Get("clump_start"); change["clump_end"] = tool.Get("clump_end"); change["clump_variation"] = tool.Get("clump_variation"); break;
                case "Density": change["density"] = Math.Clamp(replace ? Mathf.Lerp(density, value, weight) : density + weight * sign, 0, 1); break;
                case "Smooth":
                    change["offset"] = offset.Lerp(inverse * averageOffset, weight);
                    var smoothedDirection = direction.Lerp(inverse * averageDirection, weight);
                    change["direction"] = smoothedDirection.IsZeroApprox() ? direction : smoothedDirection.Normalized();
                    change["length"] = Mathf.Lerp(length, (float)averageLength, weight);
                    change["density"] = Mathf.Lerp(density, (float)averageDensity, weight);
                    break;
                case "Relax": change["offset"] = offset.Lerp(Vector3.Zero, weight); change["curl"] = Mathf.Lerp(Get(edit, "curl", 0).AsSingle(), 0, weight); change["direction"] = direction.Lerp(Vector3.Up, weight).Normalized(); break;
                case "Part":
                    // A part has a tangent and two sides. Do not create an
                    // arbitrary direction on its centerline or on a click.
                    var axis = movement.Normalized();
                    if (axis.IsZeroApprox()) break;
                    var away = position - center;
                    away -= axis * away.Dot(axis);
                    away -= frame.Basis.Y * away.Dot(frame.Basis.Y);
                    if (away.LengthSquared() <= radius * radius * 1e-10f) break;
                    var targetDirection = (Vector3.Up + inverse * away.Normalized() * sign).Normalized();
                    change["direction"] = direction.Lerp(targetDirection, Math.Clamp(weight * 2, 0, 1)).Normalized();
                    break;
                case "Feather width": change["width"] = Math.Max(.001f, Get(edit, "width", Get(settings, "width", .14)).AsSingle() + weight * value * sign); break;
                case "Spread": change["offset"] = offset + inverse * (position - center) * weight * sign; break;
                case "Protect":
                    if (Get(edit, "locked", false).AsBool() != !invert) change["locked"] = !invert;
                    break;
                case "Reset region": change["reset_channel"] = resetChannel; break;
            }
            // Growing a strand cut exactly to its root must restore a
            // nonzero visible curve, not keep a zero trim fraction forever.
            if (change.TryGetValue("length", out var nextLength) && nextLength.AsDouble() > 0 &&
                Get(edit, "trim_fraction", 1).AsDouble() <= 1e-7)
            {
                change["trim_fraction"] = 1.0;
                change["trim_nominal"] = false;
            }
            if (change.Count == 0 || Get(edit, "locked", false).AsBool() && kind != "Protect") continue;
            if (!pending.ContainsKey(id)) pending[id] = new Settings();
            using var pendingEdit = pending[id].AsGodotDictionary();
            if (resetting)
            {
                int first = resetChannel == 0 ? 1 : resetChannel;
                int last = resetChannel == 0 ? ResetChannels.Length - 1 : resetChannel;
                for (int channel = first; channel <= last; channel++)
                    foreach (string field in ResetChannels[channel].Fields) pendingEdit.Remove(field);
            }
            // A later brush gesture may deliberately edit an individually
            // trimmed/locked/painted strand. Track only the conflicting
            // fields so the preview and commit respect the user's last edit.
            if (!resetting && Dict(data, "individual").TryGetValue(id, out var direct))
            {
                using var own = direct.AsGodotDictionary();
                var fields = new HashSet<string>(Get(pendingEdit, "_direct_fields", Array.Empty<string>()).AsStringArray(), StringComparer.Ordinal);
                foreach (var field in change.Keys)
                    if (own.ContainsKey(field)) fields.Add(field.AsString());
                if (fields.Count > 0)
                {
                    var sorted = new string[fields.Count]; fields.CopyTo(sorted); Array.Sort(sorted, StringComparer.Ordinal);
                    pendingEdit["_direct_fields"] = sorted;
                }
            }
            pendingEdit.Merge(change, true); dirty[index / 128] = true; count++;
        }
        if (count > 0) data.Set("revision", data.Get("revision").AsInt64() + 1);
        data.Set("groom_usec", Time.GetTicksUsec() - started); tool.Set("touched", tool.Get("touched").AsInt64() + count); return count;
    }
}
