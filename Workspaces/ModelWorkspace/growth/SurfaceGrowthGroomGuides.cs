using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

public partial class SurfaceGrowthGeometry
{
    private readonly ModelViewportPicking _picking = new();
    private static readonly Color[] GuideAxisColors = { new("f2757a"), new("80df9a"), new("79adff") };
    private static void Invalidate(GodotObject data) { data.Set("revision", data.Get("revision").AsInt64() + 1); data.Set("render_cache", default(Variant)); }
    private static string RootId(Settings root) => root["id"].AsInt64().ToString(System.Globalization.CultureInfo.InvariantCulture);
    private static Action<Settings, Settings?> GuideSetter(RefCounted session, string id)
    {
        var reference = GodotObject.WeakRef(session) ?? throw new InvalidOperationException("Cannot retain guide history owner.");
        return (guides, groom) =>
        {
            var current = reference.GetRef().As<RefCounted>(); if (current == null) return;
            var target = current.Get("document").As<Resource>().Call("component", id).As<Resource>(); if (target?.Get("growth").As<Resource>() is not Resource data) return;
            data.Set("guides", guides.Duplicate(true)); if (groom != null) data.Set("groom", groom.Duplicate(true)); Invalidate(data);
        };
    }
    public void create_guide(GodotObject tool, int rootIndex)
    {
        var component = item(tool); if (component?.Get("growth").As<Resource>() is not Resource data) return;
        var roots = data.Get("roots").AsGodotArray(); if (rootIndex < 0 || rootIndex >= roots.Count) return;
        using var root = roots[rootIndex].AsGodotDictionary();
        using var guides = Dict(data, "guides");
        foreach (var entry in guides)
        {
            using var existing = entry.Value.AsGodotDictionary();
            if (Get(existing, "root", -1).AsInt64() != root["id"].AsInt64()) continue;
            tool.Set("selected_guide", entry.Key);
            tool.Set("selected_root", root["id"]);
            return;
        }
        _settings.prepare_regions(data);
        var allowed = tool is KiwiGroomTool groomTool && data is KiwiSurfaceGrowthData growth ? groomTool.MaskFor(growth) : null;
        var protectedFaces = new HashSet<int>(data.Get("protected_faces").AsInt32Array());
        if ((allowed != null && !allowed.Contains(root["id"].AsInt64())) || GuideProtected(data, root, protectedFaces)) return;
        using var guide = new Settings { ["root"] = root["id"], ["points"] = curve(data, root, -1), ["influence"] = 1.0, ["locked"] = false, ["group"] = "" };
        InsertGuide(tool, component, data, root, guide, "Create hair guide");
    }

