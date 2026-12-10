using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

public partial class EnvironmentSessionOperations
{
    private readonly ModelImport _import = new();
    private static Resource Component() => new KiwiModelComponent();
    private static Settings LoadParts(string path) => GD.Load<CSharpScript>("res://Workspaces/EnvironmentWorkspace/KiwiEnvironmentAssets.cs").Call("load_parts", path).AsGodotDictionary();
    // A placement point denotes the contact with the terrain, not the source
    // model's pivot. Use the same support calculation for the preview and the
    // committed transform, including offset and multipart source geometry.
    internal static Transform3D SurfacePlacement(Godot.Collections.Array parts, Vector3 point, Vector3 normal, bool align)
    {
        if(!normal.IsFinite()||normal.LengthSquared()<.000001f)normal=Vector3.Up;
        normal=normal.Normalized();
        var basis=align?new Basis(new Quaternion(Vector3.Up,normal)):Basis.Identity;
        float support=float.PositiveInfinity;
        foreach(var value in parts)
        {
            using var part=value.AsGodotDictionary();
            var mesh=part["mesh"].As<Mesh>();
            var transform=part["transform"].AsTransform3D();
            var box=mesh.GetAabb();
            for(int corner=0;corner<8;corner++)
            {
                var vertex=box.Position+box.Size*new Vector3(corner&1,(corner>>1)&1,(corner>>2)&1);
                support=Math.Min(support,(basis*(transform*vertex)).Dot(normal));
            }
        }
        if(!float.IsFinite(support))support=0;
        // Retain the snapped horizontal location for upright props on walkable
        // slopes; for walls or aligned props use the actual contact normal.
        Vector3 offset=!align&&normal.Y>.2f?Vector3.Up*(-support/normal.Y):normal*-support;
        return new Transform3D(basis,point+offset);
    }
    public string place_asset(RefCounted session, string path, Vector3 point, Vector3 normal, bool align)
    {
        var source = LoadParts(path); string error = source["error"].AsString(); if (error.Length > 0) return error; Aabb bounds = new(); bool first = true;
        foreach (var value in source["parts"].AsGodotArray())
        {
            var part = value.AsGodotDictionary(); Aabb box = part["mesh"].As<Mesh>().GetAabb(); var transform = part["transform"].AsTransform3D();
            for (int corner = 0; corner < 8; corner++) { Vector3 p = transform * (box.Position + box.Size * new Vector3(corner & 1, (corner >> 1) & 1, (corner >> 2) & 1)); if (first) { bounds = new Aabb(p, Vector3.Zero); first = false; } else bounds = bounds.Expand(p); }
        }
        Action(session, "Place environment asset", () =>
        {
            var item = Component(); item.Set("id", Guid.NewGuid().ToString("N")); item.Set("title", path.GetFile().GetBaseName()); using var box = new BoxMesh { Size = bounds.Size.Max(Vector3.One * .01f) }; var mesh = _meshes.from_mesh(box); var vertices = mesh.Get("vertices").AsVector3Array(); Vector3 center = bounds.GetCenter(); for (int i = 0; i < vertices.Length; i++) vertices[i] += center; mesh.Set("vertices", vertices); item.Set("mesh", mesh);
            item.Set("transform", SurfacePlacement(source["parts"].AsGodotArray(),point,normal,align)); var document = Doc(session); document.Get("components").AsGodotArray().Add(item); Dict(document, "component_settings")[item.Get("id")] = new Settings { ["kind"] = "asset", ["source"] = path, ["collision"] = false }; SelectOnly(session, item.Get("id").AsString());
        }); return "";
    }
    public string add_scatter(RefCounted session, string terrainId, string asset)
    {
        var terrain = Terrain(session, terrainId); if (terrain == null) return "Select a terrain first."; var source = LoadParts(asset); string error = source["error"].AsString(); if (error.Length > 0) return error;
        Action(session, "Add scatter layer", () =>
        {
            var document = Doc(session); var layer = document.Call("add_group", "Scatter · " + asset.GetFile().GetBaseName()).As<Resource>(); layer.Set("parent_id", terrainId); var settings = new KiwiEnvironmentScatter(); Vector2 dimensions = terrain.Get("dimensions").AsVector2();
            settings.Set("terrain_id", terrainId); settings.Get("palette").AsGodotArray().Add(new Settings { ["source"] = asset, ["weight"] = 1.0 }); settings.Set("region", new Rect2(-dimensions * .5f, dimensions)); settings.Set("density", .1);
            using var proxy = new BoxMesh { Size = new Vector3(dimensions.X, .1f, dimensions.Y) }; layer.Set("mesh", _meshes.from_mesh(proxy)); Dict(document, "component_settings")[layer.Get("id")] = new Settings { ["kind"] = "scatter", ["scatter"] = settings }; SelectOnly(session, layer.Get("id").AsString());
        }); return "";
    }
    public string promote_scatter(RefCounted session, string layerId, string identity, Settings placement)
    {
        var document = Doc(session); var layer = _documents.component(document, layerId); var scatter = Scatter(session, layerId); if (layer == null || scatter == null || placement.Count == 0) return "Choose a generated instance first.";
        using var overrides = Dict(scatter, "overrides");
        using var previous = Get(overrides, identity, new Settings()).AsGodotDictionary();
        if (Get(previous, "deleted", false).AsBool()) return "This generated instance is already suppressed.";
        int index = Get(placement, "palette", -1).AsInt32(); var palette = scatter.Get("palette").AsGodotArray(); if (index < 0 || index >= palette.Count) return "The instance source is no longer in the palette.";
        Variant asset = Get(palette[index].AsGodotDictionary(), "source", ""); var embedded = asset.VariantType == Variant.Type.Object ? asset.As<Resource>() : null; bool isDocument = embedded != null && ScriptType(embedded, "res://Workspaces/ModelWorkspace/model_document.gd"); var source = isDocument ? embedded : _import.load_document(asset.AsString());
        if (source == null || source.Get("components").AsGodotArray().Count == 0) return "The source model could not be opened.";
        Action(session, "Promote scatter instance", () =>
        {
            var parts = source.Get("components").AsGodotArray(); string title = isDocument ? parts[0].As<Resource>().Get("title").AsString() : asset.AsString().GetFile().GetBaseName(); var group = document.Call("add_group", "Editable · " + title).As<Resource>(); group.Set("transform", _documents.world_transform(document, layer) * placement["transform"].AsTransform3D()); var remap = new Settings();
            foreach (var value in parts) remap[value.As<Resource>().Get("id")] = Guid.NewGuid().ToString("N");
            foreach (var value in parts)
            {
                var part = value.As<Resource>(); var copy = _components.copy_component(part, false); copy.Set("id", remap[part.Get("id")]); copy.Set("parent_id", Get(remap, part.Get("parent_id"), group.Get("id"))); _remap.component(copy, remap); document.Get("components").AsGodotArray().Add(copy); Dict(document, "component_settings")[copy.Get("id")] = new Settings { ["kind"] = "asset", ["collision"] = scatter.Get("collisions") };
            }
            string groupId = group.Get("id").AsString();
            var metadata = Dict(document, "component_settings");
            using var groupSettings = Get(metadata, groupId, new Settings()).AsGodotDictionary();
            groupSettings["scatter_promotion"] = new Settings { ["layer_id"] = layerId, ["identity"] = identity,
                ["had_override"] = overrides.ContainsKey(identity), ["previous_override"] = previous.Duplicate(true),
                ["promoted_parts"] = remap.Values.Select(value => value.AsString()).ToArray() };
            metadata[groupId] = groupSettings;
            using var suppressed = previous.Duplicate(true);
            suppressed["deleted"] = true;
            suppressed["reserve_slot"] = true;
            suppressed["promotion_id"] = groupId;
            overrides[identity] = suppressed;
            scatter.Set("overrides", overrides);
            SelectOnly(session, groupId);
        }); return "";
    }

