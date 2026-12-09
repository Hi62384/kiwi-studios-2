using Godot;
using System;
using System.Collections.Generic;

public partial class CompositingWorkspace
{
    internal string CompositionLinkError(string location, CompositingDocument source)
    {
        string root = ProjectAssetReference.Root();
        string parent = path.Length == 0 ? document.ResourcePath : path;
        string parentPath = CompositeSourceAssets.Resolve(parent, root);
        string parentId = Text(document, "document_id");
        string origin = CompositeSourceAssets.Resolve(location, root);
        var pending = new Stack<(string Path, int Depth, bool Exit)>();
        var state = new Dictionary<string, bool>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var enteredIds = new Dictionary<string, string>(state.Comparer);
        var activeIds = new HashSet<string>(StringComparer.Ordinal);
        pending.Push((origin, 1, false));
        while (pending.TryPop(out var entry))
        {
            if (entry.Exit)
            {
                state[entry.Path] = true;
                if (enteredIds.Remove(entry.Path, out var finishedId)) activeIds.Remove(finishedId);
                continue;
            }
            if (entry.Path.Length == 0) continue;
            if (parentPath.Length > 0 && string.Equals(entry.Path, parentPath, ProjectAssetReference.Comparison))
                return "This link would lead back to the current composition.";
            if (state.TryGetValue(entry.Path, out bool complete))
            {
                if (!complete) return "The source already contains circular composition links.";
                continue;
            }
            if (entry.Depth >= 32 || state.Count >= 256)
                return "The linked composition chain is too large to validate.";
            string file = ProjectSettings.LocalizePath(entry.Path);
            using var child = entry.Depth > 1 && ResourceLoader.Exists(file)
                ? ResourceLoader.Load(file, cacheMode: ResourceLoader.CacheMode.Ignore) : null;
            var composition = entry.Depth == 1 ? source : child as CompositingDocument;
            state[entry.Path] = composition == null;
            if (composition == null) continue;
            if (parentId.Length > 0 && composition.document_id == parentId)
                return "This link would lead back to the current composition.";
            if (composition.document_id.Length > 0)
            {
                if (!activeIds.Add(composition.document_id)) return "Nested compositions reuse the same document identity.";
                enteredIds[entry.Path] = composition.document_id;
            }
            pending.Push((entry.Path, entry.Depth, true));
            foreach (var layer in composition.layers)
            {
                if (layer == null) continue;
                var kind = (CompositeLayer.Kind)layer.Get("kind").AsInt32();
                string link;
                if (kind == CompositeLayer.Kind.LinkedComposition) link = Text(layer, "source_path");
                else if (kind == CompositeLayer.Kind.Mask)
                {
                    using var options = layer.Get("settings").AsGodotDictionary();
                    link = options.GetValueOrDefault(LinkedMatte, "").AsString();
                }
                else continue;
                if (link.Length > 0) pending.Push((CompositeSourceAssets.Resolve(link, root), entry.Depth + 1, false));
            }
        }
        return "";
    }
}
