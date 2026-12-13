using Godot;
using System;
using System.Collections.Generic;

// Prepare the entire editable import before starting an undo transaction.
// Source textures remain referenced, rather than rasterizing every layer.
internal static class ImageDocumentImport
{
    internal sealed record Prepared(KiwiImageLayer Root, KiwiImageLayer[] Layers,
        KiwiLiveMaterialTemplate[] Materials, int Version);
    private const int LayerLimit = 256;

    internal static bool IsRasterPath(string path) => Godot.FileAccess.FileExists(path) &&
        path.GetExtension().ToLowerInvariant() is "png" or "jpg" or "jpeg" or "webp" or "bmp" or "tga" or "svg" or "hdr" or "exr";

    // Kiwi's editable image and Super Clipboard snapshots are text resources.
    // Use the existing header-only classifier; drag hover must not load textures.
    internal static bool IsDocumentPath(string path) =>
        path.GetExtension().Equals("tres", StringComparison.OrdinalIgnoreCase) &&
        Godot.FileAccess.FileExists(path) && FileOperations._get_tres_type(path) == nameof(KiwiImageDocument);

    internal static bool TryPrepare(KiwiImageDocument destination, KiwiImageDocument source,
        string label, Vector2 at, out Prepared? prepared, out string error)
    {
        prepared = null;
        error = "";
        var size = source.canvas_size;
        if (!at.IsFinite() || size.X <= 0 || size.Y <= 0 || size.X > 16384 || size.Y > 16384 ||
            destination.canvas_size.X <= 0 || destination.canvas_size.Y <= 0 ||
            source.layers.Count == 0 || source.layers.Count > LayerLimit || source.live_materials.Count > LayerLimit)
        { error = "The image document is empty, invalid or exceeds the editable import budget."; return false; }

        var originals = new Dictionary<string, KiwiImageLayer>(StringComparer.Ordinal);
        var layerIds = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var layer in source.layers)
        {
            if (layer == null || string.IsNullOrEmpty(layer.id) || !originals.TryAdd(layer.id, layer) ||
                !layer.position.IsFinite() || !layer.dimensions.IsFinite() ||
                layer.dimensions.X <= 0 || layer.dimensions.Y <= 0 || !double.IsFinite(layer.rotation))
            { error = "The source contains invalid layer IDs or geometry."; return false; }
            layerIds.Add(layer.id, ActorData.new_id());
        }
        foreach (var layer in source.layers)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal) { layer.id };
            string parent = layer.parent_id;
            while (parent.Length > 0)
            {
                if (!seen.Add(parent) || !originals.TryGetValue(parent, out var ancestor))
                { error = "The source contains a cyclic or missing layer parent."; return false; }
                parent = ancestor.parent_id;
            }
        }

        var templateIds = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var template in source.live_materials)
        {
            if (template == null || template.material == null || string.IsNullOrEmpty(template.id) ||
                !templateIds.TryAdd(template.id, ActorData.new_id()))
            { error = "The source contains an invalid live material."; return false; }
        }
        foreach (var layer in source.layers)
            foreach (var region in layer.live_paint)
                if (region == null || region.template_id.Length > 0 && !templateIds.ContainsKey(region.template_id))
                { error = "The source contains a missing live-material reference."; return false; }

        float fit = Math.Min(1, Math.Min((float)destination.canvas_size.X / size.X,
            (float)destination.canvas_size.Y / size.Y));
        var root = KiwiImageLayer.create("group", size);
        root.label = string.IsNullOrWhiteSpace(label) ? "Imported image" : label;
        root.position = at - (Vector2)size * .5f;
        root.set_linear_basis(new Transform2D(Vector2.Right * fit, Vector2.Down * fit, Vector2.Zero));

        var copies = new KiwiImageLayer[source.layers.Count + 1];
        copies[0] = root;
        for (int i = 0; i < source.layers.Count; i++)
        {
            var original = source.layers[i];
            var copy = original.copy_layer();
            copy.id = layerIds[original.id];
            copy.parent_id = original.parent_id.Length == 0 ? root.id : layerIds[original.parent_id];
            // Solo/isolation is a workspace-wide editing state, not a portable
            // layer visibility setting. Do not hide unrelated destination art.
            copy.isolated = false;
            foreach (var region in copy.live_paint)
            {
                region.id = ActorData.new_id();
                if (region.template_id.Length > 0) region.template_id = templateIds[region.template_id];
            }
            var p = copy.properties;
            // Old documents can retain a selection mask in document coordinates.
            // Keep the original sampling frame and canvas dimensions, even when
            // this imported group moves or is scaled in a different document.
            if (p.TryGetValue("values_selection", out var mask) && mask.VariantType != Variant.Type.Nil &&
                !p.GetValueOrDefault("values_selection_local", false).AsBool())
            {
                if (!p.ContainsKey("values_selection_frame"))
                {
                    p["values_selection_frame"] = source.world_transform(original);
                    p["values_selection_dimensions"] = original.dimensions;
                }
                if (!p.ContainsKey("values_selection_document_size"))
                    p["values_selection_document_size"] = (Vector2)size;
            }
            copies[i + 1] = copy;
        }
        var materials = new KiwiLiveMaterialTemplate[source.live_materials.Count];
        for (int i = 0; i < materials.Length; i++)
        {
            var original = source.live_materials[i];
            var copy = original.copy_template();
            copy.id = templateIds[original.id];
            materials[i] = copy;
        }
        prepared = new Prepared(root, copies, materials, Math.Max(source.version, materials.Length > 0 ? 2 : 1));
        return true;
    }
}
