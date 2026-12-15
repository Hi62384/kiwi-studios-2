using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

internal sealed partial class ParticleCueGraphEditor
{
    private readonly record struct PortOrigin(string Node, int Port, bool FromOutput);
    private PopupPanel? _nodeLibrary;
    private Settings? _copiedNodes;

    private Vector2 GraphPlacement(Vector2 local)
    {
        if (!new Rect2(Vector2.Zero, _graph.Size).HasPoint(local)) local = _graph.Size / 2;
        return (_graph.ScrollOffset + local) / _graph.Zoom;
    }

    private int PortMatch(int kind, PortOrigin origin)
    {
        if (_graph.GetNodeOrNull<GraphNode>(new NodePath(origin.Node)) is not { } node || origin.Port < 0) return -1;
        int count = origin.FromOutput ? node.GetOutputPortCount() : node.GetInputPortCount();
        if (origin.Port >= count) return -1;
        int type = origin.FromOutput ? node.GetOutputPortType(origin.Port) : node.GetInputPortType(origin.Port);
        for (int port = 0; port < 16; port++)
        {
            int candidate = origin.FromOutput ? ParticleCueGraph.InputType(kind, port) : ParticleCueGraph.OutputType(kind, port);
            if (candidate > 0 && candidate == type) return port;
        }
        return -1;
    }

    private void BrowseNodes(Vector2 local, PortOrigin? origin = null)
    {
        if (_nodeLibrary is { } previous && GodotObject.IsInstanceValid(previous))
        {
            previous.Hide();
            previous.QueueFree();
        }
        if (!new Rect2(Vector2.Zero, _graph.Size).HasPoint(local)) local = _graph.Size / 2;
        var popup = new PopupPanel();
        _nodeLibrary = popup;
        _dialog.AddChild(popup);
        var margin = new MarginContainer();
        foreach (string edge in new[] { "left", "right", "top", "bottom" }) margin.AddThemeConstantOverride("margin_" + edge, 10);
        popup.AddChild(margin);
        margin.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        var column = new VBoxContainer();
        margin.AddChild(column);
        var search = new LineEdit { PlaceholderText = origin == null ? "Find a node…" : "Find a compatible node…" };
        column.AddChild(search);
        var list = new ItemList { SizeFlagsVertical = Control.SizeFlags.ExpandFill, AllowReselect = true };
        column.AddChild(list);
        var empty = new Label { Text = "No matching nodes", HorizontalAlignment = HorizontalAlignment.Center };
        column.AddChild(empty);
        var add = new Button { Text = origin == null ? "Add Node" : "Add and Connect" };
        column.AddChild(add);
        var groups = Enumerable.Range(0, ParticleCueGraph.Names.Length).GroupBy(NodeCategory).ToArray();
        var placement = GraphPlacement(local);

        void Refresh()
        {
            list.Clear();
            string filter = search.Text.Trim();
            int first = -1;
            foreach (var group in groups)
            {
                bool heading = false;
                foreach (int kind in group)
                {
                    if (origin is { } wire && (kind == ParticleCueGraph.LinkedGraphKind || PortMatch(kind, wire) < 0)) continue;
                    string name = ParticleCueGraph.Names[kind];
                    if (!name.Contains(filter, StringComparison.OrdinalIgnoreCase) &&
                        !group.Key.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!heading)
                    {
                        int title = list.AddItem(group.Key, selectable: false);
                        list.SetItemCustomFgColor(title, new Color("83adbf"));
                        heading = true;
                    }
                    bool available = true; // CPU secondary routes also work on Compatibility
                    int item = list.AddItem(name, selectable: available);
                    list.SetItemMetadata(item, kind);
                    if (!available)
                    {
                        list.SetItemDisabled(item, true);
                        list.SetItemTooltip(item, "GPU sub-emitters need a RenderingDevice renderer.");
                    }
                    else if (first < 0) first = item;
                }
            }
            empty.Visible = first < 0;
            add.Disabled = first < 0;
            if (first >= 0) list.Select(first);
        }
        void Choose()
        {
            var selection = list.GetSelectedItems();
            if (selection.Length == 0) return;
            int kind = list.GetItemMetadata(selection[0]).AsInt32();
            popup.Hide();
            if (kind == ParticleCueGraph.LinkedGraphKind) ChooseLinkedGraph(null, placement);
            else AddNode(kind, placement, origin);
        }

        search.TextChanged += _ => Refresh();
        search.TextSubmitted += _ => Choose();
        search.GuiInput += input =>
        {
            if (input is not InputEventKey { Pressed: true, Keycode: Key.Down } || !list.IsAnythingSelected()) return;
            search.AcceptEvent();
            list.GrabFocus();
        };
        list.ItemActivated += _ => Choose();
        add.Pressed += Choose;
        popup.PopupHide += () =>
        {
            if (_nodeLibrary == popup) _nodeLibrary = null;
            popup.QueueFree();
        };
        Refresh();
        var corner = (Vector2I)(_graph.GetScreenPosition() + local);
        popup.Popup(new Rect2I(corner, new Vector2I(310, 380)));
        search.GrabFocus();
    }

