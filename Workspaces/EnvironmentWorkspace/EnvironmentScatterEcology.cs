using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class EnvironmentRuntimeOperations
{
    private void SyncScatterLayers(Node3D owner, Dictionary<string, (Resource Item, Node3D Node, Settings Metadata)> layers)
    {
        var visited = new Dictionary<string, bool>(StringComparer.Ordinal);
        // Check each chain independently: memoized traversal must not make the
        // 16-link limit depend on which layer is listed first in the document.
        string Source(string id) => EcologySource(Get(layers[id].Metadata, "scatter").AsGodotObject() as KiwiEnvironmentScatter);
        bool ValidChain(string id)
        {
            var chain = new HashSet<string>(StringComparer.Ordinal) { id };
            for (int links = 0; ; links++)
            {
                string source = Source(id);
                if (source.Length == 0) return true;
                if (links >= 16 || !layers.ContainsKey(source) || !chain.Add(source)) return false;
                id = source;
            }
        }
        bool Visit(string id)
        {
            if (visited.TryGetValue(id, out bool valid)) return valid;
            var layer = layers[id];
            var rules = Get(layer.Metadata, "scatter").AsGodotObject() as KiwiEnvironmentScatter;
            string source = EcologySource(rules);
            visited[id] = false;
            if (!ValidChain(id) || source.Length > 0 && !Visit(source))
            {
                Error(owner, $"{layer.Item.Get("title").AsString()}: invalid scatter relationship. Choose an existing layer without a cycle (16 links maximum).");
                var signatures = State(owner, "signatures");
                if (signatures.Remove(id))
                {
                    using var empty = new Settings();
                    layer.Node.SetMeta("scatter_result", empty);
                    if (rules != null) install_scatter(owner, layer.Node, empty, rules);
                }
                CancelScatterJob(owner, id);
                return false;
            }
            scatter(owner, layer.Item, layer.Node, layer.Metadata);
            world_render(owner, layer.Item, layer.Node);
            return visited[id] = true;
        }

        foreach (string id in layers.Keys) Visit(id);
    }

    private static string EcologySource(KiwiEnvironmentScatter? rules) =>
        rules is { ecology_strength: > 0 } ? rules.ecology_layer : "";

    private static Vector3 TerrainSun(Resource document, Node3D node, KiwiEnvironmentScatter? rules)
    {
        if (rules is not { surface_domain: 0 } ||
            rules.sunlight_range == new Vector2(0, 1) && (!rules.UsesCanopy || EcologySource(rules).Length == 0))
            return Vector3.Zero;
        using var sunlight = document.Get("sunlight").AsGodotDictionary();
        if (!Get(sunlight, "enabled", true).AsBool() || Mathf.Abs(node.Basis.Determinant()) < 1e-8f) return Vector3.Zero;
        var rotation = Get(sunlight, "rotation", new Vector3(-45, -30, 0)).AsVector3();
        var toward = node.Basis.Inverse() * Basis.FromEuler(rotation * (Mathf.Pi / 180)).Z;
        return toward.IsFinite() ? toward.Normalized() : Vector3.Zero;
    }

    private static void CancelScatterJob(Node3D owner, string id)
    {
        var jobs = State(owner, "scatter_jobs");
        if (!jobs.TryGetValue(id, out var job)) return;
        var worker = job.AsGodotDictionary()["job"].As<EnvironmentScatterJob>();
        worker.cancel();
        owner.Get("_retired_scatter").AsGodotArray().Add(worker);
        jobs.Remove(id);
    }

    private static bool EcologyState(Node3D owner, Node3D destination, KiwiEnvironmentScatter? rules,
        out long key, out Node3D? source, out Transform3D relative)
    {
        string id = EcologySource(rules);
        key = 0;
        source = null;
        relative = Transform3D.Identity;
        if (id.Length == 0) return true;
        if (State(owner, "scatter_jobs").ContainsKey(id) ||
            !State(owner, "signatures").TryGetValue(id, out var signature) ||
            Get(State(owner, "nodes"), id).As<Node3D>() is not { } node || !node.HasMeta("scatter_result")) return false;
        if (!destination.Transform.IsFinite() || Mathf.Abs(destination.Transform.Basis.Determinant()) < 1e-8f) return false;
        relative = destination.Transform.AffineInverse() * node.Transform;
        if (!relative.IsFinite()) return false;
        using var state = new GArray { signature, relative };
        if (rules!.UsesCanopy || rules.ecology_mode == KiwiEnvironmentScatter.RootCompetition) state.Add(node.Visible);
        key = Hash(state);
        source = node;
        return true;
    }

    private static Vector3[]? EcologyPoints(Node3D? source, Transform3D relative, KiwiEnvironmentScatter? rules)
    {
        if (source == null) return null;
        bool canopy = rules?.UsesCanopy == true;
        if (!source.Visible && (canopy || rules?.ecology_mode == KiwiEnvironmentScatter.RootCompetition))
            return Array.Empty<Vector3>();
        using var result = source.GetMeta("scatter_result").AsGodotDictionary();
        using var batches = result.GetValueOrDefault("batches", new Settings()).AsGodotDictionary();
        var points = new List<Vector3>(Math.Clamp(result.GetValueOrDefault("count", 0).AsInt32(), 0, 20000));
        foreach (var value in batches.Values)
        {
            using var poses = value.AsGodotArray();
            foreach (var pose in poses)
            {
                var transform = pose.AsTransform3D();
                if (!transform.IsFinite()) continue;
                var center = canopy ? transform * (Vector3.Up * rules!.canopy_height) : transform.Origin;
                var point = relative * center;
                if (point.IsFinite()) points.Add(point);
            }
        }
        return points.ToArray();
    }
}
