using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

[GlobalClass]
public partial class ParticleEventGraphAsset : Resource
{
    [Export] public int version { get; set; } = 1;
    [Export] public string graph_id { get; set; } = "";
    [Export] public Settings graph { get; set; } = new();
    [Export] public Settings emitters { get; set; } = new();
    [Export] public Settings scene_sources { get; set; } = new();
    [Export] public Settings scene_markers { get; set; } = new();
    [Export] public bool inherits_graph { get; set; }
    [Export] public ParticleEventGraphAsset? base_graph { get; set; }

    internal static bool IsSceneSource(ActorData actor) => actor.id.Length > 0;
    private static readonly string[] EmitterFields = { "emitter", "source_emitter" };

    internal static ParticleEventGraphAsset Capture(Settings graph, Settings stack, ActorTimeline timeline, HashSet<string>? selection = null)
    {
        var asset = new ParticleEventGraphAsset { graph_id = ActorData.new_id(), graph = graph.Duplicate(true) };
        asset.graph.Remove("variant_source");
        using var nodes = ParticleCueGraph.Nodes(asset.graph);
        if (selection != null)
        {
            asset.graph.Remove("comments");
            foreach (var id in nodes.Keys)
                if (!selection.Contains(id.AsString())) nodes.Remove(id);
            var edges = ParticleCueGraph.Edges(graph).Where(edge => selection.Contains(edge.From) && selection.Contains(edge.To));
            WriteEdges(asset.graph, edges);
            asset.graph.Remove(ParticleCueGraph.BakeProperty);
        }
        using var rows = stack.GetValueOrDefault("rows", new Settings()).AsGodotDictionary();
        foreach (var entry in nodes.Values)
        {
            if (entry.VariantType != Variant.Type.Dictionary) continue;
            using var node = entry.AsGodotDictionary();
            foreach (string field in EmitterFields)
                CaptureEmitter(node.GetValueOrDefault(field, "").AsString());
            if (node.GetValueOrDefault("event_kind", "").AsString() == "timeline_marker")
                CaptureMarker(node.GetValueOrDefault("marker_id", "").AsString());
            else CaptureSource(node.GetValueOrDefault("source_actor", "").AsString());
            if (node.GetValueOrDefault("kind", -1).AsInt32() != ParticleCueGraph.LinkedGraphKind) continue;
            using var boundEmitters = ParticleLinkedSubgraph.Bindings(node, false);
            using var boundSources = ParticleLinkedSubgraph.Bindings(node, true);
            using var boundMarkers = ParticleLinkedSubgraph.Bindings(node, ParticleLinkedSubgraph.MarkerField);
            foreach (var id in boundEmitters.Values) CaptureEmitter(id.AsString());
            foreach (var id in boundSources.Values) CaptureSource(id.AsString());
            foreach (var id in boundMarkers.Values) CaptureMarker(id.AsString());

            void CaptureEmitter(string id)
            {
                if (id.Length == 0 || !rows.TryGetValue(id, out var row) || row.VariantType != Variant.Type.Dictionary) return;
                using var emitter = row.AsGodotDictionary();
                asset.emitters[id] = emitter.GetValueOrDefault("title", "Emitter");
            }

            void CaptureSource(string id)
            {
                if (id.Length > 0 && timeline.actor_for_id(id) is { } actor && IsSceneSource(actor))
                    asset.scene_sources[id] = actor.display_name;
            }

            void CaptureMarker(string id)
            {
                if (timeline.FindMarker(id) is { } marker) asset.scene_markers[id] = marker.caption;
            }
        }
        return asset;
    }

