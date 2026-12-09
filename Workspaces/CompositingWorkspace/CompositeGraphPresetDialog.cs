using Godot;
using System;
using System.Linq;

public partial class CompositingWorkspace
{
    public void _choose_graph_preset()
    {
        var project = document;
        var dialog = new ConfirmationDialog { Name = "CompositeGraphPresetDialog", Title = "Start from a Graph Preset", OkButtonText = "Create graph" };
        AddChild(dialog);
        var fields = new VBoxContainer { CustomMinimumSize = new Vector2(395, 0) };
        dialog.AddChild(fields);
        var preset = new OptionButton { Name = "GraphPreset" };
        foreach (var entry in CompositeGraphPresets.Library) preset.AddItem(entry.Name);
        preset.Select(0);
        fields.AddChild(preset);
        var sources = new VBoxContainer { Name = "SourceLayers" };
        fields.AddChild(sources);
        var hint = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        fields.AddChild(hint);
        OptionButton[] picks = Array.Empty<OptionButton>();
        void BuildFields()
        {
            foreach (Node child in sources.GetChildren())
            {
                sources.RemoveChild(child);
                child.QueueFree();
            }
            using var items = project.Get("layers").AsGodotArray();
            var layers = items.Select(item => item.As<Resource>()).OfType<Resource>().ToArray();
            var entry = CompositeGraphPresets.Library[preset.Selected];
            picks = entry.Inputs.Select((input, index) =>
            {
                var row = new HBoxContainer();
                sources.AddChild(row);
                row.AddChild(new Label { Text = input.Name, SizeFlagsHorizontal = SizeFlags.ExpandFill });
                var picker = new OptionButton { CustomMinimumSize = new Vector2(150, 0), FitToLongestItem = false };
                row.AddChild(picker);
                foreach (var layer in layers.Where(layer => CompositeGraphPresets.Accepts(input.Source, layer, evaluator)))
                {
                    picker.AddItem(Text(layer, "name"));
                    picker.SetItemMetadata(picker.ItemCount - 1, Text(layer, "id"));
                }
                if (picker.ItemCount == 0)
                {
                    picker.AddItem("No compatible layer");
                    picker.SetItemMetadata(0, "");
                    picker.Disabled = true;
                }
                picker.Select(Math.Min(index, picker.ItemCount - 1));
                if (index == 0)
                    for (int item = 0; item < picker.ItemCount; item++)
                        if (selected_id.Length > 0 && picker.GetItemMetadata(item).AsString() == selected_id) picker.Select(item);
                return picker;
            }).ToArray();
            bool missing = picks.Any(picker => picker.Disabled);
            dialog.GetOkButton().Disabled = missing;
            hint.Text = !missing ? "" : entry.Kind == CompositeGraphPresets.Kind.ReferencePlaneOcclusion
                ? "Link a CGI scene and a footage layer with a solved camera and a metric reference plane."
                : "Add the required source layers in Layers first.";
        }
        BuildFields();
        preset.ItemSelected += _ => BuildFields();
        dialog.Canceled += dialog.QueueFree;
        dialog.Confirmed += () =>
        {
            var entry = CompositeGraphPresets.Library[preset.Selected];
            string[] layers = picks.Select(picker => picker.GetItemMetadata(picker.Selected).AsString()).ToArray();
            if (project == document && layers.Length == entry.Inputs.Length &&
                layers.Select((id, index) => Layer(id) is { } layer &&
                    CompositeGraphPresets.Accepts(entry.Inputs[index].Source, layer, evaluator)).All(valid => valid))
            {
                var before = Snapshot();
                var graph = CompositeGraphPresets.Build(entry, layers);
                var graphs = project.Get("graphs").AsGodotArray();
                graphs.Add(graph);
                project.Set("graphs", graphs);
                project.Set("active_graph_id", graph.id);
                selected_graph_node_id = graph.output_node;
                mode = 1;
                _commit("Create " + entry.Name + " graph", before);
                _set_mode(1);
            }
            dialog.QueueFree();
        };
        dialog.PopupCentered();
    }
}
