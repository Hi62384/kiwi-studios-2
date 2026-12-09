using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

public partial class CompositingWorkspace
{
    internal void OpenLinkedComposition(Resource layer)
    {
        if (!IsInsideTree() || !CurrentLinkedLayer(layer)) return;
        string linked = Text(layer, "source_path");
        if (linked.Length == 0 || !ResourceLoader.Exists(linked))
        {
            status.Text = "The linked composition file is missing.";
            return;
        }
        using var source = ResourceLoader.Load(linked, "", ResourceLoader.CacheMode.Ignore);
        if (source is not CompositingDocument)
        {
            status.Text = "The linked file is not a Kiwi composition.";
            return;
        }
        var tabs = GetTree().GetFirstNodeInGroup("actor_scene_tabs") as ActorSceneTabs;
        if (tabs == null || !tabs.open_composition(ProjectSettings.LocalizePath(linked)))
            status.Text = "Could not open the linked composition tab.";
    }

    internal void MakeLinkedCompositionUnique(Resource layer)
    {
        if (!IsInsideTree() || !CurrentLinkedLayer(layer) || layer.Get("locked").AsBool()) return;
        var parent = document;
        string original = Text(layer, "source_path");
        if (original.Length == 0 || !ResourceLoader.Exists(original))
        {
            status.Text = "The linked composition file is missing.";
            return;
        }
        var dialog = _files.save_dialog(this, FileName(original.GetFile().GetBaseName()) + " Copy.tres");
        dialog.Title = "Save a Unique Composition";
        dialog.FileSelected += destination =>
        {
            dialog.QueueFree();
            if (parent != document || !CurrentLinkedLayer(layer) || layer.Get("locked").AsBool() ||
                Text(layer, "source_path") != original) return;
            if (!destination.EndsWith(".tres", StringComparison.OrdinalIgnoreCase)) destination += ".tres";
            if (Godot.FileAccess.FileExists(destination))
            {
                status.Text = "Choose a new file for the unique composition.";
                return;
            }
            using var source = ResourceLoader.Exists(original)
                ? ResourceLoader.Load(original, "", ResourceLoader.CacheMode.Ignore) as CompositingDocument : null;
            if (source == null)
            {
                status.Text = "The linked composition could not be loaded.";
                return;
            }
            using var copy = (CompositingDocument)source.Duplicate(true);
            copy.document_id = Guid.NewGuid().ToString("N");
            copy.title = destination.GetFile().GetBaseName();
            copy.cache_references.Clear();
            using var result = _files.save_document(copy, destination);
            if (!result["success"].AsBool())
            {
                status.Text = result["message"].AsString();
                return;
            }
            var before = Snapshot();
            layer.Set("source_path", destination);
            _commit("Link the unique composition copy", before);
        };
        dialog.PopupCentered(new Vector2I(650, 440));
    }

