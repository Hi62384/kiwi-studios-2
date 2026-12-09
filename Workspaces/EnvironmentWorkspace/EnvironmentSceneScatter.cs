using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

internal static class EnvironmentSceneScatter
{
    internal const string RecordsKey = "environment_scatter_promotions";

    internal static Settings Records(ActorData? actor) =>
        actor != null && actor.values.TryGetValue(new StringName(RecordsKey), out var records) ? records.AsGodotDictionary() : new Settings();

    internal static long Signature(ActorData? actor)
    {
        if (actor == null || !actor.values.TryGetValue(new StringName(RecordsKey), out var records)) return 0;
        using var entries = records.AsGodotDictionary();
        return entries.Count == 0 ? 0 : unchecked((long)GD.Hash(records));
    }

    private static KiwiEnvironmentScatter? Rules(KiwiEnvironmentDocument source, string layer)
    {
        if (!source.component_settings.TryGetValue(layer, out var value)) return null;
        using var metadata = value.AsGodotDictionary();
        return metadata.GetValueOrDefault("scatter", default(Variant)).As<KiwiEnvironmentScatter>();
    }

    internal static bool SameSource(string first, string second)
    {
        if (first.Length == 0 || second.Length == 0) return false;
        if (string.Equals(first, second, ProjectAssetReference.Comparison)) return true;
        string root = ProjectAssetReference.Root();
        string Resolve(string path)
        {
            if (path.StartsWith("uid://", StringComparison.Ordinal))
            {
                long id = ResourceUid.TextToId(path);
                if (ResourceUid.HasId(id)) path = ResourceUid.GetIdPath(id);
            }
            return ProjectAssetReference.Resolve(path, root);
        }
        string a = Resolve(first);
        string b = Resolve(second);
        return a.Length > 0 && b.Length > 0 && string.Equals(a, b, ProjectAssetReference.Comparison);
    }

    internal static void RemapPromotions(ActorData actor, Settings actorIds, bool clearExternal)
    {
        using var records = Records(actor);
        if (records.Count == 0) return;
        using var remapped = new Settings();
        foreach (var entry in records)
        {
            if (!actorIds.TryGetValue(entry.Key, out var replacement))
            {
                if (clearExternal) continue;
                replacement = entry.Key;
            }
            using var source = entry.Value.AsGodotDictionary();
            using var mapped = source.Duplicate();
            string branch = source.GetValueOrDefault("branch", "").AsString();
            if (branch.Length > 0)
                mapped["branch"] = actorIds.GetValueOrDefault(branch, clearExternal ? replacement : Variant.From(branch));
            remapped[replacement] = mapped;
        }
        actor.values[new StringName(RecordsKey)] = remapped;
    }

