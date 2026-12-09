using Godot;
using System;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

public partial class CompositingWorkspace
{
    private OptionButton? _graphPicker;

    internal void AddGraphPicker(Node parent)
    {
        var picker = new OptionButton
        {
            TooltipText = "Switch between node graphs and open group definitions.",
            FitToLongestItem = false, Visible = false
        };
        _graphPicker = picker;
        parent.AddChild(picker);
        picker.ItemSelected += index =>
        {
            if (_refreshing) return;
            if (_graph_by_id(picker.GetItemMetadata((int)index).AsString()) is CompositeGraph graph)
                SelectGroupGraph(graph);
        };
    }

    private void RefreshGraphPicker(Resource? active)
    {
        if (_graphPicker is not { } picker) return;
        picker.Clear();
        picker.Visible = mode == 1;
        using var graphs = document.Get("graphs").AsGodotArray();
        foreach (var entry in graphs)
        {
            if (entry.As<Resource>() is not CompositeGraph graph) continue;
            int index = picker.ItemCount;
            string name = graph.group_source_path.Length > 0 ? graph.name + " · group source"
                : graph.group_owner_node.Length > 0 ? graph.name + " · unique group"
                : graph.name;
            picker.AddItem(name);
            picker.SetItemMetadata(index, graph.id);
            if (graph == active) picker.Select(index);
        }
        picker.Disabled = picker.ItemCount <= 1;
    }

    private void SelectGroupGraph(CompositeGraph graph)
    {
        document.Set("active_graph_id", graph.id);
        SelectGroupGraphOutput(graph);
        _refresh_graph();
        _refresh_inspector();
        _render();
        _frame_graph_selection();
    }

    private void SelectGroupGraphOutput(CompositeGraph graph)
    {
        _graphSelection.Clear();
        _selectedCommentId = "";
        string output = CompositeGraph.PreviewOutput(graph);
        selected_graph_node_id = output.Length > 0 ? output
            : graph.nodes.OfType<CompositeGraphNode>().LastOrDefault()?.id ?? "";
    }

    private void OpenGroupDefinition(CompositeGraph source, string sourcePath, string ownerGraph = "", string ownerNode = "")
    {
        using var graphs = document.Get("graphs").AsGodotArray();
        foreach (var entry in graphs)
        {
            if (entry.As<Resource>() is not CompositeGraph open) continue;
            bool same = sourcePath.Length > 0 ? open.group_source_path == sourcePath
                : open.group_owner_graph == ownerGraph && open.group_owner_node == ownerNode;
            if (!same) continue;
            SelectGroupGraph(open);
            return;
        }
        var before = Snapshot();
        var copy = GroupDefinitionCopy(source);
        copy.id = Guid.NewGuid().ToString("N");
        copy.group_source_path = sourcePath;
        copy.group_owner_graph = ownerGraph;
        copy.group_owner_node = ownerNode;
        AddGroupGraph(copy);
        SelectGroupGraphOutput(copy);
        _commit("Open node group definition", before);
        _frame_graph_selection();
        status.Text = sourcePath.Length > 0 ? "Editing group source · " + sourcePath : "Editing a unique node group";
    }

    internal CompositeGraph? ReadGroup(CompositeGraphNode node) => CompositeLinkedGroup.Definition(node.settings, evaluator.LoadLinked);