    internal void BuildCompositionInstanceControls(Control parent, Resource layer, CompositeInspectorControls controls)
    {
        string linkedPath = Text(layer, "source_path");
        if (linkedPath.Length == 0 || evaluator.LoadLinked(linkedPath) is not CompositingDocument child) return;
        using var options = layer.Get("settings").AsGodotDictionary();
        using var overrides = options.GetValueOrDefault(CompositeInstanceParameters.ValuesKey, default(Variant))
            is { VariantType: Variant.Type.Dictionary } raw ? raw.AsGodotDictionary() : new Settings();
        var active = child.layers.Select(item => Text(item, "processing_graph_id")).ToHashSet(StringComparer.Ordinal);
        double at = evaluator.source_time_for_layer(layer, preview_time);
        bool locked = layer.Get("locked").AsBool();
        FoldableContainer? fold = null;
        VBoxContainer? fields = null;
        foreach (var resource in child.graphs)
        {
            if (resource is not CompositeGraph graph || !active.Contains(graph.id)) continue;
            foreach (var entry in graph.nodes)
            {
                if (entry is not CompositeGraphNode { exposed: true } node) continue;
                using var exposed = CompositeInstanceParameters.Controls(node);
                if (exposed.Count == 0) continue;
                if (fold == null)
                {
                    string foldKey = "instance_fold_" + Text(layer, "id");
                    fold = new FoldableContainer
                    { Title = "Instance Controls", Folded = GetMeta(foldKey, true).AsBool() };
                    fold.FoldingChanged += folded => SetMeta(foldKey, folded);
                    parent.AddChild(fold);
                    fields = new VBoxContainer();
                    fold.AddChild(fields);
                }
                fields!.AddChild(new Label { Text = node.kind });
                foreach (var descriptor in exposed)
                {
                    if (!CompositeInstanceParameters.ReadControl(descriptor.Value, out var control)) continue;
                    string property = descriptor.Key.AsString();
                    string key = CompositeInstanceParameters.Key(graph, node, property);
                    string track = CompositeInstanceParameters.TrackPrefix + key;
                    var inherited = node.settings.GetValueOrDefault(property, control.Default);
                    if (node.parameter_tracks.ContainsKey(property))
                        inherited = node.Sample(property, at, inherited, control.Default.VariantType == Variant.Type.Int);
                    bool overridden = overrides.TryGetValue(key, out var value) &&
                        CompositeInstanceParameters.TryValue(control, value, out value);
                    if (!overridden) value = inherited;
                    string layerId = Text(layer, "id");
                    bool animated = _documents.has_layer_track_resource(document, layerId, track);
                    if (animated)
                    {
                        using var keys = _documents.LayerKeyArray(document, layerId, track);
                        value = CompositingDocument.SampleKeys(keys, preview_time, value, control.Default.VariantType == Variant.Type.Int);
                    }
                    var row = new HBoxContainer();
                    fields.AddChild(row);
                    var column = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
                    row.AddChild(column);
                    if (control.Default.VariantType == Variant.Type.Color)
                    {
                        var picker = controls.color(column, control.Caption, value.AsColor());
                        picker.Disabled = locked;
                        picker.PopupClosed += () => SetInstanceControl(layer, key, picker.Color);
                    }
                    else
                    {
                        var field = controls.number(column, control.Caption, value.AsDouble(), control.Min, control.Max, control.Step);
                        field.Editable = !locked;
                        CompositeInspectorControls.ConnectNumber(field, number =>
                            SetInstanceControl(layer, key, control.Default.VariantType == Variant.Type.Int
                                ? Variant.From((long)Math.Round(number)) : Variant.From(number)));
                    }
                    var keyframe = new Button { Text = animated ? "◆" : "◇", Disabled = locked,
                        TooltipText = "Set an instance keyframe at the parent composition playhead" };
                    row.AddChild(keyframe);
                    keyframe.Pressed += () =>
                    {
                        if (!CurrentLinkedLayer(layer) || layer.Get("locked").AsBool()) return;
                        var before = Snapshot();
                        if (_documents.set_layer_key_resource(document, layerId, track, preview_time, value))
                            _commit("Set composition override keyframe", before);
                        else before.Dispose();
                    };
                    var reset = new Button { Text = "Reset", Disabled = locked || !overridden && !animated,
                        TooltipText = "Clear the override and its keys to follow the source value." };
                    row.AddChild(reset);
                    reset.Pressed += () => SetInstanceControl(layer, key, default);
                }
            }
        }
    }

    private void SetInstanceControl(Resource layer, string key, Variant value)
    {
        if (!CurrentLinkedLayer(layer) || layer.Get("locked").AsBool()) return;
        var before = Snapshot();
        string id = Text(layer, "id");
        string track = CompositeInstanceParameters.TrackPrefix + key;
        if (value.VariantType == Variant.Type.Nil)
            _documents.RemoveInstanceTracks(document, id, track);
        else if (_documents.has_layer_track_resource(document, id, track))
        {
            if (_documents.set_layer_key_resource(document, id, track, preview_time, value))
                _commit("Set composition override keyframe", before);
            else before.Dispose();
            return;
        }
        using var options = layer.Get("settings").AsGodotDictionary();
        using var values = options.GetValueOrDefault(CompositeInstanceParameters.ValuesKey, default(Variant))
            is { VariantType: Variant.Type.Dictionary } raw ? raw.AsGodotDictionary() : new Settings();
        if (value.VariantType == Variant.Type.Nil) values.Remove(key);
        else values[key] = value;
        if (values.Count == 0) options.Remove(CompositeInstanceParameters.ValuesKey);
        else options[CompositeInstanceParameters.ValuesKey] = values;
        layer.Set("settings", options);
        _commit("Change composition instance control", before);
    }

