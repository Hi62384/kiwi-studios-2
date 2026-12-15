using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

// An on-demand, bounded audit of authored preset dependencies. The audit
// performs path/header existence checks, not scene simulation or texture
// loading. Replacements are applied only to an editable copy of a preset.
internal static class ParticlePresetDependencies
{
    internal const int MaximumReferences = 256;
    internal enum Kind { Texture, SpriteSheet, TrailMaterial, Graph, Appearance, Mesh, SceneActor, ShaderMaterial, EventResource }
    internal enum State { Available, Embedded, External, Missing, SceneUnbound }
    internal readonly record struct Reference(Kind Type, string Path, string Location, State Status)
    {
        internal bool Relinkable => Type != Kind.SceneActor && Status != State.Embedded;
    }
    internal sealed record Report(Reference[] References, bool Truncated)
    {
        internal int Warnings => References.Count(item => item.Status is State.External or State.Missing or State.SceneUnbound);
    }

    private static readonly (string Field, Kind Type)[] Fields =
    {
        ("sprite_sheet", Kind.SpriteSheet), ("trail_texture", Kind.Texture),
        ("trail_material", Kind.TrailMaterial), ("dissolve_mask", Kind.Texture),
        (ParticleCustomMaterial.HeadField, Kind.ShaderMaterial), (ParticleCustomMaterial.TrailField, Kind.ShaderMaterial),
        (ParticleAppearanceLinks.PathField, Kind.Appearance), ("emission_mesh", Kind.Mesh),
        ("emission_actor", Kind.SceneActor), ("bolt_start_actor", Kind.SceneActor),
        ("bolt_end_actor", Kind.SceneActor), ("cpu_fog_actor", Kind.SceneActor),
        ("cpu_fluid_actor", Kind.SceneActor), ("cpu_powder_actor", Kind.SceneActor),
        ("cpu_deformable_actor", Kind.SceneActor)
    };

    internal static string NativeType(Kind type) => type switch
    {
        Kind.Texture => nameof(Texture2D), Kind.SpriteSheet => nameof(KiwiSpriteSheet),
        Kind.TrailMaterial => nameof(StandardMaterial3D), Kind.ShaderMaterial => nameof(ShaderMaterial), Kind.Graph => nameof(ParticleEventGraphAsset),
        Kind.Appearance => nameof(ParticleEmitterPreset), Kind.Mesh => nameof(Mesh), _ => ""
    };

    internal static string[] Extensions(Kind type) => type switch
    {
        Kind.Texture => new[] { "png", "jpg", "jpeg", "webp", "bmp", "tga", "tres", "res" },
        Kind.Mesh => new[] { "mesh", "tres", "res" },
        Kind.EventResource => new[] { "tres", "res", "png", "webp", "jpg", "jpeg", "svg", "glb", "gltf", "obj", "tscn" },
        _ => new[] { "tres", "res" }
    };

    private static string Resolve(string path)
    {
        if (path.StartsWith("uid://", StringComparison.Ordinal))
        {
            long uid = ResourceUid.TextToId(path);
            if (!ResourceUid.HasId(uid)) return "";
            path = ResourceUid.GetIdPath(uid);
        }
        return ProjectAssetReference.Resolve(path, ProjectAssetReference.Root());
    }

    private static State Inspect(string path, Kind kind, Func<string, bool>? actorExists)
    {
        if (kind == Kind.SceneActor)
            return actorExists?.Invoke(path) == true ? State.Available : State.SceneUnbound;
        if (path == "<embedded>") return State.Embedded;
        string resolved = Resolve(path);
        if (resolved.Length == 0 || !Godot.FileAccess.FileExists(resolved) &&
            !ResourceLoader.Exists(ProjectSettings.LocalizePath(resolved))) return State.Missing;
        bool portable = path.StartsWith("res://", StringComparison.Ordinal) ||
            path.StartsWith("uid://", StringComparison.Ordinal) ||
            ProjectAssetReference.IsProjectRelative(path) ||
            resolved.StartsWith(ProjectAssetReference.Root(), ProjectAssetReference.Comparison);
        return portable ? State.Available : State.External;
    }