    public string mirror_guide(GodotObject tool)
    {
        int axis = tool.Get("symmetry").AsInt32();
        if (axis is < 0 or > 2) return "Choose a symmetry axis before mirroring the guide.";
        var component = item(tool);
        if (component?.Get("growth").As<Resource>() is not Resource data) return "Select a groom first.";
        using var guides = Dict(data, "guides");
        if (!guides.TryGetValue(tool.Get("selected_guide"), out var active)) return "Select a guide first.";
        using var original = active.AsGodotDictionary();
        var curve = original["points"].AsVector3Array();
        if (curve.Length < 2) return "The guide needs at least two points.";
        long rootId = original["root"].AsInt64();
        using var roots = data.Get("roots").AsGodotArray();
        using var source = new Settings();
        foreach (var item in roots)
        {
            using var root = item.AsGodotDictionary();
            if (root["id"].AsInt64() != rootId) continue;
            source.Merge(root);
            break;
        }
        if (source.Count == 0) return "The guide's original root is unavailable.";
        Vector3 Reflect(Vector3 value) { value[axis] = -value[axis]; return value; }
        float plane = SymmetryOffset(tool);
        var points = data.Get("source_points").AsVector3Array();
        var frame = point_frame(data, source, points);
        Vector3 opposite = Reflect(frame.Origin);
        opposite[axis] += 2 * plane;
        if (opposite[axis] == plane) return "Choose a guide away from the symmetry plane.";
        _settings.prepare_regions(data);
        var allowed = tool is KiwiGroomTool groomTool && data is KiwiSurfaceGrowthData growth ? groomTool.MaskFor(growth) : null;
        var protectedFaces = new HashSet<int>(data.Get("protected_faces").AsInt32Array());
        int chosen = -1;
        double nearest = double.PositiveInfinity;
        var occupied = new HashSet<long>();
        foreach (var value in guides.Values)
        {
            using var guide = value.AsGodotDictionary();
            occupied.Add(Get(guide, "root", -1).AsInt64());
        }
        foreach (int index in query(data, opposite, tool.Get("radius").AsDouble()))
        {
            using var candidate = roots[index].AsGodotDictionary();
            if (occupied.Contains(candidate["id"].AsInt64()) || (allowed != null && !allowed.Contains(candidate["id"].AsInt64()))) continue;
            var target = point_frame(data, candidate, points);
            double gap = GrowthDistance(target.Origin, opposite);
            if (((double)target.Origin[axis] - plane) * ((double)opposite[axis] - plane) <= 0 || gap >= nearest ||
                target.Basis.Y.Dot(Reflect(frame.Basis.Y)) < .25f || Mathf.Abs(target.Basis.Determinant()) < .00001f ||
                GuideProtected(data, candidate, protectedFaces)) continue;
            nearest = gap;
            chosen = index;
        }
        if (chosen < 0) return "No unlocked, unused root across the plane. Try a larger groom radius.";
        using var mirrorRoot = roots[chosen].AsGodotDictionary();
        var inverse = point_frame(data, mirrorRoot, points).Basis.Inverse();
        var map = frame.Basis * Basis.FromEuler(Get(original, "rotation", Vector3.Zero).AsVector3());
        float length = Math.Max(.001f, Get(original, "length_scale", 1).AsSingle());
        var reflected = new Vector3[curve.Length];
        for (int i = 1; i < curve.Length; i++) reflected[i] = inverse * Reflect(map * (curve[i] - curve[0]) * length);
        using var mirror = new Settings { ["root"] = mirrorRoot["id"], ["points"] = reflected,
            ["influence"] = Get(original, "influence", 1.0), ["group"] = Get(original, "group", ""), ["locked"] = false };
        InsertGuide(tool, component, data, mirrorRoot, mirror, "Mirror groom guide", axis, plane);
        return "";
    }

    internal string DuplicateGuide(KiwiGroomTool tool)
    {
        var component = item(tool);
        if (component?.Get("growth").As<Resource>() is not KiwiSurfaceGrowthData data) return "Select a groom first.";
        if (!data.guides.TryGetValue(tool.selected_guide, out var source)) return "Select a guide first.";
        using var original = source.AsGodotDictionary();
        long originalId = Get(original, "root", -1).AsInt64();
        using var root = new Settings();
        foreach (var candidate in data.roots)
        {
            if (candidate["id"].AsInt64() != originalId) continue;
            root.Merge(candidate);
            break;
        }
        if (root.Count == 0) return "The guide's source root is unavailable.";
        var occupied = new HashSet<long>();
        foreach (var value in data.guides.Values)
        {
            using var candidate = value.AsGodotDictionary();
            occupied.Add(Get(candidate, "root", -1).AsInt64());
        }
        var center = root["position"].AsVector3();
        var sourcePoints = data.Get("source_points").AsVector3Array();
        var frame = point_frame(data, root, sourcePoints);
        _settings.prepare_regions(data);
        var allowed = tool.MaskFor(data);
        var protectedFaces = new HashSet<int>(data.Get("protected_faces").AsInt32Array());
        int nearest = -1;
        float best = float.PositiveInfinity;
        foreach (int index in query(data, center, tool.radius))
        {
            var candidate = data.roots[index];
            long id = candidate["id"].AsInt64();
            if (occupied.Contains(id) || (allowed != null && !allowed.Contains(id)) || GuideProtected(data, candidate, protectedFaces)) continue;
            if (point_frame(data, candidate, sourcePoints).Basis.Y.Dot(frame.Basis.Y) < .25f) continue;
            float distance = center.DistanceSquaredTo(candidate["position"].AsVector3());
            if (distance >= best) continue;
            nearest = index;
            best = distance;
        }
        if (nearest < 0) return "No unlocked, unused root is available within the brush radius.";
        var target = data.roots[nearest];
        using var copy = original.Duplicate(true);
        copy["root"] = target["id"];
        copy["locked"] = false;
        InsertGuide(tool, component, data, target, copy, "Duplicate groom guide");
        return "";
    }