    internal void BuildLinkedGroupInspector(Control parent, CompositeGraph host, CompositeGraphNode instance,
        CompositeInspectorControls controls)
    {
        string path = instance.settings.GetValueOrDefault(CompositeLinkedGroup.Path, "").AsString();
        var definition = ReadGroup(instance);
        var heading = new Label
        {
            Text = path.Length > 0 ? path.GetFile() : definition?.name ?? "Choose a group",
            TooltipText = path,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
        };
        parent.AddChild(heading);
        var actions = new HBoxContainer();
        parent.AddChild(actions);
        var choose = new Button { Text = "Choose…" };
        var edit = new Button { Text = "Edit", Disabled = definition == null };
        var unique = new Button { Text = "Make unique", Disabled = definition == null || path.Length == 0 };
        actions.AddChild(choose);
        actions.AddChild(edit);
        actions.AddChild(unique);
        choose.Pressed += () => ChooseLinkedGroup(host, instance);
        edit.Pressed += () => EditLinkedGroup(host, instance);
        unique.Pressed += () => MakeLinkedGroupUnique(host, instance);
        var refresh = new Button
        {
            Text = "Refresh ports", Disabled = definition == null,
            TooltipText = "Load the group’s current input and output names and types."
        };
        parent.AddChild(refresh);
        refresh.Pressed += () => RefreshLinkedGroupPorts(host, instance);
        var outputs = CompositeLinkedGroup.InstancePorts(instance, true);
        if (outputs.Length > 1)
        {
            parent.AddChild(new Label { Text = "Preview output" });
            var picker = new OptionButton { FitToLongestItem = false };
            parent.AddChild(picker);
            string current = instance.settings.GetValueOrDefault(CompositeLinkedGroup.PreviewPort, "").AsString();
            foreach (var port in outputs)
            {
                int slot = picker.ItemCount;
                picker.AddItem(port.Name);
                if (port.Id == current) picker.Select(slot);
            }
            if (picker.Selected < 0) picker.Select(0);
            picker.ItemSelected += index =>
            {
                if (CurrentGroupNode(host.id, instance.id) != instance) return;
                var before = Snapshot();
                instance.settings[CompositeLinkedGroup.PreviewPort] = outputs[index].Id;
                _commit("Choose group preview output", before);
            };
        }

        var raw = instance.settings.GetValueOrDefault(CompositeInstanceParameters.ValuesKey, default(Variant));
        using var values = raw.VariantType == Variant.Type.Dictionary ? raw.AsGodotDictionary() : new Settings();
        if (values.Count > 0 || instance.parameter_tracks.Keys.Any(IsInstanceTrack))
        {
            var restore = new Button { Text = "Revert all overrides" };
            parent.AddChild(restore);
            restore.Pressed += () => SetLinkedGroupOverride(host, instance, "", default);
        }
        if (definition == null) return;
        AddLinkedGroupLayerBindings(parent, host, instance, definition);
        foreach (var source in definition.nodes.OfType<CompositeGraphNode>())
        {
            using var exposed = CompositeInstanceParameters.Controls(source);
            if (exposed.Count == 0) continue;
            parent.AddChild(new Label { Text = source.kind });
            foreach (var descriptor in exposed)
            {
                if (!CompositeInstanceParameters.ReadControl(descriptor.Value, out var control)) continue;
                string property = descriptor.Key.AsString();
                string key = CompositeLinkedGroup.ParameterKey(source, property);
                string track = CompositeInstanceParameters.TrackPrefix + key;
                var inherited = source.settings.GetValueOrDefault(property, control.Default);
                if (source.parameter_tracks.ContainsKey(property))
                    inherited = source.Sample(property, preview_time, inherited, control.Default.VariantType == Variant.Type.Int);
                bool overridden = values.TryGetValue(key, out var value) &&
                    CompositeInstanceParameters.TryValue(control, value, out value);
                if (!overridden) value = inherited;
                bool animated = instance.parameter_tracks.ContainsKey(track);
                if (animated) value = instance.Sample(track, preview_time, value, control.Default.VariantType == Variant.Type.Int);
                var row = new HBoxContainer();
                parent.AddChild(row);
                var field = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
                row.AddChild(field);
                if (control.Default.VariantType == Variant.Type.Color)
                {
                    Color original = value.AsColor();
                    var color = controls.color(field, control.Caption, original);
                    color.PopupClosed += () =>
                    {
                        if (color.Color != original) SetLinkedGroupOverride(host, instance, key, color.Color);
                    };
                }
                else
                {
                    var number = controls.number(field, control.Caption, value.AsDouble(), control.Min, control.Max, control.Step);
                    CompositeInspectorControls.ConnectNumber(number, changed => SetLinkedGroupOverride(host, instance, key,
                        control.Default.VariantType == Variant.Type.Int ? Variant.From((long)Math.Round(changed)) : Variant.From(changed)));
                }
                var keyframe = new Button { Text = animated ? "◆" : "◇", TooltipText = "Set an override keyframe at the playhead" };
                row.AddChild(keyframe);
                keyframe.Pressed += () =>
                {
                    if (CurrentGroupNode(host.id, instance.id) != instance) return;
                    var before = Snapshot();
                    instance.SetKey(track, preview_time, value);
                    CommitGraphChange("Set group override keyframe", before);
                };
                var reset = new Button { Text = "Reset", Disabled = !overridden && !animated,
                    TooltipText = "Clear the override and its keys to follow the group source." };
                row.AddChild(reset);
                reset.Pressed += () => SetLinkedGroupOverride(host, instance, key, default);
            }
        }
    }

