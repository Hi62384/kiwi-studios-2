using Godot;
using System.Collections.Generic;

internal sealed class CompositeMaterialIds
{
    internal const string Layout = "material_id_rgb24";
    private readonly Dictionary<(GeometryInstance3D Geometry, int Surface), string> _keys = new();
    internal IReadOnlyDictionary<string, int> Identities { get; }

    internal CompositeMaterialIds(SubViewport viewport, IReadOnlyDictionary<string, string> authored)
    {
        foreach (var node in viewport.FindChildren("*", "GeometryInstance3D", true, false))
        {
            if (node is not GeometryInstance3D { Visible: true } geometry) continue;
            var runtime = CompositeObjectIds.ActorFor(geometry);
            if (runtime?.actor is not { } actor) continue;
            using var path = runtime.GetPathTo(geometry);
            string ownerSlot = $"slot:{actor.id}/{path}";
            if (geometry.MaterialOverride is { } overridden)
            {
                string? asset = ReferenceIdentity(actor);
                if (asset == null) authored.TryGetValue(actor.id, out asset);
                _keys[(geometry, -1)] = asset ?? Identity(overridden, ownerSlot);
            }
            else if (geometry is MeshInstance3D { Mesh: { } mesh } holder)
            {
                for (int surface = 0; surface < mesh.GetSurfaceCount(); surface++)
                    _keys[(geometry, surface)] = Identity(holder.GetActiveMaterial(surface), $"{ownerSlot}/{surface}");
            }
            else _keys[(geometry, -1)] = ownerSlot;
        }
        Identities = CompositeObjectIds.Palette(_keys.Values);
    }

    internal static Dictionary<string, string> AuthoredMaterials(IEnumerable<ActorData> actors)
    {
        var entries = new Dictionary<string, string>(System.StringComparer.Ordinal);
        foreach (var actor in actors)
            if (ReferenceIdentity(actor) is { } key) entries[actor.id] = key;
        return entries;
    }

    private static string? ReferenceIdentity(ActorData actor)
    {
        var value = actor.get_value("material");
        if (value.VariantType != Variant.Type.Object || value.AsGodotObject() is not ActorObjectReference reference) return null;
        if (reference.source == ActorObjectReference.Source.ASSET && reference.asset_id.Length > 0)
            return "asset:" + reference.asset_id;
        return reference.embedded is { ResourcePath.Length: > 0 } embedded ? "embedded:" + embedded.ResourcePath : null;
    }

    private static string Identity(Material? material, string slot) =>
        material == null ? "default" : material.ResourcePath.Length != 0 ? "resource:" + material.ResourcePath : slot;

    internal int ForSurface(GeometryInstance3D geometry, int surface) =>
        _keys.TryGetValue((geometry, surface), out var key) && Identities.TryGetValue(key, out int id) ? id : 0;
}