    private void InsertGuide(GodotObject tool, Resource component, Resource data, Settings root, Settings guide, string label,
        int side = -1, float plane = 0)
    {
        using var roots = data.Get("roots").AsGodotArray();
        string guideId = Guid.NewGuid().ToString("N"); var before = Dict(data, "guides").Duplicate(true); var after = before.Duplicate(true);
        after[guideId] = guide;
        var assignments = new Settings(); var individualBefore = new Settings(); var individualAfter = new Settings();
        var individual = Dict(data, "individual"); float radius = tool.Get("radius").AsSingle(); Vector3 position = root["position"].AsVector3();
        var sourcePoints = data.Get("source_points").AsVector3Array();
        var referenceNormal = point_frame(data, root, sourcePoints).Basis.Y.Normalized();
        _settings.prepare_regions(data);
        var allowed = tool is KiwiGroomTool groomTool && data is KiwiSurfaceGrowthData growth ? groomTool.MaskFor(growth) : null;
        var protectedFaces = new HashSet<int>(data.Get("protected_faces").AsInt32Array());
        foreach (int index in query(data, position, radius))
        {
            using var candidate = roots[index].AsGodotDictionary();
            if ((allowed != null && !allowed.Contains(candidate["id"].AsInt64())) || GuideProtected(data, candidate, protectedFaces) ||
                side >= 0 && (candidate["position"].AsVector3()[side] - plane) * (position[side] - plane) <= 0) continue;
            var candidateNormal = point_frame(data, candidate, sourcePoints).Basis.Y.Normalized();
            if (!referenceNormal.IsZeroApprox() && !candidateNormal.IsZeroApprox() &&
                referenceNormal.Dot(candidateNormal) <= .1f) continue;
            string id = RootId(candidate);
            using var style = PreparedStyle(data, candidate);
            var weights = Get(style, "guide_weights", new Settings()).AsGodotDictionary().Duplicate();
            string oldGuide = Get(style, "guide", "").AsString();
            if (weights.Count == 0 && oldGuide.Length > 0) weights[oldGuide] = 1.0;
            weights[guideId] = Math.Max(.001f, 1 - candidate["position"].AsVector3().DistanceTo(position) / Math.Max(.001f, radius));
            foreach (var key in weights.Keys)
            {
                double influence = weights[key].AsDouble();
                if (!double.IsFinite(influence) || influence <= 0 || !after.ContainsKey(key)) weights.Remove(key);
            }
            while (weights.Count > 4)
            {
                Variant weakest = default; double smallest = double.PositiveInfinity;
                foreach (var pair in weights) if (pair.Value.AsDouble() < smallest) { weakest = pair.Key; smallest = pair.Value.AsDouble(); }
                weights.Remove(weakest);
            }
            string primary = ""; double strongest = double.NegativeInfinity;
            foreach (var pair in weights)
            {
                double influence = pair.Value.AsDouble();
                if (!double.IsFinite(influence) || influence <= strongest) continue;
                strongest = influence; primary = pair.Key.AsString();
            }
            var assignment = new Settings { ["guide_weights"] = weights, ["guide"] = primary };
            assignments[id] = assignment;
            if (individual.TryGetValue(id, out var overrideValue))
            {
                using var own = overrideValue.AsGodotDictionary();
                if (own.ContainsKey("guide") || own.ContainsKey("guide_weights"))
                {
                    individualBefore[id] = own.Duplicate(true);
                    var updated = own.Duplicate(true); updated.Merge(assignment, true); individualAfter[id] = updated;
                }
            }
        }
        var canvas = tool.Get("canvas").As<Control>(); var session = canvas.Get("session").As<RefCounted>();
        var reference = GodotObject.WeakRef(session) ?? throw new InvalidOperationException("Cannot retain guide history owner.");
        string componentId = component.Get("id").AsString(); string layerId = Guid.NewGuid().ToString("N");
        var layer = new Settings { ["id"] = layerId, ["tool"] = "Guide assignment", ["enabled"] = true, ["changes"] = assignments };
        void Apply(bool add)
        {
            var current = reference.GetRef().As<RefCounted>(); if (current == null) return;
            var target = current.Get("document").As<Resource>().Call("component", componentId).As<Resource>();
            if (target?.Get("growth").As<Resource>() is not Resource currentData) return;
            currentData.Set("guides", (add ? after : before).Duplicate(true));
            var history = currentData.Get("groom_layers").AsGodotArray();
            for (int i = history.Count - 1; i >= 0; i--) if (Get(history[i].AsGodotDictionary(), "id", "").AsString() == layerId) history.RemoveAt(i);
            if (add && assignments.Count > 0) history.Add(layer.Duplicate(true));
            var overrides = Dict(currentData, "individual");
            foreach (var pair in add ? individualAfter : individualBefore) overrides[pair.Key] = pair.Value.AsGodotDictionary().Duplicate(true);
            Invalidate(currentData);
        }
        Apply(true); session.Call("custom_action", label, Callable.From(() => Apply(false)), Callable.From(() => Apply(true)), assignments.Count * 4);
        tool.Set("selected_guide", guideId); tool.Set("selected_root", root["id"]);
    }
    private bool GuideProtected(GodotObject data, Settings root, HashSet<int> protectedFaces)
    {
        if (protectedFaces.Contains(Get(root, "face", -1).AsInt32())) return true;
        using var style = PreparedStyle(data, root);
        return Get(style, "locked", false).AsBool();
    }
    public Transform3D guide_frame(GodotObject tool)
    {
        var component = item(tool)!; var data = component.Get("growth").As<Resource>(); var canvas = tool.Get("canvas").As<Control>(); var visual = Visual(canvas, component);
        var skeleton = visual?.Get("growth_skeleton").As<Skeleton3D>();
        var points = posed_points(data, skeleton); Transform3D world = GrowthWorld(canvas, component, data, skeleton);
        var guide = Get(Dict(data, "guides"), tool.Get("selected_guide"), new Settings()).AsGodotDictionary(); long id = Get(guide, "root", -1).AsInt64();
        foreach (var row in data.Get("roots").AsGodotArray()) { var root = row.AsGodotDictionary(); if (root["id"].AsInt64() == id) return world * point_frame(data, root, points); }
        return world;
    }