    private void AddLinkedGroupLayerBindings(Control parent, CompositeGraph host, CompositeGraphNode instance,
        CompositeGraph definition)
    {
        string[] ids = GroupLayerIds(definition, includePreview: false);
        if (ids.Length == 0) return;
        parent.AddChild(new Label { Text = "Source layers" });
        var raw = instance.settings.GetValueOrDefault(CompositeLinkedGroup.LayerBindings, default(Variant));
        using var bindings = raw.VariantType == Variant.Type.Dictionary ? raw.AsGodotDictionary() : new Settings();
        using var layers = document.Get("layers").AsGodotArray();
        foreach (string id in ids)
        {
            string name = definition.group_layer_names.TryGetValue(id, out string? stored) ? stored : "Source layer";
            parent.AddChild(new Label { Text = name, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis });
            var picker = new OptionButton { FitToLongestItem = false };
            parent.AddChild(picker);
            picker.AddItem(Layer(id) == null ? "Saved layer missing" : "Use saved layer");
            picker.SetItemMetadata(0, "");
            string selected = bindings.GetValueOrDefault(id, "").AsString();
            int index = 0;
            foreach (var entry in layers)
            {
                if (entry.As<Resource>() is not { } layer) continue;
                int slot = picker.ItemCount;
                picker.AddItem(Text(layer, "name"));
                string layerId = Text(layer, "id");
                picker.SetItemMetadata(slot, layerId);
                if (layerId == selected) index = slot;
            }
            if (selected.Length > 0 && index == 0)
            {
                index = picker.ItemCount;
                picker.AddItem("Assigned layer missing");
                picker.SetItemDisabled(index, true);
            }
            picker.Select(index);
            picker.ItemSelected += picked =>
            {
                string layer = picker.GetItemMetadata((int)picked).AsString();
                SetLinkedGroupOverride(host, instance, id, layer.Length > 0 ? Variant.From(layer) : default,
                    CompositeLinkedGroup.LayerBindings);
            };
        }
    }

    private CompositeGraphNode? CurrentGroupNode(string graph, string id) =>
        (_graph_by_id(graph) as CompositeGraph)?.node(id) is CompositeGraphNode
            { kind: CompositeLinkedGroup.Kind } node ? node : null;

    internal void ChooseLinkedGroup(CompositeGraph host, CompositeGraphNode node)
    {
        var owner = document;
        string graphId = host.id, nodeId = node.id;
        PickLinkedGroup((path, definition) =>
        {
            if (owner != document || _graph_by_id(graphId) is not CompositeGraph current ||
                CurrentGroupNode(graphId, nodeId) is not { } target ||
                target.settings.GetValueOrDefault(CompositeLinkedGroup.Path, "").AsString() == path) return;
            var before = Snapshot();
            if (!TryCaptureGroupPorts(current, target, definition))
            {
                before.Dispose();
                return;
            }
            target.settings.Remove(CompositeLinkedGroup.Embedded);
            target.settings.Remove(CompositeInstanceParameters.ValuesKey);
            RemoveInstanceTracks(target);
            target.settings.Remove(CompositeLinkedGroup.LayerBindings);
            target.settings[CompositeLinkedGroup.Path] = path;
            _commit("Link node group", before);
        });
    }

