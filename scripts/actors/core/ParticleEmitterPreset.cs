using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

[GlobalClass]
public partial class ParticleEmitterPreset : Resource
{
    [Export] public int version { get; set; } = 1;
    [Export] public bool canvas_space { get; set; }
    [Export] public bool single_emitter { get; set; }
    [Export] public bool appearance_only { get; set; }
    [Export] public string base_appearance_path { get; set; } = "";
    [Export] public Settings stack { get; set; } = new();
    [Export] public Godot.Collections.Array<ActorAnimationTrack> tracks { get; set; } = new();

    // Copy dictionaries and animation keys before repairing references. Do
    // not mutate the shared preset asset or its embedded mesh/material data.
    internal ParticleEmitterPreset EditableCopy() => new()
    {
        version = version, canvas_space = canvas_space, single_emitter = single_emitter,
        appearance_only = appearance_only, base_appearance_path = base_appearance_path,
        stack = stack.Duplicate(true),
        tracks = new Godot.Collections.Array<ActorAnimationTrack>(tracks.Select(track => track.copy_track()))
    };

    internal static bool IsEmitterTrack(ActorAnimationTrack track) =>
        track.path.Length >= 4 && track.path[0] == ParticleEmitterStack.Property && track.path[1] == "rows";

    internal static ParticleEmitterPreset Capture(ActorData actor, Settings settings, string emitterId = "", bool appearanceOnly = false, bool linkedVariant = false)
    {
        var preset = new ParticleEmitterPreset
        {
            canvas_space = actor.type_id.ToString() == "particles_2d",
            single_emitter = emitterId.Length > 0,
            appearance_only = appearanceOnly,
            tracks = new Godot.Collections.Array<ActorAnimationTrack>(actor.animation_tracks.Where(track =>
                IsEmitterTrack(track) && (emitterId.Length == 0 || track.path[2] == emitterId) &&
                (!appearanceOnly || IsStyleField(track.path[3])) && track.path[3] != ParticleCpuBake.Field).Select(track => track.copy_track()))
        };
        if (!preset.single_emitter)
        {
            using var clean = ParticleCpuBakeDependencies.WithoutBakes(settings, false);
            preset.stack = clean.Duplicate(true);
        }
        else
        {
            using var sourceRows = settings.GetValueOrDefault("rows", new Settings()).AsGodotDictionary();
            if (sourceRows.TryGetValue(emitterId, out var row))
            {
                using var settingsRow = row.AsGodotDictionary();
                using var savedRow = appearanceOnly ? ParticleAppearanceLinks.EffectiveRow(settingsRow, preset.canvas_space) : settingsRow.Duplicate(true);
                savedRow.Remove(ParticleCpuBake.Field);
                if (appearanceOnly)
                {
                    if (linkedVariant)
                    {
                        preset.base_appearance_path = settingsRow.GetValueOrDefault(ParticleAppearanceLinks.PathField, "").AsString();
                        preset.tracks.Clear(); // variants inherit static style; local animation stays on the actor
                        var overrides = new HashSet<string>(settingsRow.GetValueOrDefault(ParticleAppearanceLinks.OverridesField,
                            Array.Empty<string>()).AsStringArray(), StringComparer.Ordinal);
                        foreach (var key in savedRow.Keys.ToArray())
                            if (!overrides.Contains(key.AsString())) savedRow.Remove(key);
                    }
                    foreach (var key in savedRow.Keys.ToArray())
                        if (!IsStyleField(key.AsString())) savedRow.Remove(key);
                }
                using var rows = new Settings { [emitterId] = savedRow };
                preset.stack["rows"] = rows;
                preset.stack["order"] = new[] { emitterId };
            }
        }
        return preset;
    }

    internal static bool IsStyleField(string key) => key != "title" && ParticleCpuBakeDependencies.IsAppearanceField(key);

    internal static bool PatchAppearance(Settings target, Settings style)
    {
        if (style.Count == 0 || style.Keys.Any(key => !IsStyleField(key.AsString()))) return false;
        foreach (var (key, value) in style) target[key] = value;
        return true;
    }

