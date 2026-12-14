using Godot;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

public partial class CompositeGraphView : RefCounted
{
    public string[] inputs(string kind) => CompositeRgbNodes.Handles(kind) ? CompositeRgbNodes.Inputs(kind) :
        CompositeAlphaNodes.Handles(kind) ? [CompositeAlphaNodes.Input(kind)] : ImageInputs(kind).Concat(CompositeValueNodes.InputNames(kind)).ToArray();

    private static string[] ImageInputs(string kind) => CompositeWarpNodes.SupportsMask(kind) ? CompositeWarpNodes.Inputs(kind) : CompositeSurfaceNodes.Contains(kind) ? CompositeSurfaceNodes.Inputs(kind) : CompositeMatteNodes.Contains(kind) ? CompositeMatteNodes.Inputs(kind) : CompositeDepthNodes.Contains(kind) ? CompositeDepthNodes.Inputs(kind) : CompositeChannelNodes.Contains(kind) ? CompositeChannelNodes.Inputs(kind) : kind switch
    {
        CompositeLinkedGroup.Kind or CompositeLinkedGroup.Output => ["image"],
        "Over" or "Merge" => new[] { "foreground", "background" },
        "Light Wrap" => ["foreground", "background", "edge_mask"],
        "Color Match" => new[] { "image", "reference" },
        "Color Grade" or "Temporal Denoise" or "Spatial Denoise" => new[] { "image", "mask" },
        CompositingEvaluator.RetimeNode or CompositingEvaluator.FrameDelayNode => ["image", "mask"],
        "Color LUT" or "Alpha Extract" or "Glow" or "Grain" or "Vignette" or "Chromatic Aberration" or "Frame Blend" or "Temporal Smooth" or "Echo Trails" or "Frame Difference" or "Rolling Shutter" or "Lens Correction" or "Output" or "Luma Key" => new[] { "image" },
        "Motion Blur" => new[] { "image", "motion" },
        "Chroma Key" => new[] { "image", "exclude", "core" },
        "Deflicker" => ["image", "mask", "reference_mask", "protect"],
        "Deblock" or "Sharpen" or "Stuck Pixels" => new[] { "image" },
        "Frame Repair" => new[] { "image", "replacement" },
        "Scene Shadows" => new[] { "occluder_depth" },
        "Scene Reflections" => new[] { "mask", "occluder_depth" },
        "Mask" or "Blur" => new[] { "image", "mask" },
        "Patch Repair" => ["image", "mask", "protect"],
        "Depth Compare" => ["image", "depth", "foreground_depth", "occlusion_mask", "confidence_mask", "depth_bypass_mask"],
        "Depth of Field" => new[] { "image", "depth" },
        "Depth Range Matte" => new[] { "depth" },
        "Normal Matte" => new[] { "normals" },
        "Temporal Matte" => new[] { "mask", "guide" },
        "Object Matte" => new[] { "ids" },
        "Clean Plate" => ["image", "mask", "reference", "protect", "depth", "reference_depth"],
        _ => System.Array.Empty<string>()
    };
    public string[] outputs(string kind) => CompositeValueNodes.Type(kind).Length > 0 ? ["value"] :
        CompositeRgbNodes.Handles(kind) ? [CompositeRgbNodes.Output(kind)] :
        CompositeAlphaNodes.Handles(kind) ? [CompositeAlphaNodes.Output(kind)] : CompositeWarpNodes.SupportsMask(kind) ? CompositeWarpNodes.Outputs(kind) : CompositeSurfaceNodes.Contains(kind) ? ["image"] : CompositeMatteNodes.Contains(kind) ? ["mask"] : CompositeDepthNodes.Contains(kind) ? [CompositeDepthNodes.Output(kind)] : CompositePatternNodes.Contains(kind) ? ["image"] : CompositeChannelNodes.Contains(kind) ? [CompositeChannelNodes.Output(kind)] : kind switch
    {
        CompositeLinkedGroup.Input or CompositeLinkedGroup.Kind or "Image Source" or CompositeImageSequence.Kind or "Layer Source" or "Solid Color" or "Over" or "Merge" or "Blur" or "Glow" or "Grain" or "Vignette" or "Chromatic Aberration" or "Light Wrap" or "Motion Blur" or "Temporal Denoise" or "Frame Blend" or "Temporal Smooth" or "Echo Trails" or "Frame Difference" or "Rolling Shutter" or "Lens Correction" or "Scene Shadows" or "Scene Reflections" or "Scene Specular" or "Scene Emission" or "Scene Volumetrics" => new[] { "image" },
        "Mask" or CompositingEvaluator.RetimeNode or CompositingEvaluator.FrameDelayNode => ["image", "mask"],
        "Chroma Key" or "Luma Key" => ["output", "mask"],
        "Color Grade" or "Color LUT" => new[] { "output" },
        "Alpha Extract" or "Roto Matte" or "Normal Matte" or "Object Matte" or "Temporal Matte" or "Depth Range Matte" => new[] { "mask" },
        "Scene Object IDs" => new[] { "ids" },
        "Scene Material IDs" => new[] { "material_ids" },
        "Scene Motion" => new[] { "motion" },
        "Scene Normals" => new[] { "normals" },
        "Clean Plate" => ["image", "plate", "missing"],
        "Frame Repair" => ["image", "uncertainty"],
        "Depth Compare" => ["image", "mask"],
        "Depth of Field" or "Patch Repair" or "Color Match" or "Deflicker" or "Deblock" or "Spatial Denoise" or "Sharpen" or "Stuck Pixels" => new[] { "image" },
        "Depth Map" or "Reference Plane Depth" or "Scene Depth" or "Occlusion Proxy Depth" => new[] { "depth" },
        CompositeValueNodes.SelectImage => ["image"],
        _ => System.Array.Empty<string>()
    };
    public int port_type(string port) => CompositeChannelNodes.ScalarPort(port) ? 7 : port switch { "mask" or "shadow_mask" or "matte_b" or "edge_mask" or "occlusion_mask" or "confidence_mask" or "depth_bypass_mask" or "exclude" or "core" or "reference_mask" or "protect" or "uncertainty" => 1, "depth" or "foreground_depth" or "reference_depth" or "occluder_depth" => 2, "normals" => 3, "motion" => 4, "ids" => 5, "material_ids" => 6, _ => 0 };
    private static Color PortColor(int type) => type switch
    {
        1 => new Color("#efca79"), 2 => new Color("#7faeec"), 3 => new Color("#c8a0f3"), 4 => new Color("#e59bb4"),
        5 => new Color("#f5a77a"), 6 => new Color("#ffbcda"), 7 => new Color("#e5bc88"),
        8 => new Color("#91c9f9"), 9 => new Color("#c7d68a"), 10 => new Color("#d5a2ef"),
        11 => new Color("#fabf74"), 12 => new Color("#e091a7"), 13 => new Color("#e4aa8d"),
        14 => new Color("#7caafb"), 15 => new Color("#b6accb"), 16 => new Color("#50c9ac"),
        17 => new Color("#3dcc78"), _ => new Color("#74d9c4")
    };
    private static string Text(Resource value, string property) => value.Get(property).AsString();