    private static string NodeCategory(int kind) => kind switch
    {
        0 or 3 or 6 or ParticleCueGraph.NativeSubEmitterKind or ParticleCueGraph.ImpactSpeedGateKind or ParticleCueGraph.MaterialGateKind or ParticleCueGraph.ActorReferenceKind or ParticleCueGraph.EmitterReferenceKind => "Triggers and Emitters",
        1 or 2 or 4 or 5 or ParticleCueGraph.TimeScaleKind or ParticleCueGraph.BranchKind or ParticleCueGraph.MergeEventsKind
            or ParticleCueGraph.ProbabilityGateKind or ParticleCueGraph.TimeCurveKind or ParticleCueGraph.BooleanLogicKind
            or ParticleCueGraph.SelectNumberKind or ParticleCueGraph.SelectVectorKind or ParticleCueGraph.SelectColorKind
            or ParticleCueGraph.SelectSecondsKind or ParticleCueGraph.SelectTransformKind or ParticleCueGraph.SelectDirectionKind
            or ParticleCueGraph.SelectEnergyKind or ParticleCueGraph.SelectAmountVariationKind
            or ParticleCueGraph.SelectTintVariationKind or ParticleCueGraph.SelectOffsetVariationKind
            or ParticleCueGraph.OnceKind or ParticleCueGraph.CooldownKind or ParticleCueGraph.CounterKind or ParticleCueGraph.RateLimitKind => "Timing and Flow",
        >= ParticleCueGraph.EventRerouteKind and <= ParticleCueGraph.LastRerouteKind => "Reroutes",
        ParticleCueGraph.RandomTintRerouteKind or ParticleCueGraph.RandomOffsetRerouteKind or ParticleCueGraph.EventNumberRerouteKind or ParticleCueGraph.EventVectorRerouteKind or ParticleCueGraph.EventColorRerouteKind or ParticleCueGraph.ActorRerouteKind or ParticleCueGraph.EmitterRerouteKind or ParticleCueGraph.ResourceRerouteKind or ParticleCueGraph.IntegerRerouteKind or ParticleCueGraph.Vector2RerouteKind => "Reroutes",
        ParticleCueGraph.EventValueKind or ParticleCueGraph.EventMathKind or ParticleCueGraph.EventBranchKind or ParticleCueGraph.EventVectorKind or ParticleCueGraph.EventColorKind or
            ParticleCueGraph.StaticToEventNumberKind or ParticleCueGraph.SplitEventVectorKind or ParticleCueGraph.SplitEventColorKind or ParticleCueGraph.TransformEventVectorKind or ParticleCueGraph.EventCurveKind or ParticleCueGraph.EventRemapKind or
            ParticleCueGraph.EventRandomNumberKind or ParticleCueGraph.EventRandomVectorKind or ParticleCueGraph.EventRandomColorKind or ParticleCueGraph.EventWeightedChoiceKind or
            ParticleCueGraph.EventVectorMathKind or ParticleCueGraph.EventVectorMeasureKind or ParticleCueGraph.EventColorMathKind or
            ParticleCueGraph.EventSelectNumberKind or ParticleCueGraph.EventSelectVectorKind or ParticleCueGraph.EventSelectColorKind or
            ParticleCueGraph.StaticToEventVectorKind or ParticleCueGraph.StaticToEventColorKind or ParticleCueGraph.EventGradientKind
            or ParticleCueGraph.EventActorReferenceKind or ParticleCueGraph.EventResourceReferenceKind
            or ParticleCueGraph.EventActorMatchesKind or ParticleCueGraph.EventResourceMatchesKind => "Per-event Logic",
        ParticleCueGraph.EventNumberInputKind or ParticleCueGraph.EventNumberOutputKind or ParticleCueGraph.EventVectorInputKind or
            ParticleCueGraph.EventVectorOutputKind or ParticleCueGraph.EventColorInputKind or ParticleCueGraph.EventColorOutputKind => "Subgraphs",
        ParticleCueGraph.GraphResourceReferenceKind or ParticleCueGraph.IntegerInputKind or ParticleCueGraph.IntegerOutputKind
            or ParticleCueGraph.Vector2InputKind or ParticleCueGraph.Vector2OutputKind => "Subgraphs",
        >= ParticleCueGraph.LinkedGraphKind and <= ParticleCueGraph.SecondsOutputKind => "Subgraphs",
        ParticleCueGraph.TintInputKind or ParticleCueGraph.TintOutputKind or ParticleCueGraph.OffsetInputKind or ParticleCueGraph.OffsetOutputKind
            or ParticleCueGraph.AmountInputKind or ParticleCueGraph.AmountOutputKind or ParticleCueGraph.NumberInputKind or ParticleCueGraph.NumberOutputKind
            or ParticleCueGraph.VectorInputKind or ParticleCueGraph.VectorOutputKind or ParticleCueGraph.ColorInputKind or ParticleCueGraph.ColorOutputKind
            or ParticleCueGraph.BooleanInputKind or ParticleCueGraph.BooleanOutputKind
            or ParticleCueGraph.DirectionInputKind or ParticleCueGraph.DirectionOutputKind
            or ParticleCueGraph.TransformInputKind or ParticleCueGraph.TransformOutputKind
            or ParticleCueGraph.EnergyInputKind or ParticleCueGraph.EnergyOutputKind => "Subgraphs",
        ParticleCueGraph.ColorKind or ParticleCueGraph.MixColorKind or ParticleCueGraph.RandomTintKind or ParticleCueGraph.GradientSampleKind
            or ParticleCueGraph.CurveSampleKind => "Color and Curves",
        ParticleCueGraph.CombineVector2Kind or ParticleCueGraph.SplitVector2Kind or ParticleCueGraph.Vector2ToVector3Kind or ParticleCueGraph.Vector3ToVector2Kind
            or ParticleCueGraph.CombineVectorKind or ParticleCueGraph.SplitVectorKind or ParticleCueGraph.VectorMathKind
            or ParticleCueGraph.ScaleVectorKind or ParticleCueGraph.EventDirectionKind or ParticleCueGraph.RandomDirectionKind
            or ParticleCueGraph.RotateVectorKind or ParticleCueGraph.VectorMeasureKind or ParticleCueGraph.ComposeTransformKind
            or ParticleCueGraph.TransformVectorKind or ParticleCueGraph.RandomOffsetKind => "Vectors and Transforms",
        _ => "Numbers"
    };