    internal Transform3D GuideHandleFrame(GodotObject tool, Settings guide)
    {
        var points = guide["points"].AsVector3Array();
        var rotation = Basis.FromEuler(Get(guide, "rotation", Vector3.Zero).AsVector3());
        float scale = Math.Max(.001f, Get(guide, "length_scale", 1).AsSingle());
        var basis = rotation.Scaled(Vector3.One * scale);
        return guide_frame(tool) * new Transform3D(basis, points.Length > 0 ? -(basis * points[0]) : Vector3.Zero);
    }

    public void draw_guide(GodotObject tool)
    {
        var data = item(tool)!.Get("growth").As<Resource>(); var guides = Dict(data, "guides"); if (!guides.TryGetValue(tool.Get("selected_guide"), out var value)) return;
        var guide = value.AsGodotDictionary();
        var canvas = tool.Get("canvas").As<Control>(); var camera = canvas.Get("camera").As<Camera3D>(); var overlay = canvas.Get("overlay").As<Control>(); var frame = GuideHandleFrame(tool, guide); var points = guide["points"].AsVector3Array();
        if (tool is KiwiGroomTool { rotate_guide: true } groom && !Get(guide, "locked", false).AsBool())
        {
            using var rings = GuideRings(canvas, tool);
            if (rings.Count > 0)
                for (int axis = 0; axis < 3; axis++)
                    overlay.DrawPolyline(rings["rings"].AsGodotArray()[axis].AsVector2Array(), GuideAxisColors[axis],
                        groom.RotationDrag?.Axis == axis ? 3 : 1.5f, true);
        }
        for (int i = 0; i < points.Length; i++)
        {
            Vector3 point = frame * points[i]; if (camera.IsPositionBehind(point)) continue; Vector2 screen = _picking.project(canvas, point);
            bool selected = tool is KiwiGroomTool active && active.ControlPointGuide == active.selected_guide && active.ControlPoint == i;
            overlay.DrawCircle(screen, selected ? 7 : 5, new Color(selected ? "fff4d6" : "ffd078"));
            if (i > 0) overlay.DrawLine(_picking.project(canvas, frame * points[i - 1]), screen, new Color("ffd078"), 2, true);
        }
    }
    public bool guide_event(GodotObject tool, InputEvent input)
    {
        var component = item(tool)!; var data = component.Get("growth").As<Resource>(); var canvas = tool.Get("canvas").As<Control>(); var guides = Dict(data, "guides"); int guidePoint = tool.Get("guide_point").AsInt32();
        if (tool is KiwiGroomTool groom && HandleGuideRotation(groom, canvas, component, data, guides, input)) return true;
        if (input is InputEventKey { Pressed: true, Keycode: Key.Escape } && guidePoint >= 0)
        { data.Set("guides", Dict(tool, "guide_before").Duplicate(true)); Invalidate(data); tool.Set("guide_point", -1); canvas.Call("request_sync"); return true; }
        if (input is InputEventMouseButton { ButtonIndex: MouseButton.Left } button)
        {
            if (button.Pressed)
            {
                if (guides.TryGetValue(tool.Get("selected_guide"), out var selectedGuide) && !Get(selectedGuide.AsGodotDictionary(), "locked", false).AsBool())
                {
                    var guide = selectedGuide.AsGodotDictionary();
                    var frame = GuideHandleFrame(tool, guide); var points = guide["points"].AsVector3Array(); float best = 10; int selected = -1;
                    for (int i = 1; i < points.Length; i++) { float distance = _picking.project(canvas, frame * points[i]).DistanceTo(button.Position); if (distance < best) { best = distance; selected = i; } }
                    if (selected >= 0)
                    {
                        if (tool is KiwiGroomTool active)
                        {
                            active.ControlPointGuide = active.selected_guide;
                            active.ControlPoint = selected;
                        }
                        tool.Set("guide_point", selected);
                        tool.Set("guide_before", guides.Duplicate(true));
                        tool.Set("guide_plane", new Plane(canvas.Get("camera").As<Camera3D>().GlobalBasis.Z, frame * points[selected]));
                        return true;
                    }
                }
                int chosen = PickGrowthRoot(tool, component, data, canvas, button.Position, true);
                if (chosen >= 0) { create_guide(tool, chosen); canvas.EmitSignal("gesture_finished"); } return true;
            }
            if (guidePoint >= 0)
            {
                var after = guides.Duplicate(true); var before = Dict(tool, "guide_before").Duplicate(true); tool.Set("guide_point", -1); var session = canvas.Get("session").As<RefCounted>(); var apply = GuideSetter(session, component.Get("id").AsString());
                session.Call("custom_action", "Move groom guide point", Callable.From(() => apply(before, null)), Callable.From(() => apply(after, null)), after.Count * 16);
                canvas.EmitSignal("gesture_finished");
                return true;
            }
            return true;
        }
        if (input is InputEventMouseMotion motion && guidePoint >= 0)
        {
            var ray = _picking.ray(canvas, motion.Position); Vector3? hit = tool.Get("guide_plane").AsPlane().IntersectsRay(ray["origin"].AsVector3(), ray["direction"].AsVector3());
            if (hit.HasValue)
            {
                var guide = guides[tool.Get("selected_guide")].AsGodotDictionary(); var points = guide["points"].AsVector3Array(); points[guidePoint] = GuideHandleFrame(tool, guide).AffineInverse() * hit.Value; guide["points"] = points; Invalidate(data); Visual(canvas, component)?.Call("update_growth");
            }
            return true;
        }
        return false;
    }