    internal CompositeLinkedGroup.Port[] Ports(Resource model, bool output)
    {
        string kind = Text(model, "kind");
        if (model is CompositeGraphNode node)
        {
            if (kind == CompositeImageSequence.Kind && output && CompositeGraphNode.PortTypeFor(node, "image", true) == "depth")
                return [new CompositeLinkedGroup.Port("image", "Depth", "depth")];
            if (kind == CompositeImageSequence.Kind && output && CompositeGraphNode.PortTypeFor(node, "image", true) == "motion")
                return [new CompositeLinkedGroup.Port("image", "Motion vectors", "motion")];
            if (kind == CompositeLinkedGroup.Kind) return CompositeLinkedGroup.InstancePorts(node, output);
            if (kind is CompositeLinkedGroup.Input or CompositeLinkedGroup.Output)
                return output == (kind == CompositeLinkedGroup.Input)
                    ? [new CompositeLinkedGroup.Port("image", CompositeLinkedGroup.BoundaryName(node),
                        CompositeLinkedGroup.BoundaryType(node))] : [];
        }
        return (output ? outputs(kind) : inputs(kind))
            .Select(key => new CompositeLinkedGroup.Port(key, (kind, key, output) switch
            {
                ("Clean Plate", "missing", true) => "Uncovered area",
                ("Depth Compare", "mask", true) => "Visibility mask",
                _ => key
            },
                CompositeGraphNode.PortTypeFor(model, key, output))).ToArray();
    }

