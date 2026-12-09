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
    [Export] public Settings stack { get; set; } = new();
    [Export] public Godot.Collections.Array<ActorAnimationTrack> tracks { get; set; } = new();

    internal static bool IsEmitterTrack(ActorAnimationTrack track) =>
        track.path.Length >= 4 && track.path[0] == ParticleEmitterStack.Property && track.path[1] == "rows";

    internal static ParticleEmitterPreset Capture(ActorData actor, Settings settings, string emitterId = "")
    {
        var preset = new ParticleEmitterPreset
        {
            canvas_space = actor.type_id.ToString() == "particles_2d",
            single_emitter = emitterId.Length > 0,
            tracks = new Godot.Collections.Array<ActorAnimationTrack>(actor.animation_tracks.Where(track =>
                IsEmitterTrack(track) && (emitterId.Length == 0 || track.path[2] == emitterId)).Select(track => track.copy_track()))
        };
        if (!preset.single_emitter) preset.stack = settings.Duplicate(true);
        else
        {
            using var sourceRows = settings.GetValueOrDefault("rows", new Settings()).AsGodotDictionary();
            if (sourceRows.TryGetValue(emitterId, out var row))
            {
                using var settingsRow = row.AsGodotDictionary();
                using var rows = new Settings { [emitterId] = settingsRow.Duplicate(true) };
                preset.stack["rows"] = rows;
                preset.stack["order"] = new[] { emitterId };
            }
        }
        return preset;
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
        return ids.Count == order.Length && rows.Count == order.Length &&
            order.All(id => id.Length > 0 && rows.TryGetValue(id, out var row) && row.VariantType == Variant.Type.Dictionary) &&
            tracks.All(track => track != null && IsEmitterTrack(track) && ids.Contains(track.path[2]) &&
                track.keys.All(key => key != null));
    }

    internal bool Apply(ActorTimeline model, ActorData actor)
    {
        string type = actor.type_id.ToString();
        if (type is not ("particles_2d" or "particles_3d") || !CanApply(type == "particles_2d") ||
            model.actor_for_id(actor.id) != actor)
            return false;
        var existing = actor.get_value(ParticleEmitterStack.Property);
        using var original = existing.VariantType == Variant.Type.Dictionary ? existing.AsGodotDictionary() : new Settings();
        using var changed = single_emitter ? original.Duplicate(true) : stack.Duplicate(true);
        string targetId = "";
        if (single_emitter)
        {
            var order = changed.GetValueOrDefault("order", Array.Empty<string>()).AsStringArray();
            if (order.Length >= ParticleEmitterStack.MaximumEmitters) return false;
            targetId = ActorData.new_id();
            using var rows = changed.GetValueOrDefault("rows", new Settings()).AsGodotDictionary();
            using var importedRows = stack["rows"].AsGodotDictionary();
            rows[targetId] = importedRows[stack["order"].AsStringArray()[0]];
            changed["rows"] = rows;
            changed["order"] = order.Append(targetId).ToArray();
        }
        var before = model.animation_snapshot(actor);
        var after = new Godot.Collections.Array<ActorAnimationTrack>(before.Where(track => single_emitter || !IsEmitterTrack(track)));
        foreach (var source in tracks)
        {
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
            single_emitter ? "Add emitter preset" : "Load emitter stack preset");
        return true;
    }
}
