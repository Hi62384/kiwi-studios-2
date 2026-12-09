using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

internal sealed partial class ParticleCueGraphEditor
{
    private const string CommentMeta = "vfx_comment";
    private int _commentRevision;
    private readonly Dictionary<(string Node, int Port, bool Output), (string Node, int Port)> _authoredPorts = new();
    private readonly Dictionary<(string Node, int Port, bool Output), (string Node, int Port)> _shownPorts = new();
    private readonly HashSet<string> _collapsedMembers = new(StringComparer.Ordinal);

    private void RestoreSavedView()
    {
        using var stack = Stack();
        using var graph = stack.GetValueOrDefault("graph", new Settings()).AsGodotDictionary();
        if (!graph.TryGetValue("editor_view", out var raw) || raw.VariantType != Variant.Type.Dictionary) return;
        using var view = raw.AsGodotDictionary();
        float zoom = view.GetValueOrDefault("zoom", 1f).AsSingle();
        var scroll = view.GetValueOrDefault("scroll", Vector2.Zero).AsVector2();
        if (!float.IsFinite(zoom) || !scroll.IsFinite()) return;
        Callable.From(() =>
        {
            if (!GodotObject.IsInstanceValid(_graph) || _dialog.IsQueuedForDeletion()) return;
            _graph.Zoom = Mathf.Clamp(zoom, _graph.ZoomMin, _graph.ZoomMax);
            _graph.ScrollOffset = scroll;
        }).CallDeferred();
    }

    private void AddGraphEditMenu(Control header)
    {
        var edit = new MenuButton { Text = "Edit", TooltipText = "Arrange, label and reuse graph nodes." };
        header.AddChild(edit);
        var popup = edit.GetPopup();
        popup.AddItem("Rename Selected…", 0);
        popup.AddItem("Duplicate Nodes", 1);
        popup.AddItem("Copy Nodes", 2);
        popup.AddItem("Paste Nodes", 3);
        popup.AddSeparator();
        popup.AddItem("Add Comment Frame", 4);
        popup.AddItem("Arrange Nodes", 5);
        popup.AddItem("Frame Selection", 6);
        popup.AddItem("Frame All", 7);
        popup.AboutToPopup += () =>
        {
            var selection = _graph.GetChildren().OfType<GraphElement>()
                .Where(node => node.Selected && !node.IsQueuedForDeletion()).ToArray();
            popup.SetItemDisabled(popup.GetItemIndex(0), selection.Length != 1);
            bool canCopy = selection.Any(item => item is GraphNode or GraphFrame);
            popup.SetItemDisabled(popup.GetItemIndex(1), !canCopy);
            popup.SetItemDisabled(popup.GetItemIndex(2), !canCopy);
            popup.SetItemDisabled(popup.GetItemIndex(3), _copiedNodes == null);
        };
        popup.IdPressed += id =>
        {
            switch (id)
            {
                case 0: RenameSelected(); break;
                case 1: DuplicateSelected(); break;
                case 2: CopyNodes(); break;
                case 3: InsertNodes(_copiedNodes, _graph.Size / 2); break;
                case 4: AddComment(); break;
                case 5: ArrangeNodes(); break;
                case 6: FrameGraph(true); break;
                case 7: FrameGraph(false); break;
            }
        };
    }

    private void DuplicateSelected()
    {
        using var selected = CaptureNodes();
        InsertNodes(selected, _graph.GetLocalMousePosition() + new Vector2(32, 32));
    }

    private void FrameGraph(bool selected)
    {
        using var view = new CompositeGraphView();
        view.Frame(_graph, selected);
    }

    private void ArrangeNodes()
    {
        var nodes = _graph.GetChildren().OfType<GraphNode>().Where(node => node.Visible).ToArray();
        if (nodes.Length < 2) return;
        if (!nodes.Any(node => node.Selected))
            foreach (var node in nodes) node.Selected = true;
        _graph.ArrangeNodes();
        Callable.From(() =>
        {
            if (_dialog.IsQueuedForDeletion()) return;
            StorePositions();
            FrameGraph(true);
        }).CallDeferred();
    }