    private Settings? CaptureNodes()
    {
        var selected = _graph.GetChildren().OfType<GraphNode>()
            .Where(node => node.Selected && node.Visible && !node.HasMeta(CommentMeta))
            .Select(node => node.Name.ToString()).ToHashSet(StringComparer.Ordinal);
        var selectedFrames = _graph.GetChildren().OfType<GraphElement>()
            .Where(frame => frame.Selected && frame.Visible && !frame.IsQueuedForDeletion() && frame.HasMeta(CommentMeta)).ToArray();
        if (selected.Count == 0 && selectedFrames.Length == 0) return null;
        using var stack = Stack();
        using var graph = stack.GetValueOrDefault("graph", new Settings()).AsGodotDictionary();
        using var nodes = ParticleCueGraph.Nodes(graph);
        using var copies = new Settings();
        using var frames = new Settings();
        using var comments = GraphComments(graph);
        foreach (var frame in selectedFrames)
        {
            var id = frame.GetMeta(CommentMeta);
            if (!comments.TryGetValue(id, out var value) || value.VariantType != Variant.Type.Dictionary) continue;
            using var comment = value.AsGodotDictionary();
            using var copy = comment.Duplicate(true);
            frames[id] = copy;
            foreach (string member in comment.GetValueOrDefault("members", Array.Empty<string>()).AsStringArray()) selected.Add(member);
        }
        foreach (string id in selected)
        {
            if (!nodes.TryGetValue(id, out var raw) || raw.VariantType != Variant.Type.Dictionary) continue;
            using var node = raw.AsGodotDictionary();
            using var copy = node.Duplicate(true);
            copies[id] = copy;
        }
        var payload = new Settings { ["nodes"] = copies, ["comments"] = frames };
        ParticleEventGraphAsset.WriteEdges(payload, ParticleCueGraph.Edges(graph)
            .Where(wire => copies.ContainsKey(wire.From) && copies.ContainsKey(wire.To)));
        return payload;
    }

    private void CopyNodes()
    {
        var captured = CaptureNodes();
        if (captured == null) return;
        _copiedNodes?.Dispose();
        _copiedNodes = captured;
        _status.Text = "Nodes copied. Paste in the graph to place them.";
    }

    private void InsertNodes(Settings? copied, Vector2 local)
    {
        if (copied == null) return;
        string[] added = [];
        string failure = "";
        var placement = GraphPlacement(local);
        bool inserted = Change(graph =>
        {
            using var nodes = ParticleCueGraph.Nodes(graph);
            using var comments = GraphComments(graph);
            var previous = nodes.Keys.Concat(comments.Keys).Select(key => key.AsString()).ToHashSet(StringComparer.Ordinal);
            if (!ParticleEventGraphAsset.Insert(graph, copied, placement, out failure)) return false;
            using var after = ParticleCueGraph.Nodes(graph);
            using var frames = GraphComments(graph);
            added = after.Keys.Concat(frames.Keys).Select(key => key.AsString()).Where(id => !previous.Contains(id)).ToArray();
            return true;
        }, true);
        if (inserted) SelectNodes(added);
        else _status.Text = failure.Length > 0 ? failure : "Could not insert the copied nodes.";
    }

    private void SelectNodes(IEnumerable<string> ids)
    {
        var selected = ids.ToHashSet(StringComparer.Ordinal);
        foreach (var item in _graph.GetChildren().OfType<GraphElement>())
            if (!item.IsQueuedForDeletion()) item.Selected = item.Visible && selected.Contains(
                item.HasMeta(CommentMeta) ? item.GetMeta(CommentMeta).AsString() : item.Name.ToString());
        QueueNodeFields();
    }
}