    internal void PrecomposeGroup(Resource group)
    {
        if (document is not CompositingDocument parent || !IsInsideTree() || !CurrentGroup(group)) return;
        string groupId = Text(group, "id");
        var dialog = _files.save_dialog(this, FileName(Text(group, "name")) + ".tres");
        dialog.Title = "Save Group as Composition";
        dialog.FileSelected += destination =>
        {
            dialog.QueueFree();
            if (document != parent || !CurrentGroup(group)) return;
            if (!destination.EndsWith(".tres", StringComparison.OrdinalIgnoreCase)) destination += ".tres";
            if (Godot.FileAccess.FileExists(destination))
            {
                status.Text = "Choose a new file for the precomposition.";
                return;
            }

            using var nested = ExtractGroup(parent, group, destination.GetFile().GetBaseName(), out var moved,
                out var graphs, out string reason);
            if (nested == null)
            {
                status.Text = reason;
                return;
            }
            using var result = _files.save_document(nested, destination);
            if (!result["success"].AsBool())
            {
                status.Text = result["message"].AsString();
                return;
            }

            var before = Snapshot();
            var remainingLayers = new Godot.Collections.Array<Resource>();
            foreach (var layer in parent.layers)
                if (!moved.Contains(Text(layer, "id"))) remainingLayers.Add(layer);
            parent.layers = remainingLayers;
            var remainingGraphs = new Godot.Collections.Array<Resource>();
            foreach (var graph in parent.graphs)
                if (!graphs.Contains(Text(graph, "id"))) remainingGraphs.Add(graph);
            parent.graphs = remainingGraphs;
            if (graphs.Contains(parent.active_graph_id))
            {
                parent.active_graph_id = "";
                selected_graph_node_id = "";
                _graphSelection.Clear();
                _selectedCommentId = "";
            }
            if (moved.Contains(parent.solo_layer_id)) parent.solo_layer_id = groupId;
            var remainingAnimation = new Godot.Collections.Array<Settings>();
            foreach (var track in parent.animation)
                if (!moved.Contains(track.GetValueOrDefault("layer_id", "").AsString())) remainingAnimation.Add(track);
            parent.animation = remainingAnimation;

            group.Set("kind", (int)CompositeLayer.Kind.LinkedComposition);
            if (graphs.Contains(Text(group, "processing_graph_id"))) group.Set("processing_graph_id", "");
            group.Set("source_path", destination);
            group.Set("source_time_offset", group.Get("start_time"));
            group.Set("playback_speed", 1d);
            group.Set("children", new Godot.Collections.Array<Resource>());
            selected_id = groupId;
            _commit("Precompose group", before);
        };
        dialog.PopupCentered(new Vector2I(650, 440));
    }

    private bool CurrentGroup(Resource group) => GodotObject.IsInstanceValid(group) &&
        group.Get("kind").AsInt32() == (int)CompositeLayer.Kind.Group && !group.Get("locked").AsBool() &&
        Layer(Text(group, "id")) == group;

