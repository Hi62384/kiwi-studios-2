using Godot;
using System;
using System.Collections.Generic;
using System.Globalization;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class GrowthPhysicsOperations
{
    public void apply(GodotObject controller, string id, Settings state, Settings config, double time)
    {
        var prototype = Prototype(controller, id); var runtime = controller.Call("_runtime", id).As<Node>(); if (runtime == null || !prototype.ContainsKey("growth")) return;
        var binding = prototype["growth"].AsGodotDictionary(); var controls = binding["controls"].AsGodotArray(); var motion = new Settings(); var source = points(controller, id, time); var transform = world(controller, id, time);
        var actor = prototype["actor"].As<ActorData>(); var growth = data(actor)!; double local = controller.Call("_local", actor, time).AsDouble();
        var sampledValues = ActorAnimation.sampled_values(actor, local); var overrides = Get(sampledValues, "growth_overrides", new Settings()).AsGodotDictionary();
        var statePoints = state["points"].AsVector3Array(); int mode = config["mode"].AsInt32(); var bake = Get(config, "bake", new Settings()).AsGodotDictionary(); var frozenShapes = Get(Get(config, "frozen", new Settings()).AsGodotDictionary(), "growth_shapes", new Settings()).AsGodotDictionary();
        var sampledFrames = new Dictionary<double, (Vector3[] Points, Transform3D World, Vector3[] Source)>();
        var sampledFrameOrder = new Queue<double>();
        foreach (var row in controls)
        {
            var control = row.AsGodotDictionary(); var root = control["root"].AsGodotDictionary();
            var rootFrame = transform * _geometry.point_frame(growth, root, source);
            if (!rootFrame.IsFinite() || Math.Abs(rootFrame.Basis.Determinant()) < 1e-8f) continue;
            var inverse = rootFrame.AffineInverse(); var curve = new List<Vector3>();
            string controlId = control["id"].AsString(); var correction = Get(overrides, controlId, new Settings()).AsGodotDictionary(); double from = Get(correction, "from", 0.0).AsDouble(), to = Get(correction, "to", -1.0).AsDouble(), weight = 0;
            if (correction.Count > 0 && local >= from && (to < 0 || local <= to))
            {
                weight = Math.Clamp(Get(correction, "influence", 1.0).AsDouble(), 0, 1); double blend = Math.Max(0, Get(correction, "blend", .1).AsDouble());
                if (!double.IsFinite(weight)) weight = 0;
                if (!double.IsFinite(blend)) blend = 0;
                if (blend > 0) weight *= Mathf.SmoothStep(from, from + blend, local) * (to >= 0 ? 1 - Mathf.SmoothStep(to - blend, to, local) : 1);
            }
            var sampleInverse = inverse;
            var sampledPoints = statePoints;
            int count = control["count"].AsInt32(), first = control["first"].AsInt32();
            if (first < 0 || count < 2 || first > statePoints.Length - count) continue;
            int pointCount = count;
            bool validPoints = true;
            for (int i = 0; i < pointCount; i++)
                if (!statePoints[first + i].IsFinite()) { validPoints = false; break; }
            if (!validPoints) continue;
            if (weight > 0 && mode == 4)
            {
                double start = Get(bake, "from", 0.0).AsDouble(), end = Get(bake, "to", time).AsDouble();
                double at = Get(correction, "freeze_time", -1.0).AsDouble();
                bool frozenTime = at >= 0;
                if (at < 0)
                {
                    double speed = Get(correction, "time_scale", 1.0).AsDouble();
                    if (!double.IsFinite(speed)) speed = 1;
                    at = (time - start) * speed + (speed < 0 ? end : start) +
                        Get(correction, "time_offset", 0.0).AsDouble();
                }
                if (!double.IsFinite(start) || !double.IsFinite(end) || end < start) { start = time; end = time; }
                if (!double.IsFinite(at)) at = time;
                double span = end - start;
                int wrap = Math.Clamp(Get(correction, "time_wrap", 0).AsInt32(), 0, 2);
                if (!frozenTime && wrap > 0 && (at < start || at > end) && double.IsFinite(span) && span > 1e-9)
                {
                    double period = wrap == 2 ? span * 2 : span;
                    double relative = at - start;
                    if (double.IsFinite(period) && double.IsFinite(relative))
                    {
                        double phase = relative % period;
                        if (phase < 0) phase += period;
                        if (wrap == 2 && phase > span) phase = period - phase;
                        at = start + phase;
                    }
                }
                at = Math.Clamp(at, start, end);
                if (!Mathf.IsEqualApprox(at, time))
                {
                    if (!sampledFrames.TryGetValue(at, out var sample))
                    {
                        using var baked = controller.Call("_baked", bake, at).AsGodotDictionary();
                        sample = baked.TryGetValue("points", out Variant pointData)
                            ? (pointData.AsVector3Array(), world(controller, id, at), points(controller, id, at))
                            : (Array.Empty<Vector3>(), Transform3D.Identity, Array.Empty<Vector3>());
                        // Retimed guides may each request a different frame. Keep
                        // only a few full particle snapshots alive at once.
                        if (sampledFrames.Count >= 4)
                            sampledFrames.Remove(sampledFrameOrder.Dequeue());
                        sampledFrames.Add(at, sample);
                        sampledFrameOrder.Enqueue(at);
                    }
                    if (first >= 0 && count > 0 && first <= sample.Points.Length - count)
                    {
                        // Retiming moves the shape between root frames. Use the sampled pin
                        // as the origin so interpolated poses cannot add a translation to it.
                        var frame = sample.World * _geometry.point_frame(growth, root, sample.Source);
                        frame.Origin = sample.Points[first];
                        if (frame.IsFinite() && Math.Abs(frame.Basis.Determinant()) >= 1e-8f)
                        {
                            sampleInverse = frame.AffineInverse();
                            sampledPoints = sample.Points;
                        }
                    }
                }
            }
            Vector3 offset = Get(correction, "offset", Vector3.Zero).AsVector3();
            var angles = Get(correction, "rotation", Vector3.Zero).AsVector3();
            if (!offset.IsFinite()) offset = Vector3.Zero;
            if (!angles.IsFinite()) angles = Vector3.Zero;
            var rotation = Basis.FromEuler(angles * Mathf.Pi / 180);
            Vector3[] frozen = mode == 3 ? Get(frozenShapes, controlId, Array.Empty<Vector3>()).AsVector3Array() : Array.Empty<Vector3>();
            var target = _geometry.curve(growth, root, Math.Max(1, pointCount - 1));
            float shapeBlend = Get(correction, "shape_mix", 0f).AsSingle();
            if (!float.IsFinite(shapeBlend)) shapeBlend = 0;
            shapeBlend = Math.Clamp(shapeBlend, 0, 1);
            for (int i = 0; i < pointCount; i++)
            {
                if (i >= target.Length || !target[i].IsFinite()) { validPoints = false; break; }
                int index = first + i;
                Vector3 original = i < frozen.Length && frozen[i].IsFinite() ? frozen[i] : inverse * statePoints[index];
                Vector3 adjusted = index < sampledPoints.Length && sampledPoints[index].IsFinite()
                    ? i < frozen.Length && frozen[i].IsFinite() ? frozen[i] : sampleInverse * sampledPoints[index] : original;
                if (!original.IsFinite() || !adjusted.IsFinite()) { validPoints = false; break; }
                float t = (float)i / Math.Max(1, count - 1);
                if (i > 0 && weight > 0 && shapeBlend > 0)
                {
                    var authored = Get(correction, ShapePointField(i), target[i]).AsVector3();
                    adjusted = adjusted.Lerp(authored.IsFinite() ? authored : target[i], shapeBlend);
                }
                var point = i > 0 ? original.Lerp(rotation * adjusted + offset * t * t, (float)weight) : Vector3.Zero;
                if (!point.IsFinite()) { validPoints = false; break; }
                curve.Add(point);
            }
            if (!validPoints) continue;
            var delta = new Vector3[curve.Count]; for (int i = 0; i < delta.Length; i++) delta[i] = curve[i] - target[i];
            motion[controlId] = new Settings { ["points"] = curve.ToArray(), ["delta_points"] = delta, ["influence"] = 1.0 };
        }
        foreach (var node in runtime.FindChildren("*", "MeshInstance3D", true, false))
        {
            var script = node.GetScript().As<Script>(); bool isGrowth = false; while (script != null) { if (script.ResourcePath == "res://Workspaces/ModelWorkspace/growth/KiwiSurfaceGrowthInstance.cs") { isGrowth = true; break; } script = script.GetBaseScript(); }
            if (!isGrowth) continue; var live = node.Get("data").As<Resource>(); live.Set("motion_guides", motion); live.Set("motion_weights", binding["weights"]); live.Set("motion_binding", binding["binding"]); double influence = config["influence"].AsDouble(); live.Set("motion_influence", double.IsFinite(influence) ? Math.Clamp(influence, 0, 1) : 0); node.Call("update_growth");
        }
    }

    private static string ShapePointField(int index) => "shape_point_" + index.ToString(CultureInfo.InvariantCulture);
}