    internal bool IsValid()
    {
        if (version != 1 || graph_id.Length == 0 || !graph.TryGetValue("nodes", out var payload) ||
            payload.VariantType != Variant.Type.Dictionary) return false;
        using var nodes = payload.AsGodotDictionary();
        if (nodes.Count is < 1 or > ParticleCueGraph.MaximumNodes) return false;
        int outputs = 0, secondsOutputs = 0, tintOutputs = 0, offsetOutputs = 0, amountOutputs = 0, numberOutputs = 0, vectorOutputs = 0, colorOutputs = 0, booleanOutputs = 0, directionOutputs = 0, transformOutputs = 0, energyOutputs = 0, eventNumberOutputs = 0, eventVectorOutputs = 0, eventColorOutputs = 0;
        foreach (var node in nodes)
        {
            if (node.Key.VariantType != Variant.Type.String || node.Value.VariantType != Variant.Type.Dictionary ||
                !NodeName(node.Key.AsString())) return false;
            using var values = node.Value.AsGodotDictionary();
            int kind = values.GetValueOrDefault("kind", -1).AsInt32();
            if (kind < 0 || kind >= ParticleCueGraph.Names.Length || !values.GetValueOrDefault("position", Vector2.Zero).AsVector2().IsFinite())
                return false;
            if (kind == ParticleCueGraph.GraphOutputKind && ++outputs > 1) return false;
            if (kind == ParticleCueGraph.SecondsOutputKind && ++secondsOutputs > 1) return false;
            if (kind == ParticleCueGraph.TintOutputKind && ++tintOutputs > 1) return false;
            if (kind == ParticleCueGraph.OffsetOutputKind && ++offsetOutputs > 1) return false;
            if (kind == ParticleCueGraph.AmountOutputKind && ++amountOutputs > 1) return false;
            if (kind == ParticleCueGraph.NumberOutputKind && ++numberOutputs > 1) return false;
            if (kind == ParticleCueGraph.VectorOutputKind && ++vectorOutputs > 1) return false;
            if (kind == ParticleCueGraph.ColorOutputKind && ++colorOutputs > 1) return false;
            if (kind == ParticleCueGraph.BooleanOutputKind && ++booleanOutputs > 1) return false;
            if (kind == ParticleCueGraph.DirectionOutputKind && ++directionOutputs > 1) return false;
            if (kind == ParticleCueGraph.TransformOutputKind && ++transformOutputs > 1) return false;
            if (kind == ParticleCueGraph.EnergyOutputKind && ++energyOutputs > 1) return false;
            if (kind == ParticleCueGraph.EventNumberOutputKind && ++eventNumberOutputs > 1) return false;
            if (kind == ParticleCueGraph.EventVectorOutputKind && ++eventVectorOutputs > 1) return false;
            if (kind == ParticleCueGraph.EventColorOutputKind && ++eventColorOutputs > 1) return false;
        }
        if (graph.TryGetValue("edges", out var wireData) && wireData.VariantType != Variant.Type.Array) return false;
        using var authored = graph.GetValueOrDefault("edges", new Godot.Collections.Array()).AsGodotArray();
        var validEdges = new List<ParticleCueGraph.Edge>();
        foreach (var wire in ParticleCueGraph.Edges(graph))
        {
            if (!ParticleCueGraph.CanConnect(nodes, validEdges, wire)) return false;
            validEdges.Add(wire);
        }
        return validEdges.Count == authored.Count;
    }

    private static bool NodeName(string value) =>
        value.Length is > 0 and <= 128 && value.All(character => char.IsLetterOrDigit(character) || character is '_' or '-');

    internal static void WriteEdges(Settings target, IEnumerable<ParticleCueGraph.Edge> edges, string field = "edges")
    {
        using var array = new Godot.Collections.Array();
        foreach (var edge in edges)
        {
            using var data = edge.ToData();
            array.Add(data);
        }
        target[field] = array;
    }

    internal static bool Insert(Settings target, Settings asset, Vector2 position)
        => Insert(target, asset, position, out _);