    private void RenameSelected()
    {
        var item = _graph.GetChildren().OfType<GraphElement>()
            .FirstOrDefault(element => element.Selected && !element.IsQueuedForDeletion());
        if (item is not (GraphNode or GraphFrame)) return;
        string name = item is GraphNode node ? node.Title : ((GraphFrame)item).Title;
        string nodeId = item.Name.ToString(), commentId = CommentId(nodeId);
        var dialog = new ConfirmationDialog { Title = "Edit Graph Label", OkButtonText = "Save" };
        var input = new LineEdit { Text = name, MaxLength = 72, CustomMinimumSize = new Vector2(265, 0) };
        var layout = new VBoxContainer();
        dialog.AddChild(layout);
        layout.AddChild(input);
        ColorPickerButton? tint = null;
        if (commentId.Length > 0)
        {
            using var stack = Stack();
            using var graph = stack.GetValueOrDefault("graph", new Settings()).AsGodotDictionary();
            using var comments = GraphComments(graph);
            using var frame = comments.GetValueOrDefault(commentId, new Settings()).AsGodotDictionary();
            var row = new HBoxContainer();
            row.AddChild(new Label { Text = "Frame color" });
            tint = new ColorPickerButton
            {
                Color = frame.GetValueOrDefault("tint", new Color("46777d")).AsColor(), EditAlpha = false,
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
            };
            row.AddChild(tint);
            layout.AddChild(row);
        }
        _dialog.AddChild(dialog);
        dialog.Confirmed += () =>
        {
            string value = input.Text.Trim();
            if (commentId.Length > 0)
            {
                Change(data =>
                {
                    using var comments = GraphComments(data);
                    if (!comments.TryGetValue(commentId, out var raw) || raw.VariantType != Variant.Type.Dictionary) return false;
                    using var comment = raw.AsGodotDictionary();
                    comment["title"] = value.Length == 0 ? "Comment" : value;
                    if (tint != null) comment["tint"] = tint.Color;
                    return true;
                }, true);
            }
            else Change(data =>
            {
                using var nodes = ParticleCueGraph.Nodes(data);
                if (!nodes.TryGetValue(nodeId, out var raw) || raw.VariantType != Variant.Type.Dictionary) return false;
                using var authored = raw.AsGodotDictionary();
                if (value.Length == 0) authored.Remove("label");
                else authored["label"] = value;
                return true;
            }, true);
            dialog.QueueFree();
        };
        dialog.Canceled += dialog.QueueFree;
        dialog.RegisterTextEnter(input);
        dialog.PopupCentered();
        input.GrabFocus();
        input.SelectAll();
    }

    private static Settings GraphComments(Settings data) => data.TryGetValue("comments", out var raw) &&
        raw.VariantType == Variant.Type.Dictionary ? raw.AsGodotDictionary() : new Settings();

    private string CommentId(string element) => _graph.GetNodeOrNull<GraphElement>(new NodePath(element)) is { } frame &&
        frame.HasMeta(CommentMeta) ? frame.GetMeta(CommentMeta).AsString() : "";

    private void AddComment()
    {
        var selected = _graph.GetChildren().OfType<GraphNode>()
            .Where(node => node.Selected && node.Visible && !node.HasMeta(CommentMeta)).ToArray();
        var members = selected.Select(node => node.Name.ToString()).ToHashSet(StringComparer.Ordinal);
        var frame = new Rect2(GraphPlacement(_graph.Size / 2), new Vector2(300, 130));
        for (int i = 0; i < selected.Length; i++)
        {
            var node = selected[i];
            var bounds = new Rect2(node.PositionOffset, node.Size.Max(node.GetCombinedMinimumSize()));
            frame = i == 0 ? bounds : frame.Merge(bounds);
        }
        if (members.Count > 0) frame = frame.Grow(28);
        bool changed = Change(data =>
        {
            using var comments = GraphComments(data);
            if (comments.Count >= 32) return false;
            foreach (var value in comments.Values)
            {
                if (value.VariantType != Variant.Type.Dictionary) continue;
                using var comment = value.AsGodotDictionary();
                comment["members"] = comment.GetValueOrDefault("members", Array.Empty<string>()).AsStringArray()
                    .Where(id => !members.Contains(id)).ToArray();
            }
            using var added = new Settings
            {
                ["title"] = "Comment", ["position"] = frame.Position, ["size"] = frame.Size, ["members"] = members.ToArray()
            };
            comments[ActorData.new_id()] = added;
            data["comments"] = comments;
            return true;
        }, true);
        if (!changed) _status.Text = "This graph has reached its comment frame limit.";
    }