    internal bool CanApply(bool is2D)
    {
        if (version != 1 || canvas_space != is2D || !stack.TryGetValue("rows", out var rowValue) ||
            rowValue.VariantType != Variant.Type.Dictionary || !stack.TryGetValue("order", out var orderValue) ||
            orderValue.VariantType != Variant.Type.PackedStringArray)
            return false;
        using var rows = rowValue.AsGodotDictionary();
        var order = orderValue.AsStringArray();
        if (order.Length is < 1 or > ParticleEmitterStack.MaximumEmitters || single_emitter && order.Length != 1) return false;
        var ids = new HashSet<string>(order, StringComparer.Ordinal);
        if (ids.Count != order.Length || rows.Count != order.Length ||
            !order.All(id => id.Length > 0 && rows.TryGetValue(id, out var row) && row.VariantType == Variant.Type.Dictionary) ||
            !tracks.All(track => track != null && IsEmitterTrack(track) && ids.Contains(track.path[2]) &&
                track.keys.All(key => key != null))) return false;
        if (!appearance_only) return base_appearance_path.Length == 0;
        if (!single_emitter || order.Length != 1) return false;
        using var style = rows[order[0]].AsGodotDictionary();
        return (style.Count > 0 || base_appearance_path.Length > 0) && (base_appearance_path.Length == 0 || tracks.Count == 0) &&
            style.Keys.All(key => IsStyleField(key.AsString())) &&
            tracks.All(track => IsStyleField(track.path[3]) && style.ContainsKey(track.path[3]));
    }

    internal bool Apply(ActorTimeline model, ActorData actor, string selectedEmitter = "", string linkedPath = "")
    {
        string type = actor.type_id.ToString();
        if (type is not ("particles_2d" or "particles_3d") || !CanApply(type == "particles_2d") ||
            model.actor_for_id(actor.id) != actor || linkedPath.Length > 0 && !appearance_only)
            return false;
        var existing = actor.get_value(ParticleEmitterStack.Property);
        using var original = existing.VariantType == Variant.Type.Dictionary ? existing.AsGodotDictionary() : new Settings();
        using var changed = single_emitter ? original.Duplicate(true) : stack.Duplicate(true);
        string targetId = "";
        var patchedFields = new HashSet<string>(StringComparer.Ordinal);
        if (single_emitter)
        {
            var order = changed.GetValueOrDefault("order", Array.Empty<string>()).AsStringArray();
            using var rows = changed.GetValueOrDefault("rows", new Settings()).AsGodotDictionary();
            using var importedRows = stack["rows"].AsGodotDictionary();
            using var imported = importedRows[stack["order"].AsStringArray()[0]].AsGodotDictionary();
            if (appearance_only)
            {
                if (!order.Contains(selectedEmitter) || !rows.TryGetValue(selectedEmitter, out var existingRow) ||
                    existingRow.VariantType != Variant.Type.Dictionary) return false;
                targetId = selectedEmitter;
                using var target = existingRow.AsGodotDictionary();
                if (linkedPath.Length > 0)
                {
                    if (!ParticleAppearanceLinks.TryLink(target, this, linkedPath, type == "particles_2d")) return false;
                }
                else
                {
                    using var style = ParticleAppearanceLinks.ResolveStyle(this, type == "particles_2d");
                    if (style == null) return false;
                    ParticleAppearanceLinks.MakeUnique(target, type == "particles_2d");
                    if (!PatchAppearance(target, style)) return false;
                    foreach (var key in style.Keys) patchedFields.Add(key.AsString());
                }
                rows[targetId] = target;
            }
            else
            {
                if (order.Length >= ParticleEmitterStack.MaximumEmitters) return false;
                targetId = ActorData.new_id();
                using var copy = imported.Duplicate(true);
                copy.Remove(ParticleCpuBake.Field);
                rows[targetId] = copy;
                changed["order"] = order.Append(targetId).ToArray();
            }
            changed["rows"] = rows;
        }
        var before = model.animation_snapshot(actor);
        var after = new Godot.Collections.Array<ActorAnimationTrack>(before.Where(track =>
            !IsEmitterTrack(track) || single_emitter && (!appearance_only ||
                track.path[2] != targetId || !patchedFields.Contains(track.path[3]))));
        foreach (var source in tracks)
        {
            if (linkedPath.Length > 0) break;
            var copy = source.copy_track();
            if (single_emitter)
            {
                var path = (string[])copy.path.Clone();
                path[2] = targetId;
                copy.path = path;
            }
            foreach (var key in copy.keys) key.id = ActorData.new_id();
            after.Add(copy);
        }
        model.replace_emitter_state(actor, original, changed, before, after,
            linkedPath.Length > 0 ? "Link emitter appearance preset" : appearance_only ? "Apply emitter appearance preset" : single_emitter ? "Add emitter preset" : "Load emitter stack preset");
        return true;
    }
}