    internal static bool Insert(Settings target, Settings asset, Vector2 position, out string reason)
    {
        reason = "";
        using var existing = ParticleCueGraph.Nodes(target);
        using var incoming = ParticleCueGraph.Nodes(asset);
        using var comments = target.GetValueOrDefault("comments", new Settings()).AsGodotDictionary();
        using var incomingComments = asset.GetValueOrDefault("comments", new Settings()).AsGodotDictionary();
        var existingEdges = ParticleCueGraph.Edges(target);
        var incomingEdges = ParticleCueGraph.Edges(asset);
        using var authoredExistingEdges = target.GetValueOrDefault("edges", new Godot.Collections.Array()).AsGodotArray();
        using var authoredIncomingEdges = asset.GetValueOrDefault("edges", new Godot.Collections.Array()).AsGodotArray();
        // Refuse an incomplete copy before changing the target graph.
        if (existingEdges.Count != authoredExistingEdges.Count || incomingEdges.Count != authoredIncomingEdges.Count ||
            existingEdges.Count + incomingEdges.Count > ParticleCueGraph.MaximumEdges ||
            incomingEdges.Any(edge => !incoming.ContainsKey(edge.From) || !incoming.ContainsKey(edge.To)))
        {
            reason = "The copied graph has missing or too many connections.";
            return false;
        }
        // Check types, duplicate input connections and cycles before adding any nodes.
        var checkedEdges = new List<ParticleCueGraph.Edge>();
        foreach (var edge in existingEdges)
        {
            if (!ParticleCueGraph.CanConnect(existing, checkedEdges, edge))
            {
                reason = "The current graph has an invalid connection. Repair it before inserting nodes.";
                return false;
            }
            checkedEdges.Add(edge);
        }
        checkedEdges.Clear();
        foreach (var edge in incomingEdges)
        {
            if (!ParticleCueGraph.CanConnect(incoming, checkedEdges, edge))
            {
                reason = "The copied graph has an invalid connection or a cycle.";
                return false;
            }
            checkedEdges.Add(edge);
        }
        if (incoming.Count == 0 && incomingComments.Count == 0 || existing.Count + incoming.Count > ParticleCueGraph.MaximumNodes ||
            comments.Count + incomingComments.Count > 32 ||
            HasOutput(existing, ParticleCueGraph.GraphOutputKind) && HasOutput(incoming, ParticleCueGraph.GraphOutputKind) ||
            HasOutput(existing, ParticleCueGraph.SecondsOutputKind) && HasOutput(incoming, ParticleCueGraph.SecondsOutputKind) ||
            HasOutput(existing, ParticleCueGraph.TintOutputKind) && HasOutput(incoming, ParticleCueGraph.TintOutputKind) ||
            HasOutput(existing, ParticleCueGraph.OffsetOutputKind) && HasOutput(incoming, ParticleCueGraph.OffsetOutputKind) ||
            HasOutput(existing, ParticleCueGraph.AmountOutputKind) && HasOutput(incoming, ParticleCueGraph.AmountOutputKind) ||
            HasOutput(existing, ParticleCueGraph.NumberOutputKind) && HasOutput(incoming, ParticleCueGraph.NumberOutputKind) ||
            HasOutput(existing, ParticleCueGraph.VectorOutputKind) && HasOutput(incoming, ParticleCueGraph.VectorOutputKind) ||
            HasOutput(existing, ParticleCueGraph.ColorOutputKind) && HasOutput(incoming, ParticleCueGraph.ColorOutputKind) ||
            HasOutput(existing, ParticleCueGraph.BooleanOutputKind) && HasOutput(incoming, ParticleCueGraph.BooleanOutputKind) ||
            HasOutput(existing, ParticleCueGraph.DirectionOutputKind) && HasOutput(incoming, ParticleCueGraph.DirectionOutputKind) ||
            HasOutput(existing, ParticleCueGraph.TransformOutputKind) && HasOutput(incoming, ParticleCueGraph.TransformOutputKind) ||
            HasOutput(existing, ParticleCueGraph.EnergyOutputKind) && HasOutput(incoming, ParticleCueGraph.EnergyOutputKind) ||
            HasOutput(existing, ParticleCueGraph.EventNumberOutputKind) && HasOutput(incoming, ParticleCueGraph.EventNumberOutputKind) ||
            HasOutput(existing, ParticleCueGraph.EventVectorOutputKind) && HasOutput(incoming, ParticleCueGraph.EventVectorOutputKind) ||
            HasOutput(existing, ParticleCueGraph.EventColorOutputKind) && HasOutput(incoming, ParticleCueGraph.EventColorOutputKind))
        {
            reason = "The graph has no room for these nodes, or already has an output of the same type.";
            return false;
        }
        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        Vector2 anchor = new(float.PositiveInfinity, float.PositiveInfinity);
        foreach (var value in incoming.Values.Concat(incomingComments.Values))
        {
            if (value.VariantType != Variant.Type.Dictionary) continue;
            using var row = value.AsGodotDictionary();
            var current = row.GetValueOrDefault("position", Vector2.Zero).AsVector2();
            if (current.IsFinite()) anchor = anchor.Min(current);
        }
        if (!anchor.IsFinite()) { reason = "The copied nodes have no valid position."; return false; }
        foreach (var (id, value) in incoming)
        {
            string nodeId = "n" + ActorData.new_id();
            ids[id.AsString()] = nodeId;
            using var original = value.AsGodotDictionary();
            using var node = original.Duplicate(true);
            node["position"] = position + node.GetValueOrDefault("position", Vector2.Zero).AsVector2() - anchor;
            existing[nodeId] = node;
        }
        var edges = existingEdges.Concat(incomingEdges
            .Select(wire => wire with { From = ids[wire.From], To = ids[wire.To] }));
        target["nodes"] = existing;
        WriteEdges(target, edges);
        foreach (var value in incomingComments.Values)
        {
            if (value.VariantType != Variant.Type.Dictionary) continue;
            using var original = value.AsGodotDictionary();
            using var copied = original.Duplicate(true);
            copied["position"] = position + copied.GetValueOrDefault("position", Vector2.Zero).AsVector2() - anchor;
            copied["members"] = copied.GetValueOrDefault("members", Array.Empty<string>()).AsStringArray()
                .Where(ids.ContainsKey).Select(id => ids[id]).ToArray();
            comments[ActorData.new_id()] = copied;
        }
        if (incomingComments.Count > 0) target["comments"] = comments;
        return true;
    }

