using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

public partial class CompositingWorkspace
{
    internal void AddFootageStackButton(Control parent, Resource layer)
    {
        var button = new Button { Text = "Processing order…", Disabled = layer.Get("locked").AsBool() };
        parent.AddChild(button);
        button.Pressed += () => OpenFootageStack(layer);
    }

    private void OpenFootageStack(Resource layer)
    {
        var current = document;
        if (_graph_by_id(Text(current, "active_graph_id")) is not CompositeGraph graph ||
            !ReadFootageChain(graph, Text(layer, "id"), out var nodes, out var links))
        {
            status.Text = "Open a footage graph with a single image chain from this layer to Output.";
            return;
        }
        var original = links.Select(edge => (edge.from_node, edge.from_port, edge.to_node)).ToArray();
        var outputPorts = links.ToDictionary(edge => edge.from_node, edge => edge.from_port, StringComparer.Ordinal);
        var enabled = nodes.Where(node => CompositeGraphNode.CanBypassRepair(node.kind) &&
            !node.parameter_tracks.ContainsKey(CompositeGraphNode.RepairEnabled)).ToDictionary(node => node.id,
                node => node.settings.GetValueOrDefault(CompositeGraphNode.RepairEnabled, true).AsBool(), StringComparer.Ordinal);
        var dialog = new ConfirmationDialog { Title = "Footage Processing Order", OkButtonText = "Apply Order" };
        var column = new VBoxContainer { CustomMinimumSize = new Vector2(370, 320) };
        dialog.AddChild(column);
        var list = new ItemList { SizeFlagsVertical = SizeFlags.ExpandFill };
        column.AddChild(list);
        var buttons = new HBoxContainer();
        column.AddChild(buttons);
        var earlier = new Button { Text = "Move earlier" };
        buttons.AddChild(earlier);
        var later = new Button { Text = "Move later" };
        buttons.AddChild(later);
        var toggle = new Button { Text = "Toggle repair" };
        buttons.AddChild(toggle);
        var feedback = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        column.AddChild(feedback);
        void Refresh(int selected)
        {
            list.Clear();
            for (int i = 1; i < nodes.Count - 1; i++)
            {
                var node = nodes[i];
                list.AddItem(enabled.TryGetValue(node.id, out bool active) && !active ? node.kind + " (bypassed)" : node.kind);
            }
            if (selected >= 0 && selected < list.ItemCount) list.Select(selected);
            UpdateButtons(selected);
            if (list.ItemCount == 0) feedback.Text = "Add a processing operation to the footage first.";
        }
        void UpdateButtons(int selected)
        {
            earlier.Disabled = selected <= 0;
            later.Disabled = selected < 0 || selected >= list.ItemCount - 1;
            toggle.Disabled = selected < 0 || selected >= list.ItemCount || !enabled.ContainsKey(nodes[selected + 1].id);
            dialog.GetOkButton().Disabled = list.ItemCount < 2 && enabled.Count == 0;
        }
        void Move(int direction)
        {
            var selection = list.GetSelectedItems();
            if (selection.Length == 0) return;
            int index = selection[0] + 1, next = index + direction;
            if (next < 1 || next >= nodes.Count - 1) return;
            var first = nodes[index];
            var second = nodes[next];
            if (ChangesCoordinates(first.kind) && UsesAuxiliaryInput(second) ||
                ChangesCoordinates(second.kind) && UsesAuxiliaryInput(first))
            {
                feedback.Text = "Rewire this operation in the graph to keep its auxiliary inputs aligned.";
                return;
            }
            (nodes[index], nodes[next]) = (nodes[next], nodes[index]);
            feedback.Text = "";
            Refresh(next - 1);
        }
        bool UsesAuxiliaryInput(CompositeGraphNode node) => graph.connections.OfType<CompositeGraphConnection>()
            .Any(edge => edge.to_node == node.id && edge.to_port != "image");
        static bool ChangesCoordinates(string kind) => CompositeWarpNodes.SupportsMask(kind) ||
            kind is CompositingEvaluator.RetimeNode or CompositingEvaluator.FrameDelayNode;
        earlier.Pressed += () => Move(-1);
        later.Pressed += () => Move(1);
        list.ItemSelected += index => UpdateButtons((int)index);
        toggle.Pressed += () =>
        {
            var selection = list.GetSelectedItems();
            if (selection.Length == 0) return;
            string id = nodes[selection[0] + 1].id;
            if (!enabled.TryGetValue(id, out bool active)) return;
            enabled[id] = !active;
            Refresh(selection[0]);
        };
        dialog.Confirmed += () =>
        {
            if (document == current && Text(current, "active_graph_id") == graph.id &&
                ReadFootageChain(graph, Text(layer, "id"), out _, out var now) && links.SequenceEqual(now) &&
                links.Select(edge => (edge.from_node, edge.from_port, edge.to_node)).SequenceEqual(original))
            {
                bool changed = !nodes.Take(links.Count).Select(node => node.id).SequenceEqual(original.Select(edge => edge.from_node)) ||
                    nodes.Any(node => enabled.TryGetValue(node.id, out bool active) &&
                        active != node.settings.GetValueOrDefault(CompositeGraphNode.RepairEnabled, true).AsBool());
                if (!changed) { dialog.QueueFree(); return; }
                var before = Snapshot();
                for (int i = 0; i < links.Count; i++)
                {
                    links[i].from_node = nodes[i].id;
                    links[i].from_port = outputPorts[nodes[i].id];
                    links[i].to_node = nodes[i + 1].id;
                }
                var errors = graph.validate();
                if (errors.Length == 0)
                {
                    foreach (var node in nodes)
                        if (enabled.TryGetValue(node.id, out bool active) &&
                            active != node.settings.GetValueOrDefault(CompositeGraphNode.RepairEnabled, true).AsBool())
                            node.settings[CompositeGraphNode.RepairEnabled] = active;
                    _commit("Edit footage processing", before);
                }
                else
                {
                    for (int i = 0; i < links.Count; i++)
                        (links[i].from_node, links[i].from_port, links[i].to_node) = original[i];
                    before.Dispose();
                    status.Text = errors[0];
                }
            }
            dialog.QueueFree();
        };
        dialog.Canceled += dialog.QueueFree;
        dialog.CloseRequested += dialog.QueueFree;
        AddChild(dialog);
        Refresh(0);
        dialog.PopupCentered();
    }

    private static bool ReadFootageChain(CompositeGraph graph, string layerId, out List<CompositeGraphNode> nodes,
        out List<CompositeGraphConnection> links)
    {
        nodes = [];
        links = [];
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var edges = graph.connections.OfType<CompositeGraphConnection>().ToLookup(edge => (edge.to_node, edge.to_port));
        string cursor = graph.output_node;
        while (visited.Add(cursor) && graph.node(cursor) is CompositeGraphNode node)
        {
            nodes.Add(node);
            if (node.kind == "Layer Source")
            {
                nodes.Reverse();
                links.Reverse();
                return node.settings.GetValueOrDefault("layer_id", "").AsString() == layerId;
            }
            var matches = edges[(cursor, "image")].ToArray();
            if (matches.Length != 1) return false;
            links.Add(matches[0]);
            cursor = matches[0].from_node;
        }
        return false;
    }
}