    internal void InsertLinkedGroup()
    {
        var owner = document;
        string graphId = Text(document, "active_graph_id");
        PickLinkedGroup((path, definition) =>
        {
            if (owner != document) return;
            var before = Snapshot();
            var graph = _graph_by_id(graphId) as CompositeGraph ?? (CompositeGraph)_graphs.create_graph(document, "");
            document.Set("active_graph_id", graph.id);
            var node = new CompositeGraphNode
            {
                kind = CompositeLinkedGroup.Kind,
                position = (graph_edit.ScrollOffset + graph_edit.Size / 2) / graph_edit.Zoom,
                settings = new Settings { [CompositeLinkedGroup.Path] = path }
            };
            CompositeLinkedGroup.CaptureInterface(node, definition);
            graph.nodes.Add(node);
            _graphSelection.Clear();
            _graphSelection.Add(node.id);
            _selectedCommentId = "";
            selected_graph_node_id = node.id;
            _commit("Insert linked node group", before);
            _frame_graph_selection();
        });
    }

    private void PickLinkedGroup(Action<string, CompositeGraph> onPicked)
    {
        var picker = GraphGroupPicker(false, "Choose Linked Node Group");
        picker.FileSelected += path =>
        {
            picker.QueueFree();
            if (evaluator.LoadLinked(path) is not CompositeGraph source)
            {
                status.Text = "Choose a saved compositing node group.";
                return;
            }
            string[] errors = source.compile_errors();
            if (errors.Length > 0)
            {
                status.Text = errors[0];
                return;
            }
            onPicked(path, source);
        };
        picker.PopupCenteredRatio(.7f);
    }

    internal void EditLinkedGroup(CompositeGraph host, CompositeGraphNode node)
    {
        if (CurrentGroupNode(host.id, node.id) != node || ReadGroup(node) is not { } source) return;
        string path = node.settings.GetValueOrDefault(CompositeLinkedGroup.Path, "").AsString();
        OpenGroupDefinition(source, path, host.id, node.id);
    }

    internal void MakeLinkedGroupUnique(CompositeGraph host, CompositeGraphNode node)
    {
        if (CurrentGroupNode(host.id, node.id) != node || ReadGroup(node) is not { } source) return;
        var before = Snapshot();
        if (!TryCaptureGroupPorts(host, node, source))
        {
            before.Dispose();
            return;
        }
        node.settings[CompositeLinkedGroup.Embedded] = GroupDefinitionCopy(source);
        node.settings.Remove(CompositeLinkedGroup.Path);
        _commit("Make linked group unique", before);
    }

    private static CompositeGraph GroupDefinitionCopy(CompositeGraph source)
    {
        string[] ids = source.nodes.OfType<CompositeGraphNode>().Select(node => node.id).ToArray();
        var copy = CompositeWorkspaceGraphEdits.CopySelection(source, ids) ?? new CompositeGraph();
        copy.id = source.id;
        copy.name = source.name;
        foreach (var entry in source.group_layer_names) copy.group_layer_names[entry.Key] = entry.Value;
        return copy;
    }

    private void ApplyUniqueGroupDefinition(CompositeGraph source)
    {
        if (CurrentGroupNode(source.group_owner_graph, source.group_owner_node) is not { } owner ||
            !owner.settings.ContainsKey(CompositeLinkedGroup.Embedded))
        {
            status.Text = "The unique group node no longer exists.";
            return;
        }
        var errors = source.compile_errors();
        if (errors.Length > 0)
        {
            status.Text = errors[0];
            return;
        }
        var before = Snapshot();
        if (_graph_by_id(source.group_owner_graph) is not CompositeGraph host || !TryCaptureGroupPorts(host, owner, source))
        {
            before.Dispose();
            return;
        }
        owner.settings[CompositeLinkedGroup.Embedded] = GroupDefinitionCopy(source);
        _commit("Apply unique group changes", before);
        status.Text = "Updated the unique group node.";
    }

