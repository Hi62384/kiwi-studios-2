using Godot;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

public partial class CompositeWorkspaceExporter
{
    private readonly record struct NamedPass(string NodeId, string Kind, string Prefix);

    private static NamedPass[] NamedPasses(Resource graph, string[]? nodes)
    {
        if (nodes == null || nodes.Length is < 2 or > CompositeNamedExr.MaximumPasses ||
            nodes.Distinct(StringComparer.Ordinal).Count() != nodes.Length)
            throw new InvalidOperationException("Select two to eight different graph nodes.");
        using var rules = new CompositeGraph();
        var passes = new NamedPass[nodes.Length];
        for (int i = 0; i < nodes.Length; i++)
        {
            if (rules.node_resource(graph, nodes[i]) is not { } node)
                throw new InvalidOperationException("A selected pass node could not be found.");
            string kind = node.Get("kind").AsString();
            string label = new(kind.Take(22).Select(character => char.IsAsciiLetterOrDigit(character) ? character : '_').ToArray());
            string prefix = "P" + (i + 1).ToString("D2", CultureInfo.InvariantCulture) + "_" + label;
            passes[i] = new NamedPass(nodes[i], kind, prefix);
        }
        return passes;
    }

    private async Task RenderNamedFrames(Resource document, Resource graph, NamedPass[] passes, CompositingEvaluator evaluator,
        string manifestPath, Func<int, string> frameFile, int frames, double rate, double start,
        CompositeImageSequence.BakeSource source, CompositeBakeDependencies.Stamp[] dependencies, CancellationToken cancellation)
    {
        using var manifest = new StreamWriter(manifestPath);
        manifest.WriteLine(JsonSerializer.Serialize(new
        {
            format = "kiwi-named-exr-1",
            frame_count = frames,
            start_seconds = start,
            frames_per_second = rate,
            source_composition = source.Path,
            source_modified = source.Modified,
            source_bytes = source.Length,
            dependencies = dependencies.Select(stamp => new { path = stamp.Path, modified = stamp.Modified, bytes = stamp.Bytes, sha256 = stamp.Sha256 }),
            layers = passes.Select(pass => new
            {
                node_id = pass.NodeId,
                node_kind = pass.Kind,
                name = pass.Prefix,
                channels = CompositeNamedExr.ChannelOrder.Select(component => pass.Prefix + "." + component)
            })
        }));
        string[] prefixes = passes.Select(pass => pass.Prefix).ToArray();
        Vector2I extent = Vector2I.Zero;
        for (int frame = 0; frame < frames; frame++)
        {
            string filename = frameFile(frame);
            double time = start + frame / rate;
            var info = new List<object>(passes.Length);
            CompositeNamedExr? output = null;
            try
            {
                for (int passIndex = 0; passIndex < passes.Length; passIndex++)
                {
                    var pass = passes[passIndex];
                    Report($"Frame {frame + 1} / {frames} · {pass.Kind} ({passIndex + 1} / {passes.Length})");
                    evaluator.clear_cache();
                    using var result = await ReadFrame(evaluator,
                        () => evaluator.evaluate_node_output(document, graph, pass.NodeId, time), frame, cancellation);
                    using var image = result.image!;
                    using var validity = result.validity;
                    if (frame == 0 && passIndex == 0) extent = image.GetSize();
                    if (image.GetSize() != extent)
                        throw new InvalidOperationException($"{pass.Kind} at frame {frame + 1} has a different resolution from the first pass.");
                    if (output == null)
                    {
                        float aspect = result.pixel_aspect_ratio;
                        output = new CompositeNamedExr(filename, extent, float.IsFinite(aspect) && aspect > 0 ? aspect : 1f,
                            prefixes, frame, time);
                    }
                    var pixels = CompositeNamedExr.ReadPixels(image);
                    int targetPass = passIndex;
                    await Task.Run(() => output.WritePass(targetPass, pixels, cancellation), cancellation);
                    info.Add(new
                    {
                        name = pass.Prefix,
                        layout = result.channel_layout.ToString(),
                        color_space = result.color_space.ToString(),
                        alpha_association = result.alpha_association.ToString(),
                        coordinate_domain = result.coordinate_domain.ToString(),
                        depth_units = result.depth_units.ToString(),
                        depth_convention = result.depth_convention.ToString(),
                        camera_reference = result.camera_reference,
                        motion_units = result.motion_units,
                        motion_direction = result.motion_direction,
                        motion_interval_seconds = result.motion_interval,
                        motion_source_interval_seconds = result.motion_source_interval,
                        identities = result.Identities
                    });
                }
            }
            finally { output?.Dispose(); }

            manifest.WriteLine(JsonSerializer.Serialize(new
            {
                frame, time_seconds = time, file = Path.GetFileName(filename),
                width = extent.X, height = extent.Y, layers = info
            }));
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
    }
}

public partial class CompositingWorkspace
{
    public void _choose_named_exr()
    {
        string graphId = Text(document, "active_graph_id");
        if (_graph_by_id(graphId) is not CompositeGraph graph)
        {
            status.Text = "Select a graph before choosing EXR passes.";
            return;
        }
        var nodes = graph.nodes.OfType<CompositeGraphNode>()
            .Where(node => node.kind != CompositeLinkedGroup.Input).ToArray();
        if (nodes.Length < 2)
        {
            status.Text = "Add at least two graph outputs to save a named EXR sequence.";
            return;
        }
        Resource original = document;
        var dialog = new ConfirmationDialog
        {
            Title = "Named EXR Passes", OkButtonText = "Choose destination…", DialogHideOnOk = false
        };
        AddChild(dialog);
        var area = new VBoxContainer { CustomMinimumSize = new Vector2(430, 250) };
        dialog.AddChild(area);
        var list = new ItemList { SelectMode = ItemList.SelectModeEnum.Multi, SizeFlagsVertical = SizeFlags.ExpandFill };
        area.AddChild(list);
        var hint = new Label
        {
            Text = "Select 2–8 graph outputs with matching resolutions. Channels are stored uncompressed.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        area.AddChild(hint);
        foreach (var node in nodes)
        {
            string title = node.kind;
            if (node.id == CompositeGraph.PreviewOutput(graph)) title += " · Graph output";
            list.AddItem(title);
            list.SetItemTooltip(list.ItemCount - 1, node.id);
            if (node.id == selected_graph_node_id) list.Select(list.ItemCount - 1, false);
        }
        dialog.Confirmed += () =>
        {
            int[] selected = list.GetSelectedItems();
            if (selected.Length is < 2 or > CompositeNamedExr.MaximumPasses)
            {
                hint.Text = "Select between two and eight outputs.";
                return;
            }
            if (document != original) { dialog.QueueFree(); return; }
            string[] ids = selected.Select(index => nodes[index].id).ToArray();
            var picker = _files.sequence_dialog(dialog, "exr");
            picker.Title = "Choose Named EXR Sequence Folder";
            picker.DirSelected += folder =>
            {
                picker.QueueFree();
                if (document != original) { dialog.QueueFree(); return; }
                if (media_exporter.StartNamedPasses(document, folder, graphId, ids, path)) dialog.QueueFree();
                else hint.Text = "A media render is already running.";
            };
            picker.PopupCentered(new Vector2I(740, 480));
        };
        dialog.Canceled += dialog.QueueFree;
        dialog.PopupCentered(new Vector2I(530, 380));
    }
}