    private int PickGrowthRoot(GodotObject tool, Resource component, Resource data, Control canvas, Vector2 pointer, bool respectMask)
    {
        var visual = Visual(canvas, component); var skeleton = visual?.Get("growth_skeleton").As<Skeleton3D>();
        var world = GrowthWorld(canvas, component, data, skeleton);
        if (!world.IsFinite() || world.Basis.Determinant() == 0) return -1;
        var posed = posed_points(data, skeleton); var roots = data.Get("roots").AsGodotArray(); var camera = canvas.Get("camera").As<Camera3D>();
        bool through = tool.Get("through").AsBool();
        if (!through) { using var surfaceHit = hit(tool, pointer); }
        var triangles = tool.Get("occlusion_mesh").As<TriangleMesh>() ?? tool.Get("triangle_mesh").As<TriangleMesh>();
        var inverseWorld = world.AffineInverse();
        var allowed = respectMask && tool is KiwiGroomTool activeTool && data is KiwiSurfaceGrowthData growth ? activeTool.MaskFor(growth) : null;
        float closest = 12; int chosen = -1;
        for (int i = 0; i < roots.Count; i++)
        {
            using var root = roots[i].AsGodotDictionary();
            if (allowed != null && !allowed.Contains(root["id"].AsInt64())) continue;
            Vector3 localPoint = point_frame(data, root, posed).Origin;
            Vector3 point = world * localPoint;
            if (camera.IsPositionBehind(point)) continue;
            Vector2 screen = _picking.project(canvas, point);
            float distance = screen.DistanceTo(pointer);
            if (distance >= closest) continue;
            if (!through && triangles != null)
            {
                using var screenRay = _picking.ray(canvas, screen);
                Vector3 origin = inverseWorld * screenRay["origin"].AsVector3();
                Vector3 ray = localPoint - origin;
                float length = ray.Length();
                if (length > .000001f)
                {
                    using var obstruction = triangles.IntersectRay(origin, ray / length);
                    if (obstruction.Count > 0 && origin.DistanceTo(obstruction["position"].AsVector3()) + Math.Max(.0001f, length * .0001f) < length) continue;
                }
            }
            closest = distance; chosen = i;
        }
        return chosen;
    }

