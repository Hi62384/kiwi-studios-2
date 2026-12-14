using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;
using Array = Godot.Collections.Array;

public partial class CompositeWorkspaceEdits : RefCounted
{
    private static Resource? _clipboard;
    private static string _clipboardRoot = "";
    private readonly CompositingDocument _documents = new();
    private static string Text(Resource value, string property) => value.Get(property).AsString();
    private static Settings Result(bool changed, string selected, string message) => new() { ["changed"] = changed, ["selected_id"] = selected, ["message"] = message };
    private static Resource? FindGraph(Resource document, string id)
    {
        foreach (Variant value in document.Get("graphs").AsGodotArray())
        { var graph = value.As<Resource>(); if (graph != null && Text(graph, "id") == id) return graph; }
        return null;
    }
    private static Dictionary<string, string> Hierarchy(Resource document, string root)
    {
        var ids = new Dictionary<string, string> { [root] = Guid.NewGuid().ToString("N") }; bool expanded = true;
        while (expanded)
        {
            expanded = false;
            foreach (Variant value in document.Get("layers").AsGodotArray())
            {
                var layer = value.As<Resource>(); if (layer == null) continue;
                string id = Text(layer, "id");
                if (ids.ContainsKey(Text(layer, "parent_id")) && !ids.ContainsKey(id)) { ids[id] = Guid.NewGuid().ToString("N"); expanded = true; }
            }
        }
        return ids;
    }
    private static string Remap(Dictionary<string, string> map, string id, bool preserveExternal) => map.TryGetValue(id, out string? replacement) ? replacement : preserveExternal ? id : "";

    public string clone_graph(Resource destination, Resource original, Settings layerIds) =>
        CloneGraph(destination, original, layerIds, true);

    private string CloneGraph(Resource destination, Resource original, Settings layerIds, bool preserveExternal)
    {
        var copy = CompositeWorkspaceHistory.CopyEditableState(original);
        string copyId = Guid.NewGuid().ToString("N");
        copy.Set("id", copyId); copy.Set("name", Text(copy, "name") + " Copy");
        var nodeIds = new Dictionary<string, string>();
        foreach (Variant value in copy.Get("nodes").AsGodotArray())
        {
            var node = value.As<Resource>(); if (node == null) continue;
            string id = Guid.NewGuid().ToString("N"); nodeIds[Text(node, "id")] = id; node.Set("id", id);
            using var settings = node.Get("settings").AsGodotDictionary();
            foreach (string key in CompositeCgiShot.LayerReferenceKeys)
            {
                if (!settings.TryGetValue(key, out var owner)) continue;
                if (layerIds.TryGetValue(owner.AsString(), out var replacement)) settings[key] = replacement;
                // Keep missing calibrated bindings explicit. Removing a shot
                // marker could accidentally enable an uncalibrated pass.
                else if (!preserveExternal && key == "layer_id") settings[key] = "";
            }
            node.Set("settings", settings);
        }
        foreach (Variant value in copy.Get("connections").AsGodotArray())
        {
            var edge = value.As<Resource>(); if (edge == null) continue;
            edge.Set("from_node", Remap(nodeIds, Text(edge, "from_node"), true)); edge.Set("to_node", Remap(nodeIds, Text(edge, "to_node"), true));
        }
        copy.Set("output_node", Remap(nodeIds, Text(copy, "output_node"), true));
        if (copy is CompositeGraph graph)
            foreach (var frame in graph.comments)
            {
                frame.id = Guid.NewGuid().ToString("N");
                frame.members = System.Array.ConvertAll(frame.members, member => Remap(nodeIds, member, true));
            }
        var graphs = destination.Get("graphs").AsGodotArray(); graphs.Add(copy); destination.Set("graphs", graphs); return copyId;
    }