    private void RemoveCommentVisuals()
    {
        _authoredPorts.Clear();
        _shownPorts.Clear();
        _collapsedMembers.Clear();
        foreach (var node in _graph.GetChildren().OfType<GraphNode>())
            if (_graph.GetElementFrame(node.Name) != null) _graph.DetachGraphElementFromFrame(node.Name);
        foreach (var frame in _graph.GetChildren().OfType<GraphFrame>())
        {
            // Godot may still have a deferred layout operation for this frame.
            frame.Hide();
            frame.QueueFree();
        }
    }

    private void BuildComments(Settings data, Settings nodes, IReadOnlyList<ParticleCueGraph.Edge> edges)
    {
        _commentRevision++;
        using var comments = GraphComments(data);
        int ordinal = 0;
        foreach (var (key, value) in comments.Take(32))
        {
            if (value.VariantType != Variant.Type.Dictionary) continue;
            using var saved = value.AsGodotDictionary();
            var position = saved.GetValueOrDefault("position", Vector2.Zero).AsVector2();
            var size = saved.GetValueOrDefault("size", new Vector2(300, 130)).AsVector2();
            if (!position.IsFinite() || !size.IsFinite()) continue;
            string name = "ParticleComment" + _commentRevision + "_" + ordinal++;
            string id = key.AsString();
            if (saved.GetValueOrDefault("collapsed", false).AsBool())
            {
                ShowCollapsedGroup(saved, nodes, edges, id, name, position);
                continue;
            }
            var view = new GraphFrame
            {
                Name = name,
                Title = saved.GetValueOrDefault("title", "Comment").AsString(),
                PositionOffset = position, Size = size.Clamp(new Vector2(140, 70), new Vector2(4096, 4096)),
                TintColorEnabled = true, TintColor = saved.GetValueOrDefault("tint", new Color("46777d")).AsColor(),
                Resizable = true, AutoshrinkEnabled = false
            };
            view.SetMeta(CommentMeta, key);
            _graph.AddChild(view);
            AddGroupToggle(view.GetTitlebarHBox(), id, collapsed: false);
            foreach (string member in saved.GetValueOrDefault("members", Array.Empty<string>()).AsStringArray())
            {
                if (_graph.GetNodeOrNull<GraphNode>(new NodePath(member)) is { } node)
                    _graph.AttachGraphElementToFrame(node.Name, view.Name);
            }
            view.ResizeRequest += next => view.Size = next.Clamp(new Vector2(140, 70), new Vector2(4096, 4096));
            view.ResizeEnd += _ => StorePositions();
        }
    }

    private bool StoreCommentPositions(Settings data)
    {
        bool changed = false;
        using var comments = GraphComments(data);
        using var nodes = ParticleCueGraph.Nodes(data);
        foreach (var frame in _graph.GetChildren().OfType<GraphElement>())
        {
            if (frame.IsQueuedForDeletion() || !frame.HasMeta(CommentMeta) ||
                !comments.TryGetValue(frame.GetMeta(CommentMeta), out var raw) || raw.VariantType != Variant.Type.Dictionary) continue;
            using var value = raw.AsGodotDictionary();
            var delta = frame.PositionOffset - value.GetValueOrDefault("position", Vector2.Zero).AsVector2();
            bool collapsed = frame is GraphNode;
            if (delta.IsZeroApprox() && (collapsed ||
                value.GetValueOrDefault("size", Vector2.Zero).AsVector2().IsEqualApprox(frame.Size))) continue;
            value["position"] = frame.PositionOffset;
            if (!collapsed) value["size"] = frame.Size;
            else foreach (string member in value.GetValueOrDefault("members", Array.Empty<string>()).AsStringArray())
            {
                if (!nodes.TryGetValue(member, out var memberValue) || memberValue.VariantType != Variant.Type.Dictionary) continue;
                using var node = memberValue.AsGodotDictionary();
                node["position"] = node.GetValueOrDefault("position", Vector2.Zero).AsVector2() + delta;
            }
            changed = true;
        }
        return changed;
    }