    internal static KiwiEnvironmentDocument SuppressedSource(KiwiEnvironmentDocument source, ActorData? instance, string path)
    {
        using var records = Records(instance);
        if (records.Count == 0) return source;
        KiwiEnvironmentDocument? copy = null;
        var edited = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in records.Values)
        {
            using var record = entry.AsGodotDictionary();
            string layer = record.GetValueOrDefault("layer_id", "").AsString();
            string identity = record.GetValueOrDefault("identity", "").AsString();
            bool asset = record.GetValueOrDefault("authored_asset", false).AsBool();
            if (!SameSource(path, record.GetValueOrDefault("source_path", "").AsString())) continue;
            if (asset)
            {
                if (source.component_kind(layer) != "asset" || !source.components.Any(item => item.id == layer)) continue;
            }
            else if (identity.Length == 0 || Rules(source, layer) == null) continue;
            if (copy == null)
            {
                copy = (KiwiEnvironmentDocument)source.Duplicate(false);
                copy.component_settings = source.component_settings.Duplicate();
            }
            if (asset)
            {
                using var original = copy.component_settings.GetValueOrDefault(layer, new Settings()).AsGodotDictionary();
                using var metadata = original.Duplicate();
                metadata["collision"] = false;
                metadata["scene_promoted"] = true;
                copy.component_settings[layer] = metadata;
                continue;
            }
            if (Rules(copy, layer) is not { } scatter) continue;
            if (edited.Add(layer))
            {
                using var original = copy.component_settings[layer].AsGodotDictionary();
                using var metadata = original.Duplicate();
                var independent = (KiwiEnvironmentScatter)scatter.Duplicate(false);
                independent.overrides = scatter.overrides.Duplicate();
                metadata["scatter"] = independent;
                copy.component_settings[layer] = metadata;
                scatter = independent;
            }
            using var previous = scatter.overrides.GetValueOrDefault(identity, new Settings()).AsGodotDictionary();
            using var suppressed = previous.Duplicate();
            suppressed["deleted"] = true;
            suppressed["reserve_slot"] = true;
            scatter.overrides[identity] = suppressed;
        }
        return copy ?? source;
    }

    internal static bool FindAsset(EnvironmentActorRuntime runtime, string id, out Node3D? node)
    {
        node = null;
        if (!GodotObject.IsInstanceValid(runtime) || runtime.IsQueuedForDeletion() ||
            runtime.source_document is not { } source || runtime.content == null || source.component_kind(id) != "asset")
            return false;
        using var nodes = runtime.content.Get("nodes").AsGodotDictionary();
        node = nodes.GetValueOrDefault(id, default(Variant)).As<Node3D>();
        return GodotObject.IsInstanceValid(node) && node!.IsVisibleInTree() &&
            node.GetChildren().OfType<MeshInstance3D>().Any(mesh => mesh.Mesh != null && mesh.Skin == null && mesh.IsVisibleInTree());
    }

    internal static string PromoteAsset(ActorTimeline timeline, ActorRegistry registry, ActorData parent,
        EnvironmentActorRuntime runtime, string id, bool rigid)
    {
        if (!timeline.actors.Contains(parent) || runtime.source_document is not { } source ||
            runtime.content == null || !SameSource(parent.get_value("environment_path", "").AsString(), runtime.source_path) ||
            !FindAsset(runtime, id, out var node))
            return "Choose a visible, prepared environment component.";
        var item = source.components.FirstOrDefault(component => component.id == id);
        if (item == null) return "The component changed. Reopen the picker.";
        var rootPose = runtime.content.GlobalTransform;
        if (!rootPose.IsFinite() || Math.Abs(rootPose.Basis.Determinant()) < 1e-10f)
            return "The environment needs a valid transform before promoting a component.";
        if (!node!.GlobalTransform.IsFinite() || Math.Abs(node.GlobalTransform.Basis.Determinant()) < 1e-10f)
            return "The component needs a valid transform before it can be promoted.";
        var packed = PackAsset(node!);
        if (packed == null) return "The selected component could not be made into a scene actor.";
        using var metadata = source.component_settings.GetValueOrDefault(id, new Settings()).AsGodotDictionary();
        using var record = new Settings { ["layer_id"] = id, ["authored_asset"] = true };
        return Insert(timeline, registry, parent, runtime, packed,
            rootPose.AffineInverse() * node!.GlobalTransform, item.title,
            rigid, metadata.GetValueOrDefault("collision", false).AsBool(), record);
    }

    private static PackedScene? PackAsset(Node3D node)
    {
        var root = new Node3D();
        try
        {
            foreach (var visual in node.GetChildren().OfType<MeshInstance3D>())
            {
                if (visual.Mesh is not { } mesh || visual.Skin != null) continue;
                var part = new MeshInstance3D
                {
                    Name = visual.Name, Mesh = mesh, Transform = visual.Transform, MaterialOverride = visual.MaterialOverride,
                    MaterialOverlay = visual.MaterialOverlay, CastShadow = visual.CastShadow, Visible = visual.Visible,
                    Layers = visual.Layers, Transparency = visual.Transparency, LodBias = visual.LodBias,
                    VisibilityRangeBegin = visual.VisibilityRangeBegin, VisibilityRangeBeginMargin = visual.VisibilityRangeBeginMargin,
                    VisibilityRangeEnd = visual.VisibilityRangeEnd, VisibilityRangeEndMargin = visual.VisibilityRangeEndMargin,
                    VisibilityRangeFadeMode = visual.VisibilityRangeFadeMode
                };
                for (int surface = 0; surface < mesh.GetSurfaceCount(); surface++)
                    part.SetSurfaceOverrideMaterial(surface, visual.GetSurfaceOverrideMaterial(surface));
                root.AddChild(part, true);
                part.Owner = root;
            }
            var packed = new PackedScene();
            if (root.GetChildCount() > 0 && packed.Pack(root) == Error.Ok) return packed;
            packed.Dispose();
            return null;
        }
        finally { root.Free(); }
    }

    internal static string PromoteBranch(ActorTimeline timeline, ActorRegistry registry, ActorData parent,
        EnvironmentActorRuntime runtime, string id, bool rigidLeaves)
    {
        if (!timeline.actors.Contains(parent) || runtime.source_document is not { } source ||
            runtime.content == null || !SameSource(parent.get_value("environment_path", "").AsString(), runtime.source_path) ||
            source.component_kind(id) != "group" && !FindAsset(runtime, id, out _))
            return "Choose a visible group or prepared mesh component.";
        var parentClip = timeline.clip_for_actor_id(parent.id);
        var points = registry.get_definition("point_3d");
        var meshes = registry.get_definition("basic_mesh");
        if (parentClip == null || points == null || meshes == null) return "The environment has no editable clip.";
        var components = source.components.ToDictionary(component => component.id, StringComparer.Ordinal);
        var visuals = new Dictionary<string, Node3D>(StringComparer.Ordinal);
        var included = new HashSet<string>(StringComparer.Ordinal) { id };
        foreach (var component in source.components)
        {
            if (!FindAsset(runtime, component.id, out var visual)) continue;
            var path = new HashSet<string>(StringComparer.Ordinal);
            var current = component;
            while (path.Add(current.id) && current.id != id &&
                components.TryGetValue(current.parent_id, out var ancestor) &&
                source.component_kind(ancestor.id) is "group" or "asset")
                current = ancestor;
            if (current.id != id) continue;
            visuals[component.id] = visual!;
            included.UnionWith(path);
            if (included.Count > 256) return "Promote a smaller branch of up to 256 components.";
        }
        if (visuals.Count == 0) return "The branch has no prepared meshes.";
        using var nodes = runtime.content.Get("nodes").AsGodotDictionary();
        var poses = new Dictionary<string, Transform3D>(StringComparer.Ordinal);
        foreach (string key in included)
        {
            if (nodes.GetValueOrDefault(key, default(Variant)).As<Node3D>() is not { } node ||
                !GodotObject.IsInstanceValid(node) || !node.IsVisibleInTree() || !node.GlobalTransform.IsFinite() ||
                Math.Abs(node.GlobalTransform.Basis.Determinant()) < 1e-10f)
                return "Every promoted component needs a valid transform.";
            poses[key] = node.GlobalTransform;
        }
        var rootPose = runtime.content.GlobalTransform;
        if (!rootPose.IsFinite() || Math.Abs(rootPose.Basis.Determinant()) < 1e-10f)
            return "The environment needs a valid transform.";

        var assets = new Dictionary<string, PackedScene>(StringComparer.Ordinal);
        foreach (var entry in visuals)
        {
            if (PackAsset(entry.Value) is not { } asset)
            {
                foreach (var packed in assets.Values) packed.Dispose();
                return "A mesh component could not be copied. The branch was left in place.";
            }
            assets.Add(entry.Key, asset);
        }
        var actorIds = included.ToDictionary(key => key, _ => ActorData.new_id(), StringComparer.Ordinal);
        string branch = actorIds[id];
        var parents = new HashSet<string>(source.components.Where(component => included.Contains(component.id) &&
            component.id != id).Select(component => component.parent_id), StringComparer.Ordinal);
        using var records = Records(parent);
        using var edited = records.Duplicate();
        using var before = timeline.media_snapshot();
        int nextLayer = NextLayer(timeline);
        ActorClip? selected = null;
        foreach (var item in source.components)
        {
            if (!included.Contains(item.id)) continue;
            bool isRoot = item.id == id;
            var pose = (isRoot ? rootPose : poses[item.parent_id]).AffineInverse() * poses[item.id];
            assets.TryGetValue(item.id, out var packed);
            using var metadata = source.component_settings.GetValueOrDefault(item.id, new Settings()).AsGodotDictionary();
            using var promotion = new Settings { ["layer_id"] = item.id, ["authored_asset"] = packed != null, ["branch"] = branch };
            bool hasChildren = parents.Contains(item.id);
            bool dynamicLeaf = rigidLeaves && packed != null && !hasChildren;
            var actor = CreatePromotedActor(packed != null ? meshes : points, parent, runtime, packed, pose, item.title,
                dynamicLeaf, metadata.GetValueOrDefault("collision", false).AsBool(), promotion);
            actor.id = actorIds[item.id];
            actor.parent_id = isRoot ? parent.id : actorIds[item.parent_id];
            if (hasChildren)
            {
                actor.link_timeline_children = true;
                actor.show_timeline_children = false;
            }
            var clip = PromotionClip(actor, parentClip, nextLayer++);
            timeline.actors.Add(actor);
            timeline.clips.Add(clip);
            edited[actor.id] = promotion;
            if (isRoot) selected = clip;
        }
        parent.values[new StringName(RecordsKey)] = edited;
        if (selected != null) timeline.select(selected.id, false);
        timeline.commit_media(before, "Promote environment component branch");
        return "";
    }

    internal static bool FindScatter(EnvironmentActorRuntime runtime, string layer, out Node3D? node, out KiwiEnvironmentScatter? rules)
    {
        node = null;
        rules = null;
        if (!GodotObject.IsInstanceValid(runtime) || runtime.IsQueuedForDeletion()) return false;
        rules = runtime.source_document is { } source ? Rules(source, layer) : null;
        if (rules == null || runtime.content == null) return false;
        using var nodes = runtime.content.Get("nodes").AsGodotDictionary();
        node = nodes.GetValueOrDefault(layer, default(Variant)).As<Node3D>();
        return GodotObject.IsInstanceValid(node) && node!.IsVisibleInTree() && node.HasMeta("scatter_result");
    }

    private static (PackedScene? Scene, string Error) PackInstance(Variant source)
    {
        using var asset = KiwiEnvironmentAssets.load_scatter_parts(source);
        string error = asset.GetValueOrDefault("error", "").AsString();
        if (error.Length > 0) return (null, error);
        using var parts = asset["parts"].AsGodotArray();
        if (parts.Count == 0) return (null, "The selected instance has no mesh.");
        var root = new Node3D();
        try
        {
            foreach (var entry in parts)
            {
                using var part = entry.AsGodotDictionary();
                if (part["mesh"].As<Mesh>() is not { } mesh) continue;
                var child = new MeshInstance3D { Mesh = mesh, Transform = part["transform"].AsTransform3D() };
                root.AddChild(child);
                child.Owner = root;
            }
            var packed = new PackedScene();
            if (root.GetChildCount() > 0 && packed.Pack(root) == Error.Ok) return (packed, "");
            packed.Dispose();
            return (null, "The selected mesh could not be made into a scene actor.");
        }
        finally { root.Free(); }
    }

    internal static string Promote(ActorTimeline timeline, ActorRegistry registry, ActorData parent,
        EnvironmentActorRuntime runtime, string layer, string identity, bool rigid)
    {
        if (!timeline.actors.Contains(parent) || runtime.source_document == null || runtime.content == null ||
            !SameSource(parent.get_value("environment_path", "").AsString(), runtime.source_path) ||
            !FindScatter(runtime, layer, out var node, out var rules))
            return "Choose an active environment with prepared scatter.";
        using var records = Records(parent);
        foreach (var record in records.Values)
        {
            using var entry = record.AsGodotDictionary();
            if (entry.GetValueOrDefault("layer_id", "").AsString() == layer && entry.GetValueOrDefault("identity", "").AsString() == identity &&
                SameSource(entry.GetValueOrDefault("source_path", "").AsString(), runtime.source_path))
                return "This instance has already been promoted.";
        }
        using var result = node!.GetMeta("scatter_result").AsGodotDictionary();
        using var placements = result.GetValueOrDefault("placements", new Settings()).AsGodotDictionary();
        if (!placements.TryGetValue(identity, out var row)) return "The instance changed. Reopen the picker.";
        using var placement = row.AsGodotDictionary();
        int paletteIndex = placement.GetValueOrDefault("palette", -1).AsInt32();
        var palette = rules!.palette;
        if (paletteIndex < 0 || paletteIndex >= palette.Count) return "The instance source is no longer available.";
        using var paletteEntry = palette[paletteIndex].AsGodotDictionary();
        var rootPose = runtime.content.GlobalTransform;
        if (!rootPose.IsFinite() || Math.Abs(rootPose.Basis.Determinant()) < 1e-10f)
            return "The environment needs a valid transform before promoting an instance.";
        var source = paletteEntry.GetValueOrDefault("source", default(Variant));
        var (packed, error) = PackInstance(source);
        if (packed == null) return error;
        Transform3D pose = rootPose.AffineInverse() * node.GlobalTransform * placement["transform"].AsTransform3D();
        string name = source.VariantType == Variant.Type.String ? source.AsString().GetFile().GetBaseName() : "Scatter instance";
        if (name.Length == 0) name = "Scatter instance";
        using var promotion = new Settings { ["layer_id"] = layer, ["identity"] = identity };
        return Insert(timeline, registry, parent, runtime, packed, pose, name, rigid, rules.collisions, promotion);
    }

    private static string Insert(ActorTimeline timeline, ActorRegistry registry, ActorData parent, EnvironmentActorRuntime runtime,
        PackedScene packed, Transform3D pose, string name, bool rigid, bool collision, Settings promotion)
    {
        var parentClip = timeline.clip_for_actor_id(parent.id);
        var definition = registry.get_definition("basic_mesh");
        if (parentClip == null || definition == null || !pose.IsFinite() || Math.Abs(pose.Basis.Determinant()) < 1e-10f)
        {
            packed.Dispose();
            return "The selected environment has no editable clip or valid component transform.";
        }
        var actor = CreatePromotedActor(definition, parent, runtime, packed, pose, name, rigid, collision, promotion);
        var clip = PromotionClip(actor, parentClip, NextLayer(timeline));
        using var before = timeline.media_snapshot();
        using var records = Records(parent);
        using var changed = records.Duplicate();
        changed[actor.id] = promotion;
        parent.values[new StringName(RecordsKey)] = changed;
        timeline.actors.Add(actor);
        timeline.clips.Add(clip);
        timeline.select(clip.id, false);
        timeline.commit_media(before, "Promote environment component to scene actor");
        return "";
    }

    private static ActorData CreatePromotedActor(Resource definition, ActorData parent, EnvironmentActorRuntime runtime,
        PackedScene? packed, Transform3D pose, string name, bool rigid, bool collision, Settings promotion)
    {
        var rotation = new Basis(pose.Basis.GetRotationQuaternion()).GetEuler();
        var scale = pose.Basis.Scale;
        var baseline = Basis.FromEuler(rotation) * Basis.FromScale(scale);
        var residual = baseline.Inverse() * pose.Basis;
        using var physics = KiwiPhysicsSettings.defaults();
        physics["enabled"] = rigid || collision;
        physics["body_mode"] = rigid ? 0 : 1;
        physics["shape"] = rigid ? 5 : 6;
        using var properties = new Settings
        {
            [new StringName("position")] = pose.Origin,
            [new StringName("rotation")] = rotation * (180 / Mathf.Pi),
            [new StringName("scale")] = scale,
            [new StringName("physics")] = physics
        };
        if (packed != null) properties[new StringName("mesh_path")] = packed;
        using var definitions = new ActorDefinitionOperations();
        var actor = (ActorData)definitions.create_actor(definition, properties);
        if (packed != null)
        {
            actor.values[new StringName("mesh_path")] = packed;
            actor.values[new StringName("physics")] = physics;
        }
        if (!residual.IsEqualApprox(Basis.Identity)) actor.values[new StringName("model_basis_residual")] = residual;
        actor.values[new StringName("environment_component_source")] = new Settings
        {
            ["path"] = runtime.source_path,
            ["component"] = promotion.GetValueOrDefault("layer_id", "").AsString(),
            ["candidate"] = promotion.GetValueOrDefault("identity", "").AsString()
        };
        actor.display_name = name;
        actor.section_id = parent.section_id;
        actor.parent_id = parent.id;
        promotion["name"] = name;
        promotion["source_path"] = runtime.source_path;
        return actor;
    }

    private static int NextLayer(ActorTimeline timeline) => timeline.clips.Select(item => item.layer).DefaultIfEmpty(0).Max() + 1;

    private static ActorClip PromotionClip(ActorData actor, ActorClip parentClip, int layer) =>
        new()
        {
            id = ActorData.new_id(), actor_id = actor.id, start_time = parentClip.start_time, duration = parentClip.duration,
            layer = layer
        };

    internal static string Restore(ActorTimeline timeline, ActorData parent, string actorId, EnvironmentActorRuntime? runtime)
    {
        using var records = Records(parent);
        if (!timeline.actors.Contains(parent) || !records.TryGetValue(actorId, out var entry)) return "The promotion is no longer present.";
        using var source = entry.AsGodotDictionary();
        string currentPath = parent.get_value("environment_path", "").AsString();
        string sourcePath = source.GetValueOrDefault("source_path", "").AsString();
        if (!SameSource(currentPath, sourcePath))
            return "This object came from a different environment. Reopen the original environment before restoring it.";
        if (!GodotObject.IsInstanceValid(runtime) || runtime!.source_document is not { } document ||
            !SameSource(currentPath, runtime.source_path))
            return "Move the playhead into the environment clip and wait for its source to load before restoring.";
        string branch = source.GetValueOrDefault("branch", "").AsString();
        var members = new HashSet<string>(StringComparer.Ordinal) { actorId };
        if (branch.Length > 0)
            foreach (var record in records)
            {
                using var data = record.Value.AsGodotDictionary();
                if (data.GetValueOrDefault("branch", "").AsString() == branch)
                {
                    if (!SameSource(currentPath, data.GetValueOrDefault("source_path", "").AsString()))
                        return "The promoted branch contains objects from a different environment; restore them separately.";
                    members.Add(record.Key.AsString());
                }
            }
        foreach (string member in members)
        {
            using var record = records[member].AsGodotDictionary();
            string layer = record.GetValueOrDefault("layer_id", "").AsString();
            bool asset = record.GetValueOrDefault("authored_asset", false).AsBool();
            // Group rows are hierarchy placeholders; only asset and scatter
            // records need a source object that can actually be restored.
            if (asset && (document.component_kind(layer) != "asset" || !document.components.Any(item => item.id == layer)) ||
                !asset && record.GetValueOrDefault("identity", "").AsString().Length > 0 && Rules(document, layer) == null)
                return "The original component no longer exists in the environment. Keep the promoted actor or restore the source first.";
            string identity = record.GetValueOrDefault("identity", "").AsString();
            if (!asset && identity.Length > 0)
            {
                if (runtime.content is not { } content)
                    return "Wait for the environment scatter to finish loading before restoring.";
                using var jobs = content.Get("scatter_jobs").AsGodotDictionary();
                using var nodes = content.Get("nodes").AsGodotDictionary();
                if (jobs.ContainsKey(layer) || !nodes.TryGetValue(layer, out var rawNode) ||
                    rawNode.AsGodotObject() is not Node node || !GodotObject.IsInstanceValid(node) ||
                    !node.HasMeta("scatter_result"))
                    return "Wait for the environment scatter to finish updating before restoring.";
                var rules = Rules(document, layer)!;
                var terrain = document.terrain(rules.terrain_id);
                if (terrain == null || node.GetMeta("scatter_result_rules_key", -1L).AsInt64() != rules.signature() ||
                    node.GetMeta("scatter_result_terrain_key", -1L).AsInt64() != terrain.Call("signature").AsInt64())
                    return "Wait for the updated scatter to finish generating before restoring.";
                using var result = node.GetMeta("scatter_result").AsGodotDictionary();
                if (!result.TryGetValue("reserved_ids", out var reserved))
                    return "The environment scatter needs to be regenerated before restoring.";
                using var ids = reserved.AsGodotArray();
                if (!ids.Contains(identity))
                    return "This scatter candidate no longer exists under the current generator settings. Keep the promoted actor or restore the original settings first.";
            }
        }
        foreach (var actor in timeline.actors)
            if (members.Contains(actor.id) ? actor.parent_id != parent.id && !members.Contains(actor.parent_id)
                : members.Contains(actor.parent_id))
                return "Keep the promoted actors under their environment and detach any added children before restoring.";
        using var before = timeline.media_snapshot();
        using var changed = records.Duplicate();
        foreach (string member in members) changed.Remove(member);
        parent.values[new StringName(RecordsKey)] = changed;
        for (int index = timeline.actors.Count - 1; index >= 0; index--)
        {
            var actor = timeline.actors[index];
            if (!members.Contains(actor.id)) continue;
            var clip = timeline.clip_for_actor_id(actor.id);
            if (clip != null) timeline.clips.Remove(clip);
            timeline.actors.Remove(actor);
        }
        if (timeline.clip_for_actor_id(parent.id) is { } sourceClip) timeline.select(sourceClip.id, false);
        timeline.commit_media(before, "Restore environment component");
        return "";
    }
}
