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

            // Godot's native Resource.DuplicateDeep can invoke a managed
            // script instance before its GCHandle has been initialized.
            // Construct the compositor's C# resources directly instead.
            // Duplicate containers, not the linked textures, footage or
            // tracking assets they reference. Register shells before copying
            // children to preserve aliases and handle recursive groups.
            Resource copy = original switch
            {
                CompositingDocument => new CompositingDocument(),
                CompositeLayer => new CompositeLayer(),
                CompositeGraph => new CompositeGraph(),
                CompositeGraphNode => new CompositeGraphNode(),
                CompositeGraphConnection => new CompositeGraphConnection(),
                CompositeGraphComment => new CompositeGraphComment(),
                _ => original.DuplicateDeep(Resource.DeepDuplicateMode.None)
            };
            copies.Add(id, copy);
            copy.ResourceName = original.ResourceName;
            copy.ResourceLocalToScene = original.ResourceLocalToScene;
            foreach (var key in original.GetMetaList())
            {
                var value = original.GetMeta(key);
                if (value.VariantType == Variant.Type.Dictionary)
                {
                    using var container = value.AsGodotDictionary();
                    using var cloned = container.Duplicate(true);
                    copy.SetMeta(key, cloned);
                }
                else if (value.VariantType == Variant.Type.Array)
                {
                    using var container = value.AsGodotArray();
                    using var cloned = container.Duplicate(true);
                    copy.SetMeta(key, cloned);
                }
                else copy.SetMeta(key, value);
            }
            switch (original, copy)
            {
                case (CompositingDocument s, CompositingDocument d):
                    d.version = s.version;
                    d.document_id = s.document_id;
                    d.title = s.title;
                    d.canvas_size = s.canvas_size;
                    d.pixel_aspect_ratio = s.pixel_aspect_ratio;
                    d.frame_rate = s.frame_rate;
                    d.duration = s.duration;
                    d.working_color_space = s.working_color_space;
                    d.input_color_settings = s.input_color_settings.Duplicate(true);
                    d.output_color_settings = s.output_color_settings.Duplicate(true);
                    d.layers = CopyItems(s.layers);
                    d.graphs = CopyItems(s.graphs);
                    d.active_graph_id = s.active_graph_id;
                    d.solo_layer_id = s.solo_layer_id;
                    d.media_references = s.media_references.Duplicate(true);
                    d.render_references = s.render_references.Duplicate(true);
                    d.masks = CopyItems(s.masks);
                    d.animation = s.animation.Duplicate(true);
                    d.processing_settings = s.processing_settings.Duplicate(true);
                    d.render_settings = s.render_settings.Duplicate(true);
                    d.cache_references = s.cache_references.Duplicate(true);
                    d.workspace_state = s.workspace_state.Duplicate(true);
                    break;
                case (CompositeLayer s, CompositeLayer d):
                    d.id = s.id;
                    d.name = s.name;
                    d.kind = s.kind;
                    d.parent_id = s.parent_id;
                    d.visible = s.visible;
                    d.locked = s.locked;
                    d.opacity = s.opacity;
                    d.blend_mode = s.blend_mode;
                    d.position = s.position;
                    d.rotation = s.rotation;
                    d.scale = s.scale;
                    d.anchor = s.anchor;
                    d.source_path = s.source_path;
                    d.source_image = s.source_image;
                    d.color = s.color;
                    d.mask_id = s.mask_id;
                    d.processing_graph_id = s.processing_graph_id;
                    d.start_time = s.start_time;
                    d.end_time = s.end_time;
                    d.source_time_offset = s.source_time_offset;
                    d.playback_speed = s.playback_speed;
                    d.effects = s.effects.Duplicate(true);
                    d.settings = s.settings.Duplicate(true);
                    d.children = CopyItems(s.children);
                    break;
                case (CompositeGraph s, CompositeGraph d):
                    d.id = s.id;
                    d.name = s.name;
                    d.nodes = CopyItems(s.nodes);
                    d.connections = CopyItems(s.connections);
                    d.comments = CopyItems(s.comments);
                    d.output_node = s.output_node;
                    d.group_source_path = s.group_source_path;
                    d.group_layer_names = s.group_layer_names.Duplicate(true);
                    d.group_owner_graph = s.group_owner_graph;
                    d.group_owner_node = s.group_owner_node;
                    break;
                case (CompositeGraphNode s, CompositeGraphNode d):
                    d.id = s.id;
                    d.kind = s.kind;
                    d.position = s.position;
                    d.settings = s.settings.Duplicate(true);
                    d.exposed = s.exposed;
                    d.parameter_tracks = s.parameter_tracks.Duplicate(true);
                    var raw = s.settings.GetValueOrDefault(CompositeLinkedGroup.Embedded, default(Variant));
                    if (raw.VariantType == Variant.Type.Object && raw.AsGodotObject() is CompositeGraph group)
                        d.settings[CompositeLinkedGroup.Embedded] = Copy(group);
                    break;
                case (CompositeGraphConnection s, CompositeGraphConnection d):
                    d.from_node = s.from_node;
                    d.from_port = s.from_port;
                    d.to_node = s.to_node;
                    d.to_port = s.to_port;
                    break;
                case (CompositeGraphComment s, CompositeGraphComment d):
                    d.id = s.id;
                    d.title = s.title;
                    d.tint = s.tint;
                    d.position = s.position;
                    d.members = (string[])s.members.Clone();
                    break;
            }
            return copy;
        }

        Godot.Collections.Array<T> CopyItems<[MustBeVariant] T>(Godot.Collections.Array<T> items) where T : Resource
        {
            var result = new Godot.Collections.Array<T>();
            foreach (var entry in items)
            {
                if (entry is CompositeLayer or CompositeGraph or CompositeGraphNode or CompositeGraphConnection or CompositeGraphComment)
                    result.Add((T)Copy(entry));
                else result.Add(entry);
            }
            return result;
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
