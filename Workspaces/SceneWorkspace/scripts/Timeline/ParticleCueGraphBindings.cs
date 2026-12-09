using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

internal sealed partial class ParticleCueGraphEditor
{
    private ParticleEventGraphAsset CaptureEditorAsset(Settings graph, Settings stack, HashSet<string>? selection = null)
    {
        var asset = ParticleEventGraphAsset.Capture(graph, stack, _model, selection);
        if (selection != null || (!_embedded && _sourcePath.Length == 0)) return asset;
        using var view = new Settings { ["zoom"] = _graph.Zoom, ["scroll"] = _graph.ScrollOffset };
        asset.graph["editor_view"] = view;
        using var rows = stack.GetValueOrDefault("rows", new Settings()).AsGodotDictionary();
        foreach (var (id, raw) in rows)
        {
            if (raw.VariantType != Variant.Type.Dictionary) continue;
            using var row = raw.AsGodotDictionary();
            asset.emitters[id] = row.GetValueOrDefault("title", "Emitter");
        }
        return asset;
    }

    private void BrowseEmitterSlots()
    {
        var dialog = new AcceptDialog { Title = "Emitter Slots", OkButtonText = "Done" };
        _dialog.AddChild(dialog);
        var panel = new VBoxContainer();
        dialog.AddChild(panel);
        var list = new ItemList { CustomMinimumSize = new Vector2(320, 150) };
        panel.AddChild(list);
        var title = new LineEdit { PlaceholderText = "Emitter name", MaxLength = 60 };
        panel.AddChild(title);
        var notice = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        panel.AddChild(notice);
        var actions = new HBoxContainer();
        panel.AddChild(actions);
        var add = new Button { Text = "Add" };
        var rename = new Button { Text = "Rename" };
        var remove = new Button { Text = "Remove" };
        actions.AddChild(add);
        actions.AddChild(rename);
        actions.AddChild(remove);

        string Selection()
        {
            var selected = list.GetSelectedItems();
            return selected.Length == 0 ? "" : list.GetItemMetadata(selected[0]).AsString();
        }

        void UpdateActions()
        {
            string id = Selection();
            rename.Disabled = id.Length == 0;
            using var stack = Stack();
            using var graph = stack.GetValueOrDefault("graph", new Settings()).AsGodotDictionary();
            using var references = ParticleEventGraphAsset.Capture(graph, stack, _model);
            remove.Disabled = id.Length == 0 || references.emitters.ContainsKey(id);
            remove.TooltipText = id.Length > 0 && remove.Disabled ? "Disconnect this slot from its nodes before removing it." : "";
        }

        void Refresh(string selected = "")
        {
            list.Clear();
            using var stack = Stack();
            using var rows = stack.GetValueOrDefault("rows", new Settings()).AsGodotDictionary();
            foreach (string id in stack.GetValueOrDefault("order", Array.Empty<string>()).AsStringArray())
            {
                if (!rows.TryGetValue(id, out var value) || value.VariantType != Variant.Type.Dictionary) continue;
                using var row = value.AsGodotDictionary();
                int index = list.AddItem(row.GetValueOrDefault("title", "Emitter").AsString());
                list.SetItemMetadata(index, id);
                if (id == selected) list.Select(index);
            }
            UpdateActions();
        }

        void Store(string id, bool create)
        {
            string text = title.Text.Trim();
            if (text.Length == 0) { notice.Text = "Enter an emitter name."; return; }
            bool saved = EditStack(stack =>
            {
                using var rows = stack.GetValueOrDefault("rows", new Settings()).AsGodotDictionary();
                if (create ? rows.Count >= ParticleCueGraph.MaximumNodes : !rows.ContainsKey(id)) return false;
                foreach (var (key, value) in rows)
                {
                    if (key.AsString() == id || value.VariantType != Variant.Type.Dictionary) continue;
                    using var current = value.AsGodotDictionary();
                    if (string.Equals(current.GetValueOrDefault("title", "").AsString(), text, StringComparison.OrdinalIgnoreCase))
                        return false;
                }
                using var bound = create ? new Settings() : rows[id].AsGodotDictionary();
                bound["title"] = text;
                rows[id] = bound;
                stack["rows"] = rows;
                if (create) stack["order"] = stack.GetValueOrDefault("order", Array.Empty<string>()).AsStringArray().Append(id).ToArray();
                return true;
            }, true);
            notice.Text = saved ? "" : "Choose a unique name and keep the slot count within the graph limit.";
            if (saved) Refresh(id);
        }

        list.ItemSelected += index =>
        {
            title.Text = list.GetItemText((int)index);
            UpdateActions();
        };
        add.Pressed += () => Store(ActorData.new_id(), true);
        rename.Pressed += () => Store(Selection(), false);
        remove.Pressed += () =>
        {
            string id = Selection();
            if (id.Length == 0 || remove.Disabled) return;
            EditStack(stack =>
            {
                using var rows = stack.GetValueOrDefault("rows", new Settings()).AsGodotDictionary();
                if (!rows.Remove(id)) return false;
                stack["order"] = stack.GetValueOrDefault("order", Array.Empty<string>()).AsStringArray().Where(key => key != id).ToArray();
                return true;
            }, true);
            title.Clear();
            Refresh();
        };
        Refresh();
        dialog.Confirmed += dialog.QueueFree;
        dialog.Canceled += dialog.QueueFree;
        dialog.PopupCentered();
    }
}