    private void RefreshLinkedGroupPorts(CompositeGraph host, CompositeGraphNode node)
    {
        if (CurrentGroupNode(host.id, node.id) != node || ReadGroup(node) is not { } definition) return;
        var before = Snapshot();
        if (!TryCaptureGroupPorts(host, node, definition))
        {
            before.Dispose();
            return;
        }
        _commit("Refresh group ports", before);
    }

    private bool TryCaptureGroupPorts(Resource host, CompositeGraphNode instance, CompositeGraph definition)
    {
        var inputs = CompositeLinkedGroup.Interface(definition, false);
        var outputs = CompositeLinkedGroup.Interface(definition, true);
        var changes = new System.Collections.Generic.List<(CompositeGraphConnection Wire, bool Output, string Port)>();
        using var connections = host.Get("connections").AsGodotArray();
        foreach (var value in connections)
        {
            if (value.As<Resource>() is not CompositeGraphConnection wire) continue;
            bool output = wire.from_node == instance.id;
            if (!output && wire.to_node != instance.id) continue;
            string oldId = output ? wire.from_port : wire.to_port;
            string type = CompositeGraphNode.PortTypeFor(instance, oldId, output);
            var ports = output ? outputs : inputs;
            var exact = System.Array.Find(ports, port => port.Id == oldId && port.Type == type);
            if (exact.Id != null) continue;
            // Old saved instances wire a single image to the original "image" slot.
            if (oldId == "image" && type == "image" && ports is [{ Type: "image" } single])
            {
                changes.Add((wire, output, single.Id));
                continue;
            }
            status.Text = "Disconnect the group wires whose ports changed, then refresh the ports.";
            return false;
        }
        foreach (var (wire, output, port) in changes)
            if (output) wire.from_port = port;
            else wire.to_port = port;
        CompositeLinkedGroup.CaptureInterface(instance, definition);
        return true;
    }

    internal void SetLinkedGroupOverride(CompositeGraph host, CompositeGraphNode node, string key, Variant value,
        string map = CompositeInstanceParameters.ValuesKey)
    {
        if (CurrentGroupNode(host.id, node.id) != node) return;
        var before = Snapshot();
        if (map == CompositeInstanceParameters.ValuesKey)
        {
            string track = CompositeInstanceParameters.TrackPrefix + key;
            if (key.Length == 0) RemoveInstanceTracks(node);
            else if (value.VariantType == Variant.Type.Nil) node.parameter_tracks.Remove(track);
            else if (node.parameter_tracks.ContainsKey(track))
            {
                node.SetKey(track, preview_time, value);
                CommitGraphChange("Set group override keyframe", before);
                return;
            }
        }
        var raw = node.settings.GetValueOrDefault(map, default(Variant));
        using var old = raw.VariantType == Variant.Type.Dictionary ? raw.AsGodotDictionary() : new Settings();
        using var updated = old.Duplicate(false);
        if (key.Length == 0) updated.Clear();
        else if (value.VariantType == Variant.Type.Nil) updated.Remove(key);
        else updated[key] = value;
        if (updated.Count == 0) node.settings.Remove(map);
        else node.settings[map] = updated;
        _commit(map == CompositeLinkedGroup.LayerBindings ? "Bind group source layer" : "Change group instance controls", before);
    }

    private static bool IsInstanceTrack(Variant key) =>
        key.AsString().StartsWith(CompositeInstanceParameters.TrackPrefix, StringComparison.Ordinal);

    private static void RemoveInstanceTracks(CompositeGraphNode node)
    {
        foreach (Variant key in node.parameter_tracks.Keys.Where(IsInstanceTrack).ToArray())
            node.parameter_tracks.Remove(key);
    }
}