    private Settings GuideRings(Control canvas, GodotObject tool)
    {
        var frame = guide_frame(tool);
        return _picking.GizmoAt(canvas, frame.Origin, frame.Basis.Orthonormalized(), 68);
    }

    private Vector3? GuideRayHit(Control canvas, Vector2 position, Plane plane)
    {
        using var ray = _picking.ray(canvas, position);
        return plane.IntersectsRay(ray["origin"].AsVector3(), ray["direction"].AsVector3());
    }

    private static void CancelGuideRotation(KiwiGroomTool tool, KiwiGroomTool.GuideRotation drag)
    {
        tool.RotationDrag = null;
        if (!GodotObject.IsInstanceValid(drag.Data)) return;
        drag.Data.Set("guides", tool.guide_before.Duplicate(true));
        Invalidate(drag.Data);
        tool.canvas?.Call("request_sync");
    }

    private bool HandleGuideRotation(KiwiGroomTool tool, Control canvas, Resource component, Resource data,
        Settings guides, InputEvent input)
    {
        if (tool.RotationDrag is { } drag)
        {
            if (input is InputEventKey { Pressed: true, Keycode: Key.Escape })
            {
                CancelGuideRotation(tool, drag);
                return true;
            }
            if (input is InputEventMouseButton { Pressed: false, ButtonIndex: MouseButton.Left })
            {
                tool.RotationDrag = null;
                var before = tool.guide_before.Duplicate(true);
                var after = guides.Duplicate(true);
                if (!before.RecursiveEqual(after))
                {
                    var session = canvas.Get("session").As<RefCounted>();
                    var apply = GuideSetter(session, component.Get("id").AsString());
                    session.Call("custom_action", "Rotate groom guide", Callable.From(() => apply(before, null)),
                        Callable.From(() => apply(after, null)), after.Count * 16);
                }
                canvas.EmitSignal("gesture_finished");
                return true;
            }
            if (input is not InputEventMouseMotion motion) return false;
            if (GuideRayHit(canvas, motion.Position, drag.Plane) is { } hit &&
                guides.TryGetValue(tool.selected_guide, out var current))
            {
                Vector3 direction = (hit - drag.Pivot).Normalized();
                if (direction.IsZeroApprox()) return true;
                float angle = drag.Handedness * Mathf.Atan2(drag.Plane.Normal.Dot(drag.Start.Cross(direction)), drag.Start.Dot(direction));
                if (motion.ShiftPressed) angle = Mathf.Snapped(angle, Mathf.Pi / 12);
                Vector3 axis = Vector3.Zero;
                axis[drag.Axis] = 1;
                current.AsGodotDictionary()["rotation"] = (new Basis(axis, angle) * drag.Initial).GetEuler();
                Invalidate(data);
                Visual(canvas, component)?.Call("update_growth");
                canvas.Get("overlay").As<Control>().QueueRedraw();
            }
            return true;
        }
        if (!tool.rotate_guide || input is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } press ||
            !guides.TryGetValue(tool.selected_guide, out var selected) || Get(selected.AsGodotDictionary(), "locked", false).AsBool())
            return false;
        using var rings = GuideRings(canvas, tool);
        int index = ModelViewportPicking.HandleAt(press.Position, rings, true);
        if (index < 0) return false;
        Vector3 pivot = rings["pivot"].AsVector3();
        Vector3 normal = rings["axes"].AsGodotArray()[index].AsVector3();
        var plane = new Plane(normal, pivot);
        if (GuideRayHit(canvas, press.Position, plane) is not { } start || start.DistanceSquaredTo(pivot) < .0000001f) return true;
        tool.guide_before = guides.Duplicate(true);
        tool.RotationDrag = new KiwiGroomTool.GuideRotation(index, plane, pivot, (start - pivot).Normalized(),
            Basis.FromEuler(Get(selected.AsGodotDictionary(), "rotation", Vector3.Zero).AsVector3()),
            Mathf.Sign(guide_frame(tool).Basis.Determinant()), data, tool.selected_guide);
        return true;
    }
}