    private static string PathOf(Variant value)
    {
        if (value.VariantType is Variant.Type.String or Variant.Type.StringName) return value.AsString();
        if (value.VariantType == Variant.Type.Object && value.AsGodotObject() is Resource resource)
            return resource.ResourcePath.Length == 0 || resource.ResourcePath.Contains("::", StringComparison.Ordinal)
                ? "<embedded>" : resource.ResourcePath;
        return "";
    }

    // The setter is valid only during the callback. No native dictionary
    // wrappers or mutable shared resource handles are retained in a report.
    private static bool Visit(ParticleEmitterPreset preset, Func<Kind, string, string, Action<Variant>, bool> visit)
    {
        bool Value(Kind type, Variant value, string location, Action<Variant> set)
        {
            string path = PathOf(value);
            return path.Length == 0 || visit(type, path, location, set);
        }
        if (!Value(Kind.Appearance, preset.base_appearance_path, "Base appearance", value => preset.base_appearance_path = value.AsString()))
            return false;

        using var rows = preset.stack.GetValueOrDefault("rows", new Settings()).AsGodotDictionary();
        foreach (var (id, raw) in rows)
        {
            if (raw.VariantType != Variant.Type.Dictionary) continue;
            using var row = raw.AsGodotDictionary();
            string title = row.GetValueOrDefault("title", id.AsString()).AsString();
            foreach (var (field, type) in Fields)
            {
                if (!row.TryGetValue(field, out var value)) continue;
                if (!Value(type, value, title + " / " + field, replacement =>
                {
                    row[field] = replacement;
                    ParticleAppearanceLinks.Override(row, field);
                })) return false;
            }
            foreach (string actor in row.GetValueOrDefault("bolt_targets", Array.Empty<string>()).AsStringArray())
                if (!Value(Kind.SceneActor, actor, title + " / lightning target", _ => { })) return false;
        }

        if (preset.stack.TryGetValue("graph", out var rawGraph) && rawGraph.VariantType == Variant.Type.Dictionary)
        {
            using var graph = rawGraph.AsGodotDictionary();
            using var nodes = ParticleCueGraph.Nodes(graph);
            var inputs = ParticleLinkedSubgraph.ValidInputs(graph, nodes);
            foreach (var (id, raw) in nodes)
            {
                if (raw.VariantType != Variant.Type.Dictionary) continue;
                using var node = raw.AsGodotDictionary();
                int kind = node.GetValueOrDefault("kind", -1).AsInt32();
                string location = "Graph / " + id.AsString();
                bool resource = kind == ParticleCueGraph.GraphResourceReferenceKind;
                bool direct = kind == ParticleCueGraph.LinkedGraphKind && !inputs.ContainsKey((id.AsString(), 15));
                if (resource || direct)
                {
                    string field = resource ? "resource_path" : "graph_path";
                    if (!Value(Kind.Graph, node.GetValueOrDefault(field, ""), location + " / " + field, replacement =>
                    {
                        node[field] = replacement;
                        graph.Remove(ParticleCueGraph.BakeProperty);
                    })) return false;
                }
                if (kind == ParticleCueGraph.EventResourceMatchesKind && !inputs.ContainsKey((id.AsString(), 1)) &&
                    !Value(Kind.EventResource, node.GetValueOrDefault("resource_path", ""), location + " / expected asset", replacement =>
                    {
                        node["resource_path"] = replacement;
                        graph.Remove(ParticleCueGraph.BakeProperty);
                    })) return false;
                if (kind == 6 || kind == ParticleCueGraph.ActorReferenceKind)
                {
                    // Timeline markers and graph inlet bindings are not actor IDs.
                    string eventKind = node.GetValueOrDefault("event_kind", "").AsString();
                    if (eventKind != "timeline_marker" &&
                        !Value(Kind.SceneActor, node.GetValueOrDefault("source_actor", ""), location + " / source actor", _ => { }))
                        return false;
                }
                if (kind == ParticleCueGraph.LinkedGraphKind)
                {
                    using var bindings = ParticleLinkedSubgraph.Bindings(node, true);
                    foreach (var (_, actor) in bindings)
                        if (!Value(Kind.SceneActor, actor, location + " / scene binding", _ => { })) return false;
                }
            }
        }
        foreach (var track in preset.tracks)
        {
            if (track == null || !ParticleEmitterPreset.IsEmitterTrack(track)) continue;
            foreach (var (field, type) in Fields)
            {
                if (track.path[3] != field) continue;
                foreach (var key in track.keys)
                {
                    if (key == null) continue;
                    if (!Value(type, key.value, "Keyframe / " + track.path[2] + " / " + field + " @ " +
                        key.time.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
                        replacement => key.value = replacement)) return false;
                }
            }
        }
        return true;
    }