    public void refresh(GraphEdit view, Resource? graph, string selected) => Refresh(view, graph, selected, null);

    internal void Refresh(GraphEdit view, Resource? graph, string selected, IReadOnlyCollection<string>? selection, string selectedFrame = "")
    {
        if (!view.IsInsideTree() || !view.IsNodeReady()) return;
        view.ClearConnections();
        foreach (Node child in view.GetChildren())
        {
            if (child is GraphFrame retiring)
            {
                // Godot defers frame ordering within GraphEdit. Keep the old frame
                // parented until those pending moves finish during this frame.
                retiring.Hide();
                retiring.QueueFree();
            }
            else if (child is GraphNode)
            {
                view.RemoveChild(child);
                child.QueueFree();
            }
        }
        if (graph == null) return;
        var frames = new List<(CompositeGraphComment Data, GraphFrame Visual)>();
        if (graph is CompositeGraph native)
        {
            foreach (var frame in native.comments)
            {
                var visual = new GraphFrame
                {
                    Name = "CompositeComment_" + frame.id, Title = frame.title, PositionOffset = frame.position,
                    AutoshrinkEnabled = frame.members.Length > 0, AutoshrinkMargin = 28, Size = new Vector2(290, 110),
                    TintColorEnabled = true, TintColor = frame.tint, Selected = frame.id == selectedFrame
                };
                visual.SetMeta("composite_frame", frame.id);
                view.AddChild(visual);
                frames.Add((frame, visual));
            }
        }
        var visualById = new Dictionary<string, GraphNode>(); int index = 0;
        foreach (Variant value in graph.Get("nodes").AsGodotArray())
        {
            var model = value.As<Resource>(); if (model == null) continue;
            string id = Text(model, "id"), kind = Text(model, "kind");
            string title = kind;
            if (model is CompositeGraphNode control &&
                CompositeCgiShot.ShutterLabel(control.settings.GetValueOrDefault(CompositeCgiShot.ShutterControl, "").AsString()) is { Length: > 0 } shutterLabel)
                title = shutterLabel;
            if (model is CompositeGraphNode { kind: CompositeLinkedGroup.Kind } instance)
            {
                string path = instance.settings.GetValueOrDefault(CompositeLinkedGroup.Path, "").AsString();
                var stored = instance.settings.GetValueOrDefault(CompositeLinkedGroup.Embedded, default(Variant));
                if (path.Length > 0) title = System.IO.Path.GetFileNameWithoutExtension(path);
                else if (stored.VariantType == Variant.Type.Object && stored.AsGodotObject() is CompositeGraph unique)
                    title = unique.name + " · Unique";
            }
            var visual = new GraphNode { Name = "CompositeNode" + index++, Title = title, PositionOffset = model.Get("position").AsVector2() };
            visual.SetMeta("composite_id", id); view.AddChild(visual); visualById[id] = visual;
            var ins = Ports(model, false);
            var outs = Ports(model, true);
            using var inputIndices = new Settings();
            using var outputIndices = new Settings();
            int rows = System.Math.Max(1, System.Math.Max(ins.Length, outs.Length));
            for (int rowIndex = 0; rowIndex < rows; rowIndex++)
            {
                bool hasInput = rowIndex < ins.Length, hasOutput = rowIndex < outs.Length;
                var row = new HBoxContainer(); visual.AddChild(row);
                var left = new Label { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
                var right = new Label { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, HorizontalAlignment = HorizontalAlignment.Right };
                if (hasInput)
                {
                    var input = ins[rowIndex];
                    left.Text = input.Name;
                    inputIndices[input.Id] = rowIndex;
                    if (kind == "Depth Compare")
                    {
                        (left.Text, left.TooltipText) = input.Id switch
                        {
                            "image" => ("Foreground image", "The image whose visibility is adjusted."),
                            "depth" => ("Scene depth", "Plate or proxy depth in view-space meters."),
                            "foreground_depth" => ("Foreground depth", "Optional. Uses the subject depth setting when disconnected."),
                            "occlusion_mask" => ("Occlusion mask", "White pixels hide the foreground image."),
                            "confidence_mask" => ("Depth confidence", "White pixels trust the scene depth. Dark pixels use the unknown-depth fallback."),
                            "depth_bypass_mask" => ("Depth bypass", "White pixels bypass the depth comparison. The occlusion mask still applies."),
                            _ => (input.Name, "")
                        };
                    }
                }
                if (hasOutput)
                {
                    var output = outs[rowIndex];
                    right.Text = output.Name;
                    outputIndices[output.Id] = rowIndex;
                    if (kind == "Depth Compare" && output.Id == "mask")
                    {
                        right.TooltipText = "White is visible. This mask is independent of the foreground image's alpha.";
                    }
                }
                row.AddChild(left); row.AddChild(right);
                int inputType = hasInput ? System.Math.Max(0, System.Array.IndexOf(CompositeLinkedGroup.Types, ins[rowIndex].Type)) : 0;
                int outputType = hasOutput ? System.Math.Max(0, System.Array.IndexOf(CompositeLinkedGroup.Types, outs[rowIndex].Type)) : 0;
                visual.SetSlot(rowIndex, hasInput, inputType, PortColor(inputType), hasOutput, outputType, PortColor(outputType));
            }
            visual.SetMeta("input_ports", inputIndices); visual.SetMeta("output_ports", outputIndices);
            visual.Selected = id == selected || selection?.Contains(id) == true;
        }
        foreach (var (data, visual) in frames)
            foreach (string member in data.members)
                if (visualById.TryGetValue(member, out var node)) view.AttachGraphElementToFrame(node.Name, visual.Name);
        foreach (Variant value in graph.Get("connections").AsGodotArray())
        {
            var edge = value.As<Resource>(); if (edge == null) continue;
            if (!visualById.TryGetValue(Text(edge, "from_node"), out var from) || !visualById.TryGetValue(Text(edge, "to_node"), out var to)) continue;
            var fromPorts = from.GetMeta("output_ports").AsGodotDictionary(); var toPorts = to.GetMeta("input_ports").AsGodotDictionary();
            if (fromPorts.TryGetValue(Text(edge, "from_port"), out var fromPort) && toPorts.TryGetValue(Text(edge, "to_port"), out var toPort)) view.ConnectNode(from.Name, fromPort.AsInt32(), to.Name, toPort.AsInt32());
        }
    }

    public bool capture_positions(GraphEdit view, Resource graph)
    {
        bool changed = false; using var rules = new CompositeGraph();
        foreach (Node child in view.GetChildren())
        {
            if (child.IsQueuedForDeletion()) continue;
            if (child is GraphFrame frame && graph is CompositeGraph native && native.comments.FirstOrDefault(comment =>
                comment.id == frame.GetMeta("composite_frame", "").AsString()) is { } comment)
            {
                changed |= comment.position != frame.PositionOffset;
                comment.position = frame.PositionOffset;
                continue;
            }
            if (child is not GraphNode visual) continue;
            var model = rules.node_resource(graph, visual.GetMeta("composite_id", "").AsString());
            if (model == null || model.Get("position").AsVector2() == visual.PositionOffset) continue;
            model.Set("position", visual.PositionOffset); changed = true;
        }
        return changed;
    }

    internal void Frame(GraphEdit view, bool selectionOnly)
    {
        if (!GodotObject.IsInstanceValid(view) || !view.IsInsideTree()) return;
        var nodes = view.GetChildren().OfType<GraphElement>().Where(node => node.Visible && !node.IsQueuedForDeletion()).ToArray();
        var selected = selectionOnly ? nodes.Where(node => node.Selected).ToArray() : nodes;
        if (selected.Length == 0) selected = nodes;
        if (selected.Length == 0 || view.Size.X < 1 || view.Size.Y < 1) return;
        Rect2 Bounds(GraphElement node) => new(node.PositionOffset, node.Size.Max(node.GetCombinedMinimumSize()));
        var bounds = Bounds(selected[0]);
        foreach (var node in selected.Skip(1)) bounds = bounds.Merge(Bounds(node));
        bounds = bounds.Grow(50);
        view.Zoom = Mathf.Clamp(Mathf.Min(view.Size.X / bounds.Size.X, view.Size.Y / bounds.Size.Y), view.ZoomMin, Mathf.Min(1, view.ZoomMax));
        view.ScrollOffset = bounds.GetCenter() * view.Zoom - view.Size / 2;
    }
}