    private Settings CopyHierarchy(Resource source, Resource destination, string root, bool paste)
    {
        var map = Hierarchy(source, root);
        using var layerMap = new Settings();
        foreach (var pair in map) layerMap[pair.Key] = pair.Value;
        bool sameDocument = !paste || Text(source, "document_id") == Text(destination, "document_id");
        string LayerReference(string id) => Remap(map, id,
            sameDocument && id.Length > 0 && _documents.layer_resource(destination, id) != null);
        var copies = new List<Resource>();
        var graphs = new Dictionary<string, string>();
        foreach (Variant value in source.Get("layers").AsGodotArray())
        {
            var original = value.As<Resource>(); if (original == null || !map.ContainsKey(Text(original, "id"))) continue;
            var copy = CompositeWorkspaceHistory.CopyEditableState(original);
            copy.Set("id", map[Text(original, "id")]);
            if (!paste) copy.Set("name", Text(copy, "name") + " Copy");
            copy.Set("parent_id", LayerReference(Text(original, "parent_id")));
            copy.Set("mask_id", LayerReference(Text(original, "mask_id")));
            using (var settings = copy.Get("settings").AsGodotDictionary())
            {
                string timing = settings.GetValueOrDefault(CompositeRotoTiming.Property, "").AsString();
                if (timing.Length > 0)
                {
                    string newTiming = LayerReference(timing);
                    if (newTiming.Length == 0) settings.Remove(CompositeRotoTiming.Property);
                    else settings[CompositeRotoTiming.Property] = newTiming;
                    copy.Set("settings", settings);
                }
                string trackedTiming = settings.GetValueOrDefault(CompositingEvaluator.TrackingTimingLayer, "").AsString();
                if (trackedTiming.Length > 0)
                {
                    string replacement = LayerReference(trackedTiming);
                    // An external clip that was not copied must stay missing,
                    // not switch back to automatic timing.
                    if (replacement.Length > 0) settings[CompositingEvaluator.TrackingTimingLayer] = replacement;
                    copy.Set("settings", settings);
                }
            }
            string graphId = Text(original, "processing_graph_id");
            if (!graphs.TryGetValue(graphId, out var newGraph))
            {
                var graph = graphId.Length > 0 ? FindGraph(source, graphId) : null;
                graphs[graphId] = newGraph = graph == null ? "" : CloneGraph(destination, graph, layerMap, sameDocument);
            }
            copy.Set("processing_graph_id", newGraph);
            copies.Add(copy);
        }
        using var destinationLayers = destination.Get("layers").AsGodotArray();
        var insertionLayer = sameDocument ? _documents.layer_resource(destination, root) : null;
        int position = insertionLayer == null ? destinationLayers.Count : destinationLayers.IndexOf(insertionLayer) + 1;
        foreach (var copy in copies) destinationLayers.Insert(position++, copy);
        destination.Set("layers", destinationLayers);
        var byId = new Dictionary<string, Resource>(); foreach (var copy in copies) byId[Text(copy, "id")] = copy;
        foreach (var copy in copies)
        {
            var remappedChildren = new Godot.Collections.Array<Resource>();
            foreach (Variant childValue in copy.Get("children").AsGodotArray())
            {
                var child = childValue.As<Resource>(); if (child == null) continue;
                string childId = LayerReference(Text(child, "id"));
                if (childId.Length == 0) continue;
                if (byId.TryGetValue(childId, out var newChild)) remappedChildren.Add(newChild);
                else if (_documents.layer_resource(destination, childId) is { } existing) remappedChildren.Add(existing);
            }
            copy.Set("children", remappedChildren);
        }
        var tracks = new List<Settings>();
        foreach (Variant value in source.Get("animation").AsGodotArray())
        {
            var track = value.AsGodotDictionary(); string owner = track.TryGetValue("layer_id", out var found) ? found.AsString() : "";
            if (!map.TryGetValue(owner, out string? newOwner)) continue;
            var copy = track.Duplicate(true); copy["layer_id"] = newOwner; tracks.Add(copy);
        }
        var destinationTracks = destination.Get("animation").AsGodotArray(); foreach (var track in tracks) destinationTracks.Add(track); destination.Set("animation", destinationTracks);
        return Result(true, map[root], paste ? "Paste layer hierarchy" : "Duplicate layer hierarchy");
    }

