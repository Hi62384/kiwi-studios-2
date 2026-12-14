using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

internal static class ParticleCpuBakeDependencies
{
    private static readonly HashSet<string> Appearance = new(StringComparer.Ordinal)
    {
        "title", "color", "end_color", "gradient", "fade", "fade_start", "color_transition_speed", "end_size",
        "sprite", "sprite_sheet", "additive", "mesh", "canvas_streak", "streak_length", "depth_fade", "lighting",
        "trail_width", "trail_tail_width", "trail_taper", "trail_head_tint", "trail_tail_tint",
        "trail_texture", "trail_material", "trail_repeat", "trail_ribbon_shape", "dissolve_edge_width", "dissolve_edge_color",
        "appearance_style", "style_outline", "style_outline_width", "style_detail", "style_bands", "style_pixel_grid", "style_emission",
        ParticleRenderOrder.SortField, ParticleRenderOrder.PriorityField, ParticleRenderOrder.PrepassField,
        ParticleBlend.BlendField, ParticleBlend.CoverageField, ParticleBlend.CutoffField,
        ParticleCustomMaterial.HeadField, ParticleCustomMaterial.TrailField
    };

    internal static bool IsAppearanceField(string key) => Appearance.Contains(key);
    internal static void RemoveAppearance(Settings row)
    {
        foreach (var key in Appearance) row.Remove(key);
        row.Remove(ParticleAppearanceLinks.PathField); row.Remove(ParticleAppearanceLinks.OverridesField);
    }

    internal static Settings WithoutBakes(Settings original, bool appearance)
    {
        var copy = original.Duplicate();
        using var rows = original.GetValueOrDefault("rows", new Settings()).AsGodotDictionary();
        using var cleanRows = new Settings();
        foreach (var (id, value) in rows)
        {
            if (value.VariantType != Variant.Type.Dictionary) continue;
            using var row = value.AsGodotDictionary().Duplicate();
            row.Remove(ParticleCpuBake.Field);
            if (appearance && row.GetValueOrDefault("backend", 0).AsInt32() is 1 or 2)
                RemoveAppearance(row);
            cleanRows[id] = row;
        }
        copy["rows"] = cleanRows;
        if (appearance && copy.TryGetValue("graph", out var graph) && graph.VariantType == Variant.Type.Dictionary)
        {
            using var settings = graph.AsGodotDictionary();
            copy["graph"] = ParticleCueGraph.AuthoredSignature(settings);
        }
        return copy;
    }

    private sealed class Cache
    {
        public ulong Version = ulong.MaxValue, Checked;
        public long GraphRevision = long.MinValue;
        public string Signature = "";
        public string Physics = "";
    }
    private static readonly ConditionalWeakTable<ActorTimeline, Cache> Cached = new();

    internal static string Current(ActorTimelineEditor editor)
    {
        var model = editor.model;
        var cache = Cached.GetValue(model, _ => new Cache());
        ulong version = model.history.GetVersion(), now = Time.GetTicksMsec();
        long graph = ParticleLinkedSubgraph.Revision;
        if (version != cache.Version || graph != cache.GraphRevision || cache.Physics != editor.physics.signature ||
            cache.Signature.Length == 0 || now - cache.Checked > 2000)
        {
            cache.Signature = Signature(model);
            cache.Version = version; cache.GraphRevision = graph; cache.Checked = now;
            cache.Physics = editor.physics.signature;
        }
        return cache.Signature;
    }