    private static CompositingDocument? ExtractGroup(CompositingDocument parent, Resource group, string title,
        out HashSet<string> moved, out HashSet<string> graphs, out string error)
    {
        moved = new HashSet<string>(StringComparer.Ordinal);
        graphs = new HashSet<string>(StringComparer.Ordinal);
        error = "";
        using (var settings = group.Get("settings").AsGodotDictionary())
            if (settings.GetValueOrDefault("pass_through", false).AsBool())
            {
                error = "Set the group to Isolated before precomposing. Pass Through depends on layers below the group.";
                return null;
            }

        string root = Text(group, "id");
        string rootGraph = Text(group, "processing_graph_id");
        bool wrap = rootGraph.Length > 0;
        if (wrap)
        {
            if (!parent.graphs.Any(graph => Text(graph, "id") == rootGraph))
            {
                error = "Resolve the group's missing processing graph before precomposing.";
                return null;
            }
            graphs.Add(rootGraph);
        }
        var parents = parent.layers.ToLookup(layer => Text(layer, "parent_id"), StringComparer.Ordinal);
        var pending = new Queue<string>();
        pending.Enqueue(root);
        while (pending.Count > 0)
        {
            foreach (var child in parents[pending.Dequeue()])
            {
                string id = Text(child, "id");
                if (id != root && moved.Add(id)) pending.Enqueue(id);
            }
        }
        if (moved.Count == 0)
        {
            error = "The group has no layers to precompose.";
            return null;
        }

        foreach (var layer in parent.layers)
        {
            bool inside = moved.Contains(Text(layer, "id"));
            string mask = Text(layer, "mask_id"), graph = Text(layer, "processing_graph_id");
            if (mask.Length > 0 && inside != moved.Contains(mask))
            {
                error = "The group has a mask link crossing its boundary. Keep each mask with the layers that use it.";
                return null;
            }
            using var options = layer.Get("settings").AsGodotDictionary();
            string timing = options.GetValueOrDefault(CompositeRotoTiming.Property, "").AsString();
            if (timing.Length > 0 && inside != moved.Contains(timing))
            {
                error = "Keep each source-timed roto mask and its timing video in the same composition.";
                return null;
            }
            if (inside && graph.Length > 0) graphs.Add(graph);
        }
        foreach (var layer in parent.layers)
            if (Text(layer, "id") != root && !moved.Contains(Text(layer, "id")) && graphs.Contains(Text(layer, "processing_graph_id")))
            {
                error = "A processing graph is shared across the group boundary.";
                return null;
            }
        foreach (var graph in parent.graphs)
        {
            bool inside = graphs.Contains(Text(graph, "id"));
            using var nodes = graph.Get("nodes").AsGodotArray();
            foreach (var value in nodes)
            {
                if (value.As<Resource>() is not { } node) continue;
                using var options = node.Get("settings").AsGodotDictionary();
                string sourceId = options.GetValueOrDefault("layer_id", "").AsString();
                if (sourceId.Length == 0 || inside == moved.Contains(sourceId) || inside && wrap && sourceId == root) continue;
                error = "A graph references layers across the group boundary.";
                return null;
            }
        }

        var nested = new CompositingDocument
        {
            title = title, canvas_size = parent.canvas_size, pixel_aspect_ratio = parent.pixel_aspect_ratio,
            frame_rate = parent.frame_rate, duration = parent.duration, working_color_space = parent.working_color_space,
            input_color_settings = parent.input_color_settings.Duplicate(true),
            output_color_settings = parent.output_color_settings.Duplicate(true),
            processing_settings = parent.processing_settings.Duplicate(true),
            render_settings = parent.render_settings.Duplicate(true),
            solo_layer_id = moved.Contains(parent.solo_layer_id) ? parent.solo_layer_id : "",
            active_graph_id = graphs.Contains(parent.active_graph_id) ? parent.active_graph_id : ""
        };
        if (wrap)
            nested.layers.Add(new CompositeLayer
            {
                id = root, name = Text(group, "name"), kind = (int)CompositeLayer.Kind.Group,
                processing_graph_id = rootGraph, position = (Vector2)parent.canvas_size * .5f
            });
        foreach (var layer in parent.layers)
        {
            if (!moved.Contains(Text(layer, "id"))) continue;
            var copy = (Resource)layer.Duplicate(true);
            if (!wrap && Text(copy, "parent_id") == root) copy.Set("parent_id", "");
            nested.layers.Add(copy);
        }
        foreach (var graph in parent.graphs)
            if (graphs.Contains(Text(graph, "id"))) nested.graphs.Add((Resource)graph.Duplicate(true));
        foreach (var track in parent.animation)
            if (moved.Contains(track.GetValueOrDefault("layer_id", "").AsString())) nested.animation.Add(track.Duplicate(true));
        return nested;
    }

    private bool CurrentLinkedLayer(Resource layer) =>
        GodotObject.IsInstanceValid(layer) && layer.Get("kind").AsInt32() == (int)CompositeLayer.Kind.LinkedComposition &&
        Layer(Text(layer, "id")) == layer;
}