    public Settings duplicate_layer(Resource document, string selected)
    {
        if (_documents.layer_resource(document, selected) == null) return Result(false, selected, "");
        return CopyHierarchy(document, document, selected, false);
    }
    public Settings copy_layer(Resource document, string selected)
    {
        var layer = _documents.layer_resource(document, selected);
        if (layer == null) return Result(false, selected, "");
        var members = Hierarchy(document, selected);
        var snapshot = new CompositingDocument { document_id = Text(document, "document_id") };
        var graphs = new HashSet<string>();
        using var layers = document.Get("layers").AsGodotArray();
        foreach (var entry in layers)
        {
            if (entry.As<Resource>() is not { } member || !members.ContainsKey(Text(member, "id"))) continue;
            snapshot.layers.Add(CompositeWorkspaceHistory.CopyEditableState(member));
            string graph = Text(member, "processing_graph_id");
            if (graph.Length > 0 && graphs.Add(graph) && FindGraph(document, graph) is { } processing)
                snapshot.graphs.Add(CompositeWorkspaceHistory.CopyEditableState(processing));
        }
        using var animation = document.Get("animation").AsGodotArray();
        foreach (var entry in animation)
        {
            using var track = entry.AsGodotDictionary();
            if (members.ContainsKey(track.GetValueOrDefault("layer_id", "").AsString()))
                snapshot.animation.Add(track.Duplicate(true));
        }
        _clipboard?.Dispose();
        _clipboard = snapshot;
        _clipboardRoot = selected;
        return Result(false, selected, "Copied " + Text(layer, "name"));
    }
    public Settings paste_layer(Resource document)
    {
        if (_clipboard == null) return Result(false, "", "Copy a layer first.");
        return CopyHierarchy(_clipboard, document, _clipboardRoot, true);
    }
    public Settings delete_layer(Resource document, string selected)
    {
        if (_documents.layer_resource(document, selected) == null) return Result(false, selected, "");
        var remove = Hierarchy(document, selected); var layers = document.Get("layers").AsGodotArray();
        for (int i = layers.Count - 1; i >= 0; i--) if (layers[i].As<Resource>() is { } layer && remove.ContainsKey(Text(layer, "id"))) layers.RemoveAt(i);
        document.Set("layers", layers);
        var tracks = document.Get("animation").AsGodotArray();
        for (int i = tracks.Count - 1; i >= 0; i--)
        { var track = tracks[i].AsGodotDictionary(); if (track.TryGetValue("layer_id", out var owner) && remove.ContainsKey(owner.AsString())) tracks.RemoveAt(i); }
        document.Set("animation", tracks);
        if (remove.ContainsKey(Text(document, "solo_layer_id"))) document.Set("solo_layer_id", "");
        return Result(true, "", "Delete layer");
    }
    public Settings move_layer(Resource document, string selected, int direction)
    {
        var layer = _documents.layer_resource(document, selected);
        if (layer == null || direction is not (1 or -1)) return Result(false, selected, "");
        string parent = Text(layer, "parent_id");
        using var layers = document.Get("layers").AsGodotArray();
        int index = layers.IndexOf(layer);
        for (int target = index + direction; target >= 0 && target < layers.Count; target += direction)
        {
            if (layers[target].As<Resource>() is not { } sibling || Text(sibling, "parent_id") != parent) continue;
            layers.RemoveAt(index);
            layers.Insert(target, layer);
            document.Set("layers", layers);
            return Result(true, selected, "Reorder layer");
        }
        return Result(false, selected, "");
    }
    public Settings group_layers(Resource document, Godot.Collections.Array<string> ids)
    {
        if (ids.Count < 2) return Result(false, "", "Select at least two layers to group.");
        var first = _documents.layer_resource(document, ids[0]); if (first == null) return Result(false, "", "");
        string parent = Text(first, "parent_id");
        var selected = ids.ToHashSet();
        if (selected.Count < 2) return Result(false, "", "Select at least two layers to group.");
        using var layers = document.Get("layers").AsGodotArray();
        var members = new List<Resource>();
        int highest = -1;
        for (int index = 0; index < layers.Count; index++)
        {
            if (layers[index].As<Resource>() is not { } layer || !selected.Contains(Text(layer, "id"))) continue;
            if (Text(layer, "parent_id") != parent) return Result(false, "", "Group layers that share the same parent.");
            members.Add(layer);
            highest = index;
        }
        if (members.Count != selected.Count) return Result(false, "", "A selected layer is missing.");
        var group = new CompositeLayer
        {
            name = "Group", kind = (int)CompositeLayer.Kind.Group, parent_id = parent,
            position = (Vector2)document.Get("canvas_size").AsVector2I() * .5f
        };
        layers.Insert(highest, group);
        foreach (var member in members) member.Set("parent_id", group.id);
        document.Set("layers", layers);
        return Result(true, group.id, "Group layers");
    }
    public Settings ungroup_layer(Resource document, string selected)
    {
        var group = _documents.layer_resource(document, selected); if (group == null || group.Get("kind").AsInt32() != (int)CompositeLayer.Kind.Group) return Result(false, selected, "");
        using var layers = document.Get("layers").AsGodotArray();
        string parent = Text(group, "parent_id");
        int at = layers.IndexOf(group);
        var directChildren = new List<Resource>();
        foreach (Variant value in layers)
            if (value.As<Resource>() is { } layer && Text(layer, "parent_id") == selected) directChildren.Add(layer);
        foreach (var child in directChildren)
        {
            if (layers.IndexOf(child) < at) at--;
            layers.Remove(child);
            child.Set("parent_id", parent);
        }
        layers.Remove(group);
        foreach (var child in directChildren) layers.Insert(at++, child);
        document.Set("layers", layers);
        using var tracks = document.Get("animation").AsGodotArray();
        for (int i = tracks.Count - 1; i >= 0; i--)
        {
            using var track = tracks[i].AsGodotDictionary();
            if (track.GetValueOrDefault("layer_id", "").AsString() == selected) tracks.RemoveAt(i);
        }
        document.Set("animation", tracks);
        if (Text(document, "solo_layer_id") == selected) document.Set("solo_layer_id", "");
        return Result(true, directChildren.Count > 0 ? Text(directChildren[^1], "id") : "", "Ungroup layers");
    }
}
