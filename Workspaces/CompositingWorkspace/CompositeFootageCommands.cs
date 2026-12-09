using Godot;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

public partial class CompositingWorkspace
{
    internal void AddRestorationMenu(Control parent, Resource layer)
    {
        var menu = new MenuButton
        {
            Text = "Restore footage ▾",
            Disabled = layer.Get("locked").AsBool(),
            TooltipText = "Add a repair to the footage processing graph."
        };
        parent.AddChild(menu);
        var operations = new (string Label, string Kind)[]
        {
            ("Spatial noise reduction", "Spatial Denoise"), ("Motion-aligned noise reduction", "Temporal Denoise"),
            ("Compression cleanup", "Deblock"), ("Smooth gradient banding", "Deblock"),
            ("Exposure flicker", "Deflicker"), ("Stuck or dead pixels", "Stuck Pixels"),
            ("Repair a damaged frame", "Frame Repair"), ("Sharpen detail", "Sharpen"), ("Color and exposure", "Color Grade")
        };
        var popup = menu.GetPopup();
        for (int index = 0; index < operations.Length; index++) popup.AddItem(operations[index].Label, index);
        popup.IdPressed += choice =>
        {
            if (choice < 0 || choice >= operations.Length) return;
            int index = (int)choice;
            using Settings? defaults = index switch
            {
                1 => new Settings { ["align_mode"] = 2, ["radius"] = 1, ["edge_protection"] = .7, ["min_agreement"] = .55 },
                2 => new Settings { ["strength"] = .65, ["dering"] = .25, ["chroma"] = .15 },
                3 => new Settings { ["strength"] = 0, ["deband"] = .65 },
                _ => null
            };
            AddFootageNode(layer, operations[index].Kind, defaults);
        };
    }

    internal void AddFootageNode(Resource layer, string kind, Settings? configured = null)
    {
        if (layer.Get("locked").AsBool() || Layer(Text(layer, "id")) != layer) return;
        var before = Snapshot();
        if (_graphs.create_graph(document, Text(layer, "id")) is not CompositeGraph graph ||
            graph.node(graph.output_node) is not CompositeGraphNode output)
        {
            before.Dispose();
            return;
        }
        var source = graph.connections.OfType<CompositeGraphConnection>()
            .FirstOrDefault(edge => edge.to_node == output.id && edge.to_port == "image");
        if (source == null)
        {
            before.Dispose();
            status.Text = "Connect the current graph to its Output before adding another operation.";
            return;
        }
        var node = new CompositeGraphNode
        {
            kind = kind, position = output.position,
            settings = configured?.Duplicate(false) ?? (kind switch
            {
                "Clean Plate" => new Settings
                {
                    ["layer_id"] = Text(layer, "id"), ["source_time"] = evaluator.source_time_for_layer(layer, preview_time)
                },
                "Frame Repair" => new Settings { ["repair_start"] = preview_time, ["repair_end"] = preview_time, ["mode"] = 1 },
                _ => new Settings()
            })
        };
        output.position += new Vector2(290, 0);
        graph.nodes.Add(node);
        source.to_node = node.id;
        graph.connections.Add(new CompositeGraphConnection
        {
            from_node = node.id, from_port = kind is "Chroma Key" or "Color Grade" ? "output" : "image", to_node = output.id, to_port = "image"
        });
        if (kind is "Clean Plate" or "Patch Repair")
        {
            var mask = (CompositeLayer)_documents.add_layer_resource(document, (int)CompositeLayer.Kind.Mask, Text(layer, "name") + " Repair Matte");
            mask.settings[CompositeRoto.Property] = new Godot.Collections.Array { CompositeRoto.NewShape("Repair area") };
            if (layer.Get("kind").AsInt32() == (int)CompositeLayer.Kind.Video)
                mask.settings[CompositeRotoTiming.Property] = Text(layer, "id");
            var path = new CompositeGraphNode
            {
                kind = "Roto Matte", position = node.position + new Vector2(-255, 178), settings = new Settings { ["layer_id"] = mask.id }
            };
            if (graph.node(source.from_node) is CompositeGraphNode { kind: "Layer Source" } original &&
                original.settings.GetValueOrDefault("layer_id", "").AsString() == Text(layer, "id"))
                path.settings[CompositingEvaluator.RawRotoPort] = true;
            graph.nodes.Add(path);
            graph.connections.Add(new CompositeGraphConnection { from_node = path.id, from_port = "mask", to_node = node.id, to_port = "mask" });
        }
        selected_graph_node_id = node.id;
        _commit("Add " + kind, before);
        _set_mode(1);
    }

