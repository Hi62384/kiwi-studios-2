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
            // Construct the native C# resource explicitly. Godot's native
            // DuplicateDeep can invoke script setters through an uninitialized
            // CSharpInstanceBridge handle when scripts are created/released
            // during workspace transitions. Copy managed authored containers
            // but keep immutable media and external resource references shared.
            Resource copy = original switch
            {
                CompositingDocument value0 => new CompositingDocument
                {
                    version = value0.version,
                    document_id = value0.document_id,
                    title = value0.title,
                    canvas_size = value0.canvas_size,
                    pixel_aspect_ratio = value0.pixel_aspect_ratio,
                    frame_rate = value0.frame_rate,
                    duration = value0.duration,
                    working_color_space = value0.working_color_space,
                    input_color_settings = value0.input_color_settings.Duplicate(true),
                    output_color_settings = value0.output_color_settings.Duplicate(true),
                    layers = value0.layers.Duplicate(true),
                    graphs = value0.graphs.Duplicate(true),
                    active_graph_id = value0.active_graph_id,
                    solo_layer_id = value0.solo_layer_id,
                    media_references = value0.media_references.Duplicate(true),
                    render_references = value0.render_references.Duplicate(true),
                    masks = value0.masks.Duplicate(true),
                    animation = value0.animation.Duplicate(true),
                    processing_settings = value0.processing_settings.Duplicate(true),
                    render_settings = value0.render_settings.Duplicate(true),
                    cache_references = value0.cache_references.Duplicate(true),
                    workspace_state = value0.workspace_state.Duplicate(true),
                },
                CompositeLayer value1 => new CompositeLayer
                {
                    id = value1.id,
                    name = value1.name,
                    kind = value1.kind,
                    parent_id = value1.parent_id,
                    visible = value1.visible,
                    locked = value1.locked,
                    opacity = value1.opacity,
                    blend_mode = value1.blend_mode,
                    position = value1.position,
                    rotation = value1.rotation,
                    scale = value1.scale,
                    anchor = value1.anchor,
                    source_path = value1.source_path,
                    source_image = value1.source_image,
                    color = value1.color,
                    mask_id = value1.mask_id,
                    processing_graph_id = value1.processing_graph_id,
                    start_time = value1.start_time,
                    end_time = value1.end_time,
                    source_time_offset = value1.source_time_offset,
                    playback_speed = value1.playback_speed,
                    effects = value1.effects.Duplicate(true),
                    settings = value1.settings.Duplicate(true),
                    children = value1.children.Duplicate(true),
                },
                CompositeGraph value2 => new CompositeGraph
                {
                    id = value2.id,
                    name = value2.name,
                    nodes = value2.nodes.Duplicate(true),
                    connections = value2.connections.Duplicate(true),
                    comments = value2.comments.Duplicate(true),
                    output_node = value2.output_node,
                    group_source_path = value2.group_source_path,
                    group_layer_names = value2.group_layer_names.Duplicate(true),
                    group_owner_graph = value2.group_owner_graph,
                    group_owner_node = value2.group_owner_node,
                },
                CompositeGraphNode value3 => new CompositeGraphNode
                {
                    id = value3.id,
                    kind = value3.kind,
                    position = value3.position,
                    settings = value3.settings.Duplicate(true),
                    exposed = value3.exposed,
                    parameter_tracks = value3.parameter_tracks.Duplicate(true),
                },
                CompositeGraphConnection value4 => new CompositeGraphConnection
                {
                    from_node = value4.from_node,
                    from_port = value4.from_port,
                    to_node = value4.to_node,
                    to_port = value4.to_port,
                },
                CompositeGraphComment value5 => new CompositeGraphComment
                {
                    id = value5.id,
                    title = value5.title,
                    tint = value5.tint,
                    position = value5.position,
                    members = (string[])value5.members.Clone(),
                },
                _ => original.DuplicateDeep(Resource.DeepDuplicateMode.None)
            };
            copy.ResourceName = original.ResourceName;
            copy.ResourceLocalToScene = original.ResourceLocalToScene;
            foreach (var key in original.GetMetaList())
            {
                var value = original.GetMeta(key);
                copy.SetMeta(key, value.VariantType switch
                {
                    Variant.Type.Array => Variant.From(value.AsGodotArray().Duplicate(true)),
                    Variant.Type.Dictionary => Variant.From(value.AsGodotDictionary().Duplicate(true)),
                    _ => value
                });
            }
            copies.Add(id, copy);
            switch (copy)
            {
                case CompositingDocument composition:
                    OwnItems(composition.layers);
                    OwnItems(composition.graphs);
                    OwnItems(composition.masks);
                    break;
                case CompositeLayer layer:
                    OwnItems(layer.children);
                    break;
                case CompositeGraph graph:
                    OwnItems(graph.nodes);
                    OwnItems(graph.connections);
                    for (int index = 0; index < graph.comments.Count; index++)
                        graph.comments[index] = (CompositeGraphComment)Copy(graph.comments[index]);
                    break;
                case CompositeGraphNode node:
                    var raw = node.settings.GetValueOrDefault(CompositeLinkedGroup.Embedded, default(Variant));
                    if (raw.VariantType == Variant.Type.Object && raw.AsGodotObject() is CompositeGraph group)
                        node.settings[CompositeLinkedGroup.Embedded] = Copy(group);
                    break;
            }
            return copy;
        }

        void OwnItems(Godot.Collections.Array<Resource> items)
        {
            for (int index = 0; index < items.Count; index++)
            {
                var entry = items[index];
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
