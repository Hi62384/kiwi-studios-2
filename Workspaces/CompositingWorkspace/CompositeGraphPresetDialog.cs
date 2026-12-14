using Godot;
using System;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

public partial class CompositingWorkspace
{
    public void _choose_graph_preset() => ChooseGraphPreset();
    internal void ChooseCalibratedCgiShot(string plateId) =>
        ChooseGraphPreset(CompositeGraphPresets.Kind.CalibratedShot, plateId);

    private void ChooseGraphPreset(CompositeGraphPresets.Kind? initial = null, string preferredPlate = "")
    {
        var project = document;
        var dialog = new ConfirmationDialog { Name = "CompositeGraphPresetDialog", Title = "Start from a Graph Preset", OkButtonText = "Create graph" };
        AddChild(dialog);
        var fields = new VBoxContainer { CustomMinimumSize = new Vector2(395, 0) };
        dialog.AddChild(fields);
        var preset = new OptionButton { Name = "GraphPreset" };
        foreach (var entry in CompositeGraphPresets.Library) preset.AddItem(entry.Name);
        preset.Select(initial.HasValue ? Math.Max(0, Array.FindIndex(CompositeGraphPresets.Library, item => item.Kind == initial.Value)) : 0);
        fields.AddChild(preset);
        var sources = new VBoxContainer { Name = "SourceLayers" };
        fields.AddChild(sources);
        var depthPanel = new VBoxContainer();
        fields.AddChild(depthPanel);
        var chooseDepth = new Button { Name = "MeasuredDepthFiles", Text = "Choose measured depth frame(s)…" };
        depthPanel.AddChild(chooseDepth);
        var depthInfo = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        depthPanel.AddChild(depthInfo);
        Settings? measured = null;
        dialog.TreeExiting += () => { measured?.Dispose(); measured = null; };
        var hint = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        fields.AddChild(hint);
        OptionButton[] picks = Array.Empty<OptionButton>();
        bool DepthMatches(CompositeGraphPresets.Preset entry, string plateId)
        {
            if (!CompositeGraphPresets.UsesMeasuredDepth(entry.Kind)) return true;
            if (measured == null || Layer(plateId) is not { } plate) return false;
            using var wrapper = new Settings { [CompositeDepthSequence.Property] = measured };
            return CompositeDepthSequence.Read(wrapper) is { } manifest &&
                CompositeFootageRelink.SameSource(manifest.Footage, Text(plate, "source_path"));
        }
        void RefreshAvailability()
        {
            var entry = CompositeGraphPresets.Library[preset.Selected];
            bool missing = picks.Any(picker => picker.Disabled);
            bool needsDepth = CompositeGraphPresets.UsesMeasuredDepth(entry.Kind);
            depthPanel.Visible = needsDepth;
            bool validDepth = !needsDepth || !missing && picks.Length > 1 &&
                DepthMatches(entry, picks[1].GetItemMetadata(picks[1].Selected).AsString());
            dialog.GetOkButton().Disabled = missing || !validDepth;
            if (needsDepth)
            {
                using var wrapper = new Settings();
                if (measured != null) wrapper[CompositeDepthSequence.Property] = measured;
                var manifest = CompositeDepthSequence.Read(wrapper);
                depthInfo.Text = manifest == null ? "Select one or more aligned metric Kiwi depth resources." :
                    $"{manifest.Times.Length} measured frame(s) · {manifest.Footage.GetFile()}" +
                    (validDepth ? "" : " · choose depth for the selected footage.");
            }
            hint.Text = CompositeGraphPresets.IsCalibrated(entry.Kind)
                ? missing ? "Add a live scene, the same footage with a metric camera solve, and a foreground matte if selected."
                    : "Align the scene clip to the footage and check Shot Setup. Shutter, defocus and light spill start disabled; match the filmed exposure. The foreground matte must be in original plate coordinates." +
                        (needsDepth ? " Measured depth is rectified and combined with scene proxies. Unmeasured frames use available proxy depth; review the unknown-depth policy." : "")
                : !missing ? "" : entry.Kind == CompositeGraphPresets.Kind.ReferencePlaneOcclusion
                ? "Link a CGI scene and a footage layer with a solved camera and a metric reference plane."
                : "Add the required source layers in Layers first.";
        }
        chooseDepth.Pressed += () =>
        {
            var picker = new FileDialog { Title = "Select aligned metric depth resources",
                FileMode = FileDialog.FileModeEnum.OpenFiles, Access = FileDialog.AccessEnum.Filesystem,
                Filters = new[] { "*.res, *.tres ; Kiwi depth resources" } };
            AddChild(picker);
            picker.FilesSelected += files =>
            {
                picker.QueueFree();
                if (!GodotObject.IsInstanceValid(dialog) || dialog.IsQueuedForDeletion() || project != document) return;
                var manifest = CompositeDepthSequence.Build(files, out string error);
                if (manifest == null) { depthInfo.Text = error; return; }
                measured?.Dispose();
                measured = manifest;
                RefreshAvailability();
            };
            picker.Canceled += picker.QueueFree;
            picker.CloseRequested += picker.QueueFree;
            picker.PopupCenteredRatio(.75f);
        };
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
                string preferred = index == 1 && input.Source == CompositeGraphPresets.Source.CalibratedFootage
                    ? preferredPlate : index == 0 ? selected_id : "";
                if (preferred.Length > 0)
                    for (int item = 0; item < picker.ItemCount; item++)
                        if (picker.GetItemMetadata(item).AsString() == preferred) picker.Select(item);
                return picker;
            }).ToArray();
            foreach (var picker in picks) picker.ItemSelected += _ => RefreshAvailability();
            RefreshAvailability();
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
                    CompositeGraphPresets.Accepts(entry.Inputs[index].Source, layer, evaluator)).All(valid => valid) &&
                (!CompositeGraphPresets.UsesMeasuredDepth(entry.Kind) || DepthMatches(entry, layers[1])))
            {
                var before = Snapshot();
                var graph = CompositeGraphPresets.Build(entry, layers, measured);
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