    public string finish_scatter_promotion(RefCounted session, string groupId, bool restore)
    {
        var document = Doc(session);
        var group = _documents.component(document, groupId);
        if (group == null || !_documents.editable_component(document, group)) return "Choose the editable scatter group.";
        using var metadata = Dict(document, "component_settings");
        using var options = Get(metadata, groupId, new Settings()).AsGodotDictionary();
        using var promotion = Get(options, "scatter_promotion", new Settings()).AsGodotDictionary();
        if (promotion.Count == 0) return "This group is independent.";
        string layerId = Get(promotion, "layer_id", "").AsString();
        string identity = Get(promotion, "identity", "").AsString();
        var scatter = Scatter(session, layerId);
        using var overrides = scatter == null ? new Settings() : Dict(scatter, "overrides");
        using var suppression = Get(overrides, identity, new Settings()).AsGodotDictionary();
        bool ownsSuppression = identity.Length > 0 && Get(suppression, "promotion_id", "").AsString() == groupId;
        if (restore && !ownsSuppression)
            return "The source instance is unavailable or its override changed. You can keep this group independent.";

        Action(session, restore ? "Restore generated scatter instance" : "Keep editable scatter group independent", () =>
        {
            if (!restore)
            {
                options.Remove("scatter_promotion");
                metadata[groupId] = options;
                if (ownsSuppression)
                {
                    suppression.Remove("promotion_id");
                    overrides[identity] = suppression;
                    scatter!.Set("overrides", overrides);
                }
                return;
            }
            if (Get(promotion, "had_override", false).AsBool())
                overrides[identity] = promotion["previous_override"];
            else overrides.Remove(identity);
            scatter!.Set("overrides", overrides);
            using var components = document.Get("components").AsGodotArray();
            using var retained = components.Duplicate();
            retained.Clear();
            var removed = new HashSet<string>(Get(promotion, "promoted_parts", Array.Empty<string>()).AsStringArray(), StringComparer.Ordinal) { groupId };
            var orphans = new List<(Resource Component, Transform3D World)>();
            foreach (var entry in components)
            {
                var item = entry.As<Resource>();
                string id = item.Get("id").AsString();
                if (removed.Contains(id)) metadata.Remove(id);
                else
                {
                    if (removed.Contains(item.Get("parent_id").AsString()))
                        orphans.Add((item, _documents.world_transform(document, item)));
                    retained.Add(item);
                }
            }
            foreach (var (component, world) in orphans)
            {
                component.Set("parent_id", "");
                component.Set("transform", world);
            }
            document.Set("components", retained);
            SelectOnly(session, layerId);
        });
        return "";
    }
}
