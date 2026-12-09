using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

public partial class ParticleEventGraphAsset
{
    internal static ParticleEventGraphAsset? Derive(ParticleEventGraphAsset parent, ParticleEventGraphAsset edited)
    {
        using var source = parent.Resolve();
        if (source == null || !edited.IsValid()) return null;
        using var original = ParticleCueGraph.Nodes(source.graph);
        using var updated = ParticleCueGraph.Nodes(edited.graph);
        using var patches = new Settings();
        foreach (var (key, value) in updated)
        {
            using var row = value.AsGodotDictionary();
            if (!original.TryGetValue(key, out var before))
            {
                using var added = row.Duplicate(true);
                patches[key] = added;
                continue;
            }
            using var old = before.AsGodotDictionary();
            using var fields = new Settings();
            foreach (var (field, setting) in row)
                if (!old.TryGetValue(field, out var last) || !last.Equals(setting)) fields[field] = setting;
            foreach (var field in old.Keys)
                if (!row.ContainsKey(field)) fields[field] = default(Variant);
            if (fields.Count > 0) patches[key] = fields;
        }
        var oldEdges = ParticleCueGraph.Edges(source.graph);
        var newEdges = ParticleCueGraph.Edges(edited.graph);
        var variant = new ParticleEventGraphAsset
        {
            graph_id = ActorData.new_id(),
            inherits_graph = true,
            base_graph = parent,
            emitters = ChangedBindings(source.emitters, edited.emitters),
            scene_sources = ChangedBindings(source.scene_sources, edited.scene_sources),
            scene_markers = ChangedBindings(source.scene_markers, edited.scene_markers),
            graph = new Settings
            {
                ["node_patches"] = patches,
                ["removed_nodes"] = original.Keys.Where(key => !updated.ContainsKey(key)).Select(key => key.AsString()).ToArray(),
                ["removed_emitters"] = source.emitters.Keys.Where(key => !edited.emitters.ContainsKey(key)).Select(key => key.AsString()).ToArray(),
                ["removed_sources"] = source.scene_sources.Keys.Where(key => !edited.scene_sources.ContainsKey(key)).Select(key => key.AsString()).ToArray(),
                ["removed_markers"] = source.scene_markers.Keys.Where(key => !edited.scene_markers.ContainsKey(key)).Select(key => key.AsString()).ToArray()
            }
        };
        bool baked = ParticleCueGraph.HasCurrentBake(edited.graph);
        if (baked != ParticleCueGraph.HasCurrentBake(source.graph)) variant.graph["bake"] = baked;
        using var sourceComments = source.graph.GetValueOrDefault("comments", new Settings()).AsGodotDictionary();
        using var editedComments = edited.graph.GetValueOrDefault("comments", new Settings()).AsGodotDictionary();
        if (!sourceComments.RecursiveEqual(editedComments))
        {
            using var local = editedComments.Duplicate(true);
            variant.graph["comments"] = local;
        }
        if (edited.graph.TryGetValue("editor_view", out var view)) variant.graph["editor_view"] = view;
        WriteEdges(variant.graph, newEdges.Except(oldEdges), "added_edges");
        WriteEdges(variant.graph, oldEdges.Except(newEdges), "removed_edges");
        return variant;
    }

    private static Settings ChangedBindings(Settings original, Settings edited)
    {
        var changed = new Settings();
        foreach (var (key, value) in edited)
            if (!original.TryGetValue(key, out var previous) || !previous.Equals(value)) changed[key] = value;
        return changed;
    }

    internal ParticleEventGraphAsset? Resolve() => Resolve(new HashSet<ulong>());

    private ParticleEventGraphAsset? Resolve(HashSet<ulong> visited)
    {
        if (version != 1 || graph_id.Length == 0 || visited.Count >= 16 || !visited.Add(GetInstanceId())) return null;
        if (!inherits_graph)
            return IsValid() ? new ParticleEventGraphAsset
            {
                graph_id = graph_id,
                graph = graph.Duplicate(true),
                emitters = emitters.Duplicate(true),
                scene_sources = scene_sources.Duplicate(true),
                scene_markers = scene_markers.Duplicate(true)
            } : null;
        var resolved = base_graph?.Resolve(visited);
        if (resolved == null) return null;
        resolved.graph_id = graph_id;
        foreach (string id in graph.GetValueOrDefault("removed_emitters", Array.Empty<string>()).AsStringArray()) resolved.emitters.Remove(id);
        foreach (string id in graph.GetValueOrDefault("removed_sources", Array.Empty<string>()).AsStringArray()) resolved.scene_sources.Remove(id);
        foreach (string id in graph.GetValueOrDefault("removed_markers", Array.Empty<string>()).AsStringArray()) resolved.scene_markers.Remove(id);
        resolved.emitters.Merge(emitters, true);
        resolved.scene_sources.Merge(scene_sources, true);
        resolved.scene_markers.Merge(scene_markers, true);
        if (graph.TryGetValue("editor_view", out var view)) resolved.graph["editor_view"] = view;
        if (graph.TryGetValue("comments", out var authoredComments) && authoredComments.VariantType == Variant.Type.Dictionary)
        {
            using var local = authoredComments.AsGodotDictionary();
            using var copy = local.Duplicate(true);
            resolved.graph["comments"] = copy;
        }
        using var patches = graph.GetValueOrDefault("node_patches", new Settings()).AsGodotDictionary();
        using var nodes = ParticleCueGraph.Nodes(resolved.graph);
        foreach (string id in graph.GetValueOrDefault("removed_nodes", Array.Empty<string>()).AsStringArray()) nodes.Remove(id);
        foreach (var (id, values) in patches)
        {
            using var fields = values.AsGodotDictionary();
            if (!nodes.TryGetValue(id, out var previous) && !fields.ContainsKey("kind")) continue;
            using var row = previous.VariantType == Variant.Type.Dictionary ? previous.AsGodotDictionary() : new Settings();
            foreach (var (field, value) in fields)
            {
                if (value.VariantType == Variant.Type.Nil) row.Remove(field);
                else row[field] = value;
            }
            nodes[id] = row;
        }
        var edges = new List<ParticleCueGraph.Edge>();
        bool bake = graph.GetValueOrDefault("bake", resolved.graph.ContainsKey(ParticleCueGraph.BakeProperty)).AsBool();
        var rejected = ParticleCueGraph.Edges(graph, "removed_edges").ToHashSet();
        var additions = ParticleCueGraph.Edges(graph, "added_edges");
        foreach (var wire in additions.Concat(ParticleCueGraph.Edges(resolved.graph).Where(wire => !rejected.Contains(wire))))
            if (ParticleCueGraph.CanConnect(nodes, edges, wire)) edges.Add(wire);
        WriteEdges(resolved.graph, edges);
        resolved.graph.Remove(ParticleCueGraph.BakeProperty);
        if (!resolved.IsValid())
        {
            resolved.Dispose();
            return null;
        }
        if (bake)
        {
            using var schedule = ParticleCueGraph.Bake(resolved.graph);
            resolved.graph[ParticleCueGraph.BakeProperty] = schedule;
        }
        return resolved;
    }
}
