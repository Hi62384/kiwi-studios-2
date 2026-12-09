using Godot;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

public partial class CompositeWorkspaceHistory : RefCounted
{
    private readonly List<Resource> _undo = new();
    private readonly List<Resource> _redo = new();
    private readonly CompositingDocument _rules = new();
    private static readonly ConditionalWeakTable<Resource, object> SharedMediaSnapshots = new();

    // Image and other source assets are shared. Compositor edits replace those resources
    // instead of changing their bytes in place, so each edit only needs its authored state.
    internal static Resource Capture(Resource document)
    {
        if (document is not CompositingDocument) return document.Duplicate(true);
        var result = CopyEditableState(document);
        SharedMediaSnapshots.Add(result, new object());
        return result;
    }

    internal static Resource CopyEditableState(Resource document)
    {
        var copies = new Dictionary<ulong, Resource>();
        return Copy(document);

        Resource Copy(Resource original)
        {
            ulong id = original.GetInstanceId();
            if (copies.TryGetValue(id, out var existing)) return existing;
            var copy = original.DuplicateDeep(Resource.DeepDuplicateMode.None);
            copies.Add(id, copy);
            switch (copy)
            {
                case CompositingDocument composition:
                    OwnItems(composition, "layers");
                    OwnItems(composition, "graphs");
                    OwnItems(composition, "masks");
                    break;
                case CompositeLayer layer:
                    OwnItems(layer, "children");
                    break;
                case CompositeGraph graph:
                    OwnItems(graph, "nodes");
                    OwnItems(graph, "connections");
                    OwnItems(graph, "comments");
                    break;
                case CompositeGraphNode node:
                    var raw = node.settings.GetValueOrDefault(CompositeLinkedGroup.Embedded, default(Variant));
                    if (raw.VariantType == Variant.Type.Object && raw.AsGodotObject() is CompositeGraph group)
                        node.settings[CompositeLinkedGroup.Embedded] = Copy(group);
                    break;
            }
            return copy;
        }

        void OwnItems(Resource owner, string property)
        {
            using var items = owner.Get(property).AsGodotArray();
            for (int index = 0; index < items.Count; index++)
            {
                var entry = items[index].As<Resource>();
                if (entry is CompositeLayer or CompositeGraph or CompositeGraphNode or CompositeGraphConnection or CompositeGraphComment)
                    items[index] = Copy(entry);
            }
        }
    }
    public void clear()
    {
        Release(_undo);
        Release(_redo);
    }
    public bool commit(Resource current, Resource snapshot)
    {
        bool includeTexturePixels = !SharedMediaSnapshots.TryGetValue(snapshot, out _);
        if (_rules.SignatureWithGraph(current, null, includeTexturePixels: includeTexturePixels) ==
            _rules.SignatureWithGraph(snapshot, null, includeTexturePixels: includeTexturePixels)) return false;
        _undo.Add(snapshot);
        if (_undo.Count > 100)
        {
            var oldest = _undo[0];
            _undo.RemoveAt(0);
            oldest.Dispose();
        }
        Release(_redo);
        return true;
    }
    public Resource? undo(Resource current)
    {
        if (_undo.Count == 0) return null;
        _redo.Add(Capture(current)); var result = _undo[^1]; _undo.RemoveAt(_undo.Count - 1); return result;
    }
    public Resource? redo(Resource current)
    {
        if (_redo.Count == 0) return null;
        _undo.Add(Capture(current)); var result = _redo[^1]; _redo.RemoveAt(_redo.Count - 1); return result;
    }

    private static void Release(List<Resource> snapshots)
    {
        foreach (var snapshot in snapshots) snapshot.Dispose();
        snapshots.Clear();
    }
}
