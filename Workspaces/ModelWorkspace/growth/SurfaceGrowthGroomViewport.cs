using Godot;
using System;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class SurfaceGrowthGeometry
{
    public Resource? item(GodotObject tool) => tool.Get("canvas").As<Control>()?.Get("session").As<RefCounted>()?.Call("primary").As<Resource>();
    public bool active(GodotObject tool)
    {
        if (!tool.Get("enabled").AsBool()) return false;
        return item(tool)?.Get("growth").As<Resource>() is Resource data && data.Get("source_valid").AsBool();
    }
    private static Node3D? Visual(Control canvas, Resource component) => Get(Dict(canvas, "visuals"), component.Get("id")).As<Node3D>();
    private Transform3D ComponentWorld(Control canvas, Resource component) => _documents.world_transform(canvas.Get("session").As<RefCounted>().Get("document").As<Resource>(), component);
    private Transform3D GrowthWorld(Control canvas, Resource component, Resource data, Skeleton3D? skeleton)
    {
        if (!GodotObject.IsInstanceValid(skeleton)) return ComponentWorld(canvas, component);
        int bone = data.Get("rigid_bone").AsInt32();
        return bone >= 0 && bone < skeleton!.GetBoneCount()
            ? skeleton.GlobalTransform * skeleton.GetBoneGlobalPose(bone) * data.Get("rigid_offset").AsTransform3D()
            : skeleton!.GlobalTransform;
    }

    public Settings hit(GodotObject tool, Vector2 position)
    {
        var component = item(tool); if (component?.Get("growth").As<Resource>() is not Resource data) return new Settings();
        var canvas = tool.Get("canvas").As<Control>(); var visual = Visual(canvas, component); var skeleton = visual?.Get("growth_skeleton").As<Skeleton3D>(); var points = posed_points(data, skeleton);
        Transform3D world = GrowthWorld(canvas, component, data, skeleton);
        if (!world.IsFinite() || !float.IsFinite(world.Basis.Determinant()) || world.Basis.Determinant() == 0) return new Settings();
        using var keyInput = new GArray { data.Get("topology"), data.Get("generation_key"), data.Get("collision_indices"), points };
        long key = Hash(keyInput);
        var triangleMesh = tool.Get("triangle_mesh").As<TriangleMesh>();
        if (triangleMesh == null || key != tool.Get("hit_key").AsInt64())
        {
            triangleMesh = new TriangleMesh(); var triangles = data.Get("surface_triangles").AsGodotArray();
            if (triangles.Count == 0) return new Settings();
            var faces = new Vector3[triangles.Count * 3];
            for (int i = 0; i < triangles.Count; i++)
            {
                using var triangle = triangles[i].AsGodotDictionary();
                Vector3I ids = triangle["indices"].AsVector3I();
                for (int axis = 0; axis < 3; axis++)
                {
                    int index = ids[axis];
                    if ((uint)index >= (uint)points.Length || !points[index].IsFinite()) return new Settings();
                    faces[i * 3 + axis] = points[index];
                }
            }
            triangleMesh.CreateFromFaces(faces);
            tool.Set("triangle_mesh", triangleMesh);
            int[] complete = data.Get("collision_indices").AsInt32Array();
            // Reuse the selected BVH when it already represents the entire
            // surface. A masked groom needs the rest of the source for
            // occlusion, but not a second editable triangle dictionary.
            TriangleMesh? occlusion = data.Get("faces").AsInt32Array().Length > 0
                ? GrowthSourceCollision.Build(points, complete) : null;
            tool.Set("occlusion_mesh", occlusion ?? triangleMesh);
            tool.Set("hit_key", key);
        }
        var ray = canvas.Call("ray", position).AsGodotDictionary(); var inverse = world.AffineInverse();
        var origin = inverse * ray["origin"].AsVector3();
        var direction = (inverse.Basis * ray["direction"].AsVector3()).Normalized();
        if (!origin.IsFinite() || !direction.IsFinite() || direction.IsZeroApprox()) return new Settings();
        var result = triangleMesh.IntersectRay(origin, direction);
        if (result.Count == 0) return result;
        if (!tool.Get("through").AsBool() && tool.Get("occlusion_mesh").As<TriangleMesh>() is { } completeMesh &&
            completeMesh != triangleMesh)
        {
            using var blocker = completeMesh.IntersectRay(origin, direction);
            float distance = origin.DistanceTo(result["position"].AsVector3());
            if (blocker.Count > 0 && origin.DistanceTo(blocker["position"].AsVector3()) +
                Math.Max(1e-6f, distance * 1e-5f) < distance)
            { result.Dispose(); return new Settings(); }
        }
        result["world"] = world * result["position"].AsVector3(); result["transform"] = world; result["points"] = points;
        result["posed_brush"] = GodotObject.IsInstanceValid(skeleton) && data is KiwiSurfaceGrowthData
            { source_skin: not null, rigid_bone: < 0 } growth && growth.source_weights.Count > 0;
        return result;
    }
    public void stroke(GodotObject tool, Vector2 position, bool invert)
    {
        if (tool.Get("drawing").AsBool() && item(tool)?.Get("id").AsString() != tool.Get("component_id").AsString())
        {
            finish(tool, true);
            return;
        }
        var lastHit = hit(tool, position);
        tool.Set("last_hit", lastHit);
        if (lastHit.Count == 0)
        {
            // Do not bridge across empty screen space when the pointer leaves
            // the model and later touches a different part of the surface.
            tool.Set("last_world", Vector3.Inf);
            return;
        }
        Vector3 lastWorld = tool.Get("last_world").AsVector3(); float radius = tool.Get("radius").AsSingle(), spacing = tool.Get("spacing").AsSingle();
        if (lastWorld.IsFinite() && lastWorld.DistanceTo(lastHit["world"].AsVector3()) < radius * spacing) return;
        var component = item(tool)!; var data = component.Get("growth").As<Resource>(); var points = lastHit["points"].AsVector3Array(); Vector3 local = lastHit["position"].AsVector3(), normal = lastHit["normal"].AsVector3();
        Vector3 posedLocal = local, posedNormal = normal;
        int face = Get(lastHit, "face_index", -1).AsInt32(); var triangles = data.Get("surface_triangles").AsGodotArray();
        if (face >= 0 && face < triangles.Count)
        {
            var triangle = triangles[face].AsGodotDictionary(); Vector3I ids = triangle["indices"].AsVector3I();
            var source = data.Get("source_points").AsVector3Array();
            if ((uint)ids.X < (uint)points.Length && (uint)ids.Y < (uint)points.Length && (uint)ids.Z < (uint)points.Length &&
                (uint)ids.X < (uint)source.Length && (uint)ids.Y < (uint)source.Length && (uint)ids.Z < (uint)source.Length)
            {
                Vector3 a = points[ids.X], u = points[ids.Y] - a, v = points[ids.Z] - a, p = local - a;
                static double Dot(Vector3 left, Vector3 right) => (double)left.X * right.X + (double)left.Y * right.Y + (double)left.Z * right.Z;
                double uu = Dot(u, u), vv = Dot(v, v), uv = Dot(u, v), pu = Dot(p, u), pv = Dot(p, v);
                double denominator = uu * vv - uv * uv;
                if (double.IsFinite(denominator) && denominator > uu * vv * 1e-12)
                {
                    float y = (float)((vv * pu - uv * pv) / denominator), z = (float)((uu * pv - uv * pu) / denominator);
                    var mapped = source[ids.X] * (1 - y - z) + source[ids.Y] * y + source[ids.Z] * z;
                    if (!mapped.IsFinite()) return;
                    local = mapped; normal = triangle["normal"].AsVector3();
                    // The ray intersection normal may face the camera. The
                    // groom frame uses the source winding instead.
                    posedNormal = GrowthUnit(
                        (double)v.Y * u.Z - (double)v.Z * u.Y,
                        (double)v.Z * u.X - (double)v.X * u.Z,
                        (double)v.X * u.Y - (double)v.Y * u.X);
                    if (posedNormal.IsZeroApprox()) return;
                }
                else return;
            }
            else return;
        }
        else return;
        Vector3 movement = lastWorld.IsFinite() ? local - tool.Get("previous").AsVector3() : Vector3.Zero; tool.Set("previous", local); tool.Set("last_world", lastHit["world"]);
        var transform = lastHit["transform"].AsTransform3D();
        if (!transform.IsFinite() || !float.IsFinite(radius) || radius <= 0 ||
            !float.IsFinite(transform.Basis.Determinant()) || transform.Basis.Determinant() == 0) return;
        var inverseBasis = transform.Basis.Inverse();
        // Bound the inverse transform's largest stretch. Unlike individual
        // basis-axis lengths, this remains conservative for sheared parents.
        Vector3 ix = inverseBasis.X.Abs(), iy = inverseBasis.Y.Abs(), iz = inverseBasis.Z.Abs();
        double columnNorm = Math.Max(ix.X + (double)ix.Y + ix.Z, Math.Max(iy.X + (double)iy.Y + iy.Z, iz.X + (double)iz.Y + iz.Z));
        double rowNorm = Math.Max(ix.X + (double)iy.X + iz.X, Math.Max(ix.Y + (double)iy.Y + iz.Y, ix.Z + (double)iy.Z + iz.Z));
        double inverseStretch = Math.Sqrt(columnNorm * rowNorm);
        if (!double.IsFinite(inverseStretch) || inverseStretch <= 0) return;
        float worldScale = (float)(1 / inverseStretch), localRadius = (float)(radius * inverseStretch);
        if (!float.IsFinite(worldScale) || worldScale <= 0 || !float.IsFinite(localRadius)) return;
        var distanceMetric = transform.Basis.Scaled(Vector3.One / worldScale);
        if (!distanceMetric.IsFinite()) return;
        bool posedBrush = Get(lastHit, "posed_brush", false).AsBool() && tool is KiwiGroomTool && data is KiwiSurfaceGrowthData;
        Vector3[]? anchors = posedBrush ? ((KiwiGroomTool)tool).PosedBrushAnchors((KiwiSurfaceGrowthData)data, points) : null;
        Vector3 posedMovement = lastWorld.IsFinite() ? posedLocal - transform.AffineInverse() * lastWorld : Vector3.Zero;
        tool.Set("radius", localRadius); tool.Set("distance_metric", distanceMetric);
        try
        {
            // Brush radius and pointer spacing are world-space. Measuring the
            // interpolated movement with the same metric avoids gaps and
            // oversampling along differently scaled local axes.
            double worldDistance = lastWorld.IsFinite() ? GrowthDistance(lastWorld, lastHit["world"].AsVector3()) : 0;
            double worldSpacing = radius * (double)Math.Max(.001f, float.IsFinite(spacing) ? spacing : .001f);
            if (!double.IsFinite(worldDistance) || !double.IsFinite(worldSpacing) || worldSpacing <= 0) return;
            int steps = (int)Math.Clamp(Math.Ceiling(worldDistance / worldSpacing), 1, 24);
            int symmetry = tool.Get("symmetry").AsInt32();
            if (symmetry is < 0 or > 2) symmetry = -1;
            float plane = SymmetryOffset(tool);
            for (int i = 0; i < steps; i++)
            {
                var center = local - movement * (1 - (float)(i + 1) / steps);
                var delta = movement / steps;
                int side = symmetry >= 0 && center[symmetry] < plane ? -1 : 1;
                if (posedBrush)
                {
                    Vector3 posedCenter = posedLocal - posedMovement * (1 - (float)(i + 1) / steps);
                    ApplyBrush(tool, data, posedCenter, posedMovement / steps, posedNormal, invert,
                        symmetry, plane, side, true, points, anchors);
                }
                else apply_at(tool, data, center, delta, normal, invert, symmetry, plane, side);
                if (symmetry < 0) continue;
                center[symmetry] = 2 * plane - center[symmetry];
                delta[symmetry] = -delta[symmetry];
                Vector3 reflectedNormal = normal;
                reflectedNormal[symmetry] = -reflectedNormal[symmetry];
                // Symmetry is authored in the source plane, even when the
                // counterpart is posed differently or hidden from the camera.
                ApplyBrush(tool, data, center, delta, reflectedNormal, invert, symmetry, plane, -side, false,
                    checkVisibility: false);
            }
        }
        finally { tool.Set("radius", radius); tool.Set("distance_metric", Basis.Identity); }
        var canvas = tool.Get("canvas").As<Control>(); Visual(canvas, component)?.Call("update_growth"); canvas.Get("overlay").As<Control>().QueueRedraw();
    }

    private static float SymmetryOffset(GodotObject tool)
    {
        float offset = tool.Get("symmetry_offset").AsSingle();
        return float.IsFinite(offset) ? offset : 0;
    }
    public void finish(GodotObject tool, bool cancel)
    {
        if (!tool.Get("drawing").AsBool()) return; tool.Set("drawing", false); var canvas = tool.Get("canvas").As<Control>(); var session = canvas.Get("session").As<RefCounted>();
        string componentId = tool.Get("component_id").AsString(); var component = session.Get("document").As<Resource>().Call("component", componentId).As<Resource>();
        if (component?.Get("growth").As<Resource>() is not Resource data) { canvas.EmitSignal("gesture_finished"); return; }
        var changes = Dict(data, "pending").Duplicate(true); Dict(data, "pending").Clear();
        if (changes.Count > 0) { data.Set("revision", data.Get("revision").AsInt64() + 1); data.Set("render_cache", default(Variant)); }
        if (!cancel && changes.Count > 0)
        {
            var layers = data.Get("groom_layers").AsGodotArray(); int entries = changes.Count; foreach (var row in layers) entries += row.AsGodotDictionary()["changes"].AsGodotDictionary().Count;
            if (entries > 65536 || layers.Count >= 128) { canvas.EmitSignal("notice", "Groom history budget reached. Apply groom layers before adding more strokes."); session.EmitSignal("changed"); canvas.EmitSignal("gesture_finished"); return; }
            var layerChanges = new Settings();
            var layer = new Settings { ["id"] = tool.Get("stroke_id"), ["tool"] = tool.Get("tool"), ["enabled"] = true, ["changes"] = layerChanges }; var reference = GodotObject.WeakRef(session) ?? throw new InvalidOperationException("Cannot retain groom history owner.");
            var individualBefore = new Settings(); var individualAfter = new Settings();
            var individual = Dict(data, "individual");
            foreach (var pair in changes)
            {
                using var change = pair.Value.AsGodotDictionary();
                var layered = change.Duplicate(true);
                layered.Remove("_direct_fields");
                if (individual.TryGetValue(pair.Key, out var existing))
                {
                    using var own = existing.AsGodotDictionary();
                    var updated = own.Duplicate(true);
                    if (change.TryGetValue("reset_channel", out var reset))
                    {
                        int channel = Math.Clamp(reset.AsInt32(), 0, ResetChannels.Length - 1);
                        int first = channel == 0 ? 1 : channel, last = channel == 0 ? ResetChannels.Length - 1 : channel;
                        for (int index = first; index <= last; index++)
                            foreach (string field in ResetChannels[index].Fields) updated.Remove(field);
                    }
                    foreach (string field in Get(change, "_direct_fields", Array.Empty<string>()).AsStringArray())
                    {
                        if (!change.TryGetValue(field, out var value)) continue;
                        updated[field] = value;
                        // Direct edits must not unexpectedly reappear as a
                        // lower-priority layer if the override is cleared.
                        layered.Remove(field);
                    }
                    if (!updated.RecursiveEqual(own))
                    {
                        individualBefore[pair.Key] = own.Duplicate(true); individualAfter[pair.Key] = updated;
                    }
                    else updated.Dispose();
                }
                if (layered.Count > 0) layerChanges[pair.Key] = layered;
                else layered.Dispose();
            }
            void Apply(bool add)
            {
                var current = reference.GetRef().As<RefCounted>(); if (current == null) return;
                var target = current.Get("document").As<Resource>().Call("component", componentId).As<Resource>(); if (target?.Get("growth").As<Resource>() is not Resource growth) return;
                var history = growth.Get("groom_layers").AsGodotArray();
                for (int i = history.Count - 1; i >= 0; i--) if (history[i].AsGodotDictionary()["id"].AsString() == layer["id"].AsString()) history.RemoveAt(i);
                if (add && layerChanges.Count > 0) history.Add(layer.Duplicate(true));
                var overrides = Dict(growth, "individual");
                foreach (var pair in add ? individualAfter : individualBefore) overrides[pair.Key] = pair.Value.AsGodotDictionary().Duplicate(true);
                growth.Set("revision", growth.Get("revision").AsInt64() + 1); growth.Set("render_cache", default(Variant));
            }
            Apply(true); session.Call("custom_action", "Groom · " + tool.Get("tool").AsString(), Callable.From(() => Apply(false)), Callable.From(() => Apply(true)), changes.Count * 8);
        }
        else session.EmitSignal("changed"); canvas.EmitSignal("gesture_finished");
    }
}
