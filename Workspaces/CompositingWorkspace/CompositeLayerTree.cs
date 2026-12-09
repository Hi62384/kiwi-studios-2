using Godot;
using System.Collections.Generic;

public partial class CompositeLayerTree : RefCounted
{
    public void refresh(Tree tree, Resource document, string selected)
    {
        var collapsed = new HashSet<string>();
        var oldItems = new Stack<TreeItem>();
        if (tree.GetRoot() is { } oldRoot) oldItems.Push(oldRoot);
        while (oldItems.TryPop(out var old))
        {
            if (old.Collapsed && old.GetMetadata(0).AsString() is { Length: > 0 } id) collapsed.Add(id);
            for (var child = old.GetFirstChild(); child != null; child = child.GetNext()) oldItems.Push(child);
        }
        tree.Clear();
        var root = tree.CreateItem();
        root.SetText(0, document.Get("title").AsString());
        var children = new Dictionary<string, List<Resource>>();
        using var layers = document.Get("layers").AsGodotArray();
        foreach (var value in layers)
        {
            if (value.As<Resource>() is not { } layer) continue;
            string parentId = layer.Get("parent_id").AsString();
            if (!children.TryGetValue(parentId, out var siblings)) children[parentId] = siblings = new List<Resource>();
            siblings.Add(layer);
        }
        var pending = new Stack<(string Id, TreeItem Item)>();
        var visited = new HashSet<string> { "" };
        pending.Push(("", root));
        while (pending.TryPop(out var parent))
        {
            if (!children.TryGetValue(parent.Id, out var siblings)) continue;
            for (int index = siblings.Count - 1; index >= 0; index--)
            {
                var layer = siblings[index];
                string id = layer.Get("id").AsString();
                if (!visited.Add(id)) continue;
                var item = tree.CreateItem(parent.Item);
                string name = layer.Get("name").AsString();
                item.SetText(0, (layer.Get("locked").AsBool() ? "🔒 " : layer.Get("visible").AsBool() ? "◉ " : "○ ") + name);
                item.SetMetadata(0, id);
                item.SetSelectable(0, true);
                item.Collapsed = collapsed.Contains(id);
                if (id == selected) item.Select(0);
                pending.Push((id, item));
            }
        }
    }

    public Godot.Collections.Array<string> selected_layers(Tree tree, Resource document, string fallback)
    {
        var result = new Godot.Collections.Array<string>(); using var rules = new CompositingDocument(); TreeItem? item = null;
        while ((item = tree.GetNextSelected(item)) != null)
        {
            string id = item.GetMetadata(0).AsString(); if (id.Length > 0 && rules.layer_resource(document, id) != null) result.Add(id);
        }
        if (result.Count == 0 && rules.layer_resource(document, fallback) != null) result.Add(fallback);
        return result;
    }
}