    internal void ChooseObjectRemoval(Resource layer)
    {
        var context = document;
        if (Layer(Text(layer, "id")) != layer || layer.Get("locked").AsBool()) return;
        var dialog = new ConfirmationDialog { Title = "Object removal", OkButtonText = "Create repair" };
        AddChild(dialog);
        var form = new VBoxContainer { CustomMinimumSize = new Vector2(370, 0) };
        dialog.AddChild(form);
        var method = new OptionButton();
        foreach (string label in new[] { "Reconstruct from nearby pixels", "Clone from the same frame",
            "Replace from a clean reference frame", "Reconstruct from several video frames", "Local ONNX inpainting" }) method.AddItem(label);
        form.AddChild(method);
        var help = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        form.AddChild(help);
        void Explain() => help.Text = method.Selected switch
        {
            1 => "Set the clone offset to sample a clean part of the same frame.",
            2 => "Set a reference time where the area is clear.",
            3 => "Choose a source range where the background appears in several frames.",
            4 => "Select a compatible model already installed on this computer.",
            _ => "Best for small gaps with a visible border. For large objects, use a clean reference."
        };
        method.ItemSelected += _ => Explain();
        Explain();
        dialog.Confirmed += () =>
        {
            if (document == context && Layer(Text(layer, "id")) == layer)
            {
                bool temporal = method.Selected is 2 or 3;
                double at = evaluator.source_time_for_layer(layer, preview_time);
                using var media = ActorVideo.info(Text(layer, "source_path"));
                double duration = media.GetValueOrDefault("duration", at + .5).AsDouble();
                using var settings = temporal
                    ? new Settings
                    {
                        ["layer_id"] = Text(layer, "id"),
                        ["source_time"] = System.Math.Max(0, at - (method.Selected == 3 ? .5 : 0)),
                        ["reference_end"] = System.Math.Min(duration - .0001, at + .5),
                        ["reference_count"] = method.Selected == 3 ? 3 : 1
                    }
                    : new Settings { ["mode"] = method.Selected == 4 ? 2 : method.Selected == 1 ? 1 : 0 };
                AddFootageNode(layer, temporal ? "Clean Plate" : "Patch Repair", settings);
            }
            dialog.QueueFree();
        };
        dialog.Canceled += dialog.QueueFree;
        dialog.CloseRequested += dialog.QueueFree;
        dialog.PopupCentered(new Vector2I(390, 152));
    }

    internal void AddRepairMaskEdit(Control parent, Resource graph, Resource repair)
    {
        if (graph is not CompositeGraph model) return;
        string id = Text(repair, "id");
        var link = model.connections.OfType<CompositeGraphConnection>()
            .FirstOrDefault(edge => edge.to_node == id && edge.to_port == "mask");
        if (link == null || model.node(link.from_node) is not CompositeGraphNode { kind: "Roto Matte" } matte ||
            matte.settings.GetValueOrDefault(CompositingEvaluator.RotoMatteSource, 0).AsInt32() != 0 ||
            Layer(matte.settings.GetValueOrDefault("layer_id", "").AsString()) is not { } layer) return;
        var edit = new Button { Text = "Edit the removal matte…", Disabled = layer.Get("locked").AsBool() };
        parent.AddChild(edit);
        edit.Pressed += () =>
        {
            if (Layer(Text(layer, "id")) != layer || layer.Get("locked").AsBool()) return;
            using var options = layer.Get("settings").AsGodotDictionary();
            if (options.GetValueOrDefault(CompositePaintedMatte.Enabled, false).AsBool()) OpenPaintedMatte(layer);
            else CompositeRotoEditor.Open(this, document, layer);
        };
    }
}