    internal static Report Audit(ParticleEmitterPreset preset, Func<string, bool>? actorExists = null)
    {
        var items = new List<Reference>();
        var states = new Dictionary<(Kind, string), State>();
        bool complete = Visit(preset, (kind, path, location, _) =>
        {
            if (items.Count >= MaximumReferences) return false;
            if (!states.TryGetValue((kind, path), out var state))
                states[(kind, path)] = state = Inspect(path, kind, actorExists);
            items.Add(new Reference(kind, path, location, state));
            return true;
        });
        return new Report(items.ToArray(), !complete);
    }

    // Validate the selected resource before replacing any references. Raw
    // textures are supported by the existing particle texture fallback.
    private static bool Replacement(Kind type, string path, out Variant value)
    {
        value = default;
        if (path.Length == 0 || type == Kind.SceneActor || Inspect(path, type, null) == State.Missing) return false;
        string resolved = Resolve(path), localized = ProjectSettings.LocalizePath(resolved);
        if (type == Kind.EventResource)
        {
            if (!ResourceLoader.Exists(localized)) return false;
            value = ProjectAssetReference.Encode(localized, ProjectAssetReference.Root());
            return true;
        }
        if (type == Kind.Texture && !ResourceLoader.Exists(localized))
        {
            string ext = path.GetExtension().ToLowerInvariant();
            if (!Extensions(type).Contains(ext) || ext is "res" or "tres") return false;
        }
        else
        {
            using var loaded = ResourceLoader.Load(localized, cacheMode: ResourceLoader.CacheMode.Ignore);
            bool valid = type switch
            {
                Kind.Texture => loaded is Texture2D,
                Kind.SpriteSheet => loaded is KiwiSpriteSheet sheet && sheet.IsUsable,
                Kind.TrailMaterial => loaded is StandardMaterial3D,
                Kind.ShaderMaterial => loaded is ShaderMaterial { Shader: not null },
                Kind.Graph => loaded is ParticleEventGraphAsset asset && (asset.inherits_graph || asset.IsValid()),
                Kind.Appearance => loaded is ParticleEmitterPreset preset && preset.appearance_only,
                Kind.Mesh => loaded is Mesh,
                _ => false
            };
            if (!valid) return false;
            if (type == Kind.Mesh)
            {
                // Keep a new independent wrapper after the temporary load is disposed.
                var mesh = ResourceLoader.Load<Mesh>(localized);
                if (mesh == null) return false;
                value = mesh;
                return true;
            }
        }
        value = type is Kind.Appearance or Kind.Graph
            ? ProjectAssetReference.Encode(localized, ProjectAssetReference.Root()) : localized;
        return true;
    }

    internal static int Relink(ParticleEmitterPreset preset, Reference reference, string path)
    {
        if (!reference.Relinkable || !Replacement(reference.Type, path, out var replacement)) return 0;
        // Reject over-budget assets rather than applying a partial relink.
        if (Audit(preset).Truncated) return 0;
        int changed = 0;
        Visit(preset, (kind, old, _, set) =>
        {
            if (kind == reference.Type && old == reference.Path)
            { set(replacement); changed++; }
            return true;
        });
        return changed;
    }
}