    private void AddGroupToggle(Control title, string id, bool collapsed)
    {
        var toggle = new Button
        {
            Flat = true, Text = collapsed ? "▸" : "▾",
            TooltipText = collapsed ? "Expand group" : "Collapse group into its connected ports"
        };
        title.AddChild(toggle);
        toggle.Pressed += () => ToggleGroup(id);
    }

    private void ToggleGroup(string id) => Change(data =>
    {
        using var comments = GraphComments(data);
        if (!comments.TryGetValue(id, out var raw) || raw.VariantType != Variant.Type.Dictionary) return false;
        using var frame = raw.AsGodotDictionary();
        frame["collapsed"] = !frame.GetValueOrDefault("collapsed", false).AsBool();
        return true;
    }, true);

    private void ShowCollapsedGroup(Settings saved, Settings nodes, IReadOnlyList<ParticleCueGraph.Edge> edges,
        string id, string name, Vector2 position)
    {
        var members = saved.GetValueOrDefault("members", Array.Empty<string>()).AsStringArray()
            .Where(member => nodes.ContainsKey(member) && !_collapsedMembers.Contains(member)).ToHashSet(StringComparer.Ordinal);
        var proxy = new GraphNode
        {
            Name = name, Title = saved.GetValueOrDefault("title", "Comment").AsString(), PositionOffset = position
        };
        proxy.SetMeta(CommentMeta, id);
        _graph.AddChild(proxy);
        AddGroupToggle(proxy.GetTitlebarHBox(), id, collapsed: true);
        foreach (string member in members)
        {
            _collapsedMembers.Add(member);
            _graph.GetNodeOrNull<GraphNode>(new NodePath(member))?.Hide();
        }
        int input = 0, output = 0;
        foreach (var edge in edges)
        {
            bool from = members.Contains(edge.From), to = members.Contains(edge.To);
            if (from == to) continue;
            AddPort(from ? edge.From : edge.To, from ? edge.Output : edge.Input, from);
        }
        if (input == 0 && output == 0)
            proxy.AddChild(new Label { Text = members.Count == 1 ? "1 node" : $"{members.Count} nodes" });

        void AddPort(string member, int port, bool outgoing)
        {
            var actual = (member, port, outgoing);
            if (_shownPorts.ContainsKey(actual)) return;
            var node = _graph.GetNodeOrNull<GraphNode>(new NodePath(member));
            if (node == null || !nodes.TryGetValue(member, out var raw) || raw.VariantType != Variant.Type.Dictionary) return;
            using var authored = raw.AsGodotDictionary();
            int kind = authored.GetValueOrDefault("kind", 0).AsInt32();
            int type = outgoing ? ParticleCueGraph.OutputType(kind, port) : ParticleCueGraph.InputType(kind, port);
            Color color = PortColor(type);
            int slot = proxy.GetChildCount();
            proxy.AddChild(new Label { Text = node.Title + (outgoing ? " →" : " ←"), TooltipText = node.Title });
            proxy.SetSlot(slot, !outgoing, type, color, outgoing, type, color);
            int index = outgoing ? output++ : input++;
            _authoredPorts[(name, index, outgoing)] = (member, port);
            _shownPorts[actual] = (name, index);
        }
    }

    private ParticleCueGraph.Edge AuthoredEdge(ParticleCueGraph.Edge wire)
    {
        var from = _authoredPorts.GetValueOrDefault((wire.From, wire.Output, true), (wire.From, wire.Output));
        var to = _authoredPorts.GetValueOrDefault((wire.To, wire.Input, false), (wire.To, wire.Input));
        return new ParticleCueGraph.Edge(from.Item1, from.Item2, to.Item1, to.Item2);
    }

    private ParticleCueGraph.Edge? VisibleEdge(ParticleCueGraph.Edge wire)
    {
        if (_collapsedMembers.Contains(wire.From) && !_shownPorts.ContainsKey((wire.From, wire.Output, true)) ||
            _collapsedMembers.Contains(wire.To) && !_shownPorts.ContainsKey((wire.To, wire.Input, false))) return null;
        var from = _shownPorts.GetValueOrDefault((wire.From, wire.Output, true), (wire.From, wire.Output));
        var to = _shownPorts.GetValueOrDefault((wire.To, wire.Input, false), (wire.To, wire.Input));
        return from.Item1 == to.Item1 ? null : new ParticleCueGraph.Edge(from.Item1, from.Item2, to.Item1, to.Item2);
    }
}