    internal static bool HasOutput(Settings nodes, int kind)
    {
        foreach (var value in nodes.Values)
        {
            if (value.VariantType != Variant.Type.Dictionary) continue;
            using var row = value.AsGodotDictionary();
            if (row.GetValueOrDefault("kind", -1).AsInt32() == kind) return true;
        }
        return false;
    }

    internal Settings Rebind(ActorTimeline timeline, Settings stack, out int missingCount)
    {
        var copy = graph.Duplicate(true);
        using var nodes = ParticleCueGraph.Nodes(copy);
        using var rows = stack.GetValueOrDefault("rows", new Settings()).AsGodotDictionary();
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in rows)
        {
            if (entry.Value.VariantType != Variant.Type.Dictionary) continue;
            using var value = entry.Value.AsGodotDictionary();
            names[entry.Key.AsString()] = value.GetValueOrDefault("title", "Emitter").AsString();
        }
        var sources = timeline.actors.Where(IsSceneSource).ToDictionary(actor => actor.id, actor => actor.display_name, StringComparer.Ordinal);
        var markers = timeline.Markers.ToDictionary(marker => marker.id, marker => marker.caption, StringComparer.Ordinal);
        var unmatched = new HashSet<(string Kind, string Id)>();
        bool changed = false;
        foreach (var value in nodes.Values)
        {
            using var node = value.AsGodotDictionary();
            foreach (string key in EmitterFields) RebindField(node, key, emitters, names, "emitter");
            if (node.GetValueOrDefault("event_kind", "").AsString() == "timeline_marker")
                RebindField(node, "marker_id", scene_markers, markers, "marker");
            else RebindField(node, "source_actor", scene_sources, sources, "actor");
            if (node.GetValueOrDefault("kind", -1).AsInt32() != ParticleCueGraph.LinkedGraphKind) continue;
            using var boundEmitters = ParticleLinkedSubgraph.Bindings(node, false);
            using var boundSources = ParticleLinkedSubgraph.Bindings(node, true);
            using var boundMarkers = ParticleLinkedSubgraph.Bindings(node, ParticleLinkedSubgraph.MarkerField);
            foreach (var key in boundEmitters.Keys) RebindField(boundEmitters, key.AsString(), emitters, names, "emitter");
            foreach (var key in boundSources.Keys) RebindField(boundSources, key.AsString(), scene_sources, sources, "actor");
            foreach (var key in boundMarkers.Keys) RebindField(boundMarkers, key.AsString(), scene_markers, markers, "marker");
        }
        if (changed && ParticleCueGraph.HasCurrentBake(graph))
        {
            using var schedule = ParticleCueGraph.Bake(copy);
            copy[ParticleCueGraph.BakeProperty] = schedule;
        }
        missingCount = unmatched.Count;
        return copy;

        void RebindField(Settings node, string key, Settings previous, Dictionary<string, string> current, string kind)
        {
            string old = node.GetValueOrDefault(key, "").AsString();
            if (old.Length == 0 || old == ParticleLinkedSubgraph.MissingSource || current.ContainsKey(old)) return;
            string caption = previous.GetValueOrDefault(old, "").AsString();
            var matches = current.Where(candidate => caption.Length > 0 && candidate.Value.Equals(caption,
                StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if (matches.Length == 1)
            {
                node[key] = matches[0].Key;
                changed = true;
            }
            else unmatched.Add((kind, old));
        }
    }
}