    internal static string Signature(ActorTimeline model)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Add(Variant value)
        {
            using var canonical = KiwiPhysicsSettings.canonical(value);
            byte[] bytes = GD.VarToBytes(canonical);
            hash.AppendData(BitConverter.GetBytes(bytes.Length));
            hash.AppendData(bytes);
        }
        Add("cpu-vfx-motion-1");
        // Include all scene timing, hierarchy, geometry and physics inputs,
        // even actors outside the effect's own clip (colliders and cue sources).
        foreach (var actor in model.actors)
        {
            if (actor == null) continue;
            using var header = new GArray { actor.id, actor.type_id.ToString(), actor.parent_id };
            Add(header);
            if (model.clip_for_actor_id(actor.id) is { } clip)
            {
                using var timing = new GArray { clip.id, clip.start_time, clip.duration, clip.source_offset, clip.playback_speed };
                Add(timing);
            }
            using var values = new Settings();
            foreach (var (key, value) in actor.values)
            {
                string field = key.AsString();
                if (field is "material" or "text_settings" or "color" or "outline_color" or "destruction_interior_color") continue;
                if (field == ParticleEmitterStack.Property && value.VariantType == Variant.Type.Dictionary)
                {
                    using var filtered = WithoutBakes(value.AsGodotDictionary(), true);
                    values[key] = filtered;
                    using var rows = filtered.GetValueOrDefault("rows", new Settings()).AsGodotDictionary();
                    foreach (var (id, raw) in rows)
                    {
                        if (raw.VariantType != Variant.Type.Dictionary) continue;
                        using var row = raw.AsGodotDictionary();
                        string mask = row.GetValueOrDefault("dissolve_mask", "").AsString();
                        if (mask.Length == 0) continue;
                        using var stamp = new GArray { id, mask, ParticleDissolveField.MaskStamp(mask) };
                        Add(stamp);
                    }
                }
                else if (field == "physics" && value.VariantType == Variant.Type.Dictionary)
                {
                    using var config = value.AsGodotDictionary().Duplicate();
                    if (config.TryGetValue("bake", out var saved) && saved.VariantType == Variant.Type.Dictionary)
                    {
                        using var baked = saved.AsGodotDictionary();
                        using var metadata = new Settings();
                        foreach (string name in new[] { "signature", "source_mode", "from", "to", "rate", "portable", "storage_root" })
                            if (baked.TryGetValue(name, out var item)) metadata[name] = item;
                        config["bake"] = metadata;
                    }
                    values[key] = config;
                }
                else values[key] = value;
                if (field is "mesh_path" or "environment_path" && value.VariantType is Variant.Type.String or Variant.Type.StringName)
                {
                    string path = ProjectAssetReference.Resolve(value.AsString(), ProjectAssetReference.Root());
                    if (path.Length > 0 && Godot.FileAccess.FileExists(path))
                        values[field + "_file_stamp"] = Godot.FileAccess.GetModifiedTime(path);
                }
            }
            Add(values);
            foreach (var track in actor.animation_tracks)
            {
                if (track == null || track.path.Length == 0) continue;
                if (track.path[0] is "material" or "color" or "outline_color" or "text_settings") continue;
                if (track.path.Length >= 4 && track.path[0] == ParticleEmitterStack.Property && track.path[1] == "rows")
                {
                    if (track.path[3] == ParticleCpuBake.Field) continue;
                    if (Appearance.Contains(track.path[3]))
                    {
                        using var stack = actor.get_value(ParticleEmitterStack.Property, new Settings()).AsGodotDictionary();
                        using var rows = stack.GetValueOrDefault("rows", new Settings()).AsGodotDictionary();
                        if (rows.TryGetValue(track.path[2], out var raw) && raw.VariantType == Variant.Type.Dictionary)
                        {
                            using var row = raw.AsGodotDictionary();
                            if (row.GetValueOrDefault("backend", 0).AsInt32() is 1 or 2) continue;
                        }
                    }
                }
                using var trackData = new GArray { track.path, track.component, track.component_base };
                Add(trackData);
                foreach (var key in track.keys)
                {
                    if (key == null) continue;
                    using var keyData = new GArray { key.id, key.time, key.value, (int)key.interpolation,
                        key.attenuation, key.value_curve == null ? default(Variant) : Variant.From(key.value_curve),
                        key.curve_template, key.curve_adjustment };
                    Add(keyData);
                    if (track.path is ["emitter_stack", "rows", _, "dissolve_mask"])
                    {
                        string mask = key.value.AsString();
                        if (mask.Length > 0) Add(ParticleDissolveField.MaskStamp(mask));
                    }
                }
            }
        }
        foreach (var marker in model.Markers.OrderBy(m => m.id, StringComparer.Ordinal))
        {
            using var value = new GArray { marker.id, marker.time, marker.anchor_actor_id };
            Add(value);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
