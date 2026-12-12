using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

// Linked appearance is applied to a sampled copy before local animation.
// A bounded asset cache holds resource wrappers, never mutable instance state.
internal static class ParticleAppearanceLinks
{
    internal const string PathField = "appearance_preset";
    internal const string OverridesField = "appearance_overrides";
    private const int MaximumAssets = 32, MaximumDepth = 8;
    private sealed class Cached
    {
        internal ParticleEmitterPreset? Preset;
        internal ulong Checked;
        internal long Stamp, Length;
        internal bool Exists;
    }
    private static readonly Dictionary<string, Cached> Assets = new(StringComparer.Ordinal);

    private static string Identity(string path)
    {
        if (path.StartsWith("uid://", StringComparison.Ordinal))
        {
            long id = ResourceUid.TextToId(path);
            if (ResourceUid.HasId(id)) path = ResourceUid.GetIdPath(id);
        }
        if (path.Length == 0 || path.StartsWith("uid://", StringComparison.Ordinal)) return "";
        return ProjectAssetReference.Resolve(path, ProjectAssetReference.Root());
    }

    internal static void Invalidate(string path)
    {
        string identity = Identity(path);
        if (identity.Length > 0) Assets.Remove(identity);
    }

    private static ParticleEmitterPreset? Load(string identity)
    {
        if (identity.Length == 0) return null;
        ulong now = Time.GetTicksMsec();
        if (!Assets.TryGetValue(identity, out var entry))
        {
            if (Assets.Count >= MaximumAssets)
                Assets.Remove(Assets.OrderBy(pair => pair.Value.Checked).First().Key);
            Assets[identity] = entry = new Cached();
        }
        else if (now - entry.Checked < 750) return entry.Preset;
        entry.Checked = now;
        bool exists = false;
        long stamp = 0, length = 0;
        try
        {
            var info = new System.IO.FileInfo(identity);
            exists = info.Exists;
            if (exists) { stamp = info.LastWriteTimeUtc.Ticks; length = info.Length; }
        }
        catch (Exception error) when (error is System.IO.IOException or ArgumentException or UnauthorizedAccessException) { }
        if (!exists) { entry.Preset = null; entry.Exists = false; return null; }
        if (!entry.Exists || entry.Stamp != stamp || entry.Length != length || entry.Preset == null)
        {
            entry.Exists = true; entry.Stamp = stamp; entry.Length = length;
            entry.Preset = ResourceLoader.Load<ParticleEmitterPreset>(ProjectSettings.LocalizePath(identity),
                cacheMode: ResourceLoader.CacheMode.Ignore);
        }
        return entry.Preset;
    }

    internal static Settings? ResolveStyle(ParticleEmitterPreset preset, bool canvas, bool staticOnly = false, string forbidden = "")
    {
        var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        if (forbidden.Length > 0) seen.Add(Identity(forbidden));
        return Resolve(preset, canvas, staticOnly, seen, 0);
    }

    private static Settings? Resolve(ParticleEmitterPreset preset, bool canvas, bool staticOnly, HashSet<string> seen, int depth)
    {
        if (depth >= MaximumDepth || !preset.appearance_only || !preset.CanApply(canvas) ||
            (staticOnly || preset.base_appearance_path.Length > 0) && preset.tracks.Count > 0) return null;
        using var rows = preset.stack["rows"].AsGodotDictionary();
        using var style = rows[preset.stack["order"].AsStringArray()[0]].AsGodotDictionary();
        Settings? resolved;
        if (preset.base_appearance_path.Length == 0) resolved = new Settings();
        else
        {
            string identity = Identity(preset.base_appearance_path);
            if (identity.Length == 0 || !seen.Add(identity) || Load(identity) is not { } parent) return null;
            resolved = Resolve(parent, canvas, true, seen, depth + 1);
            if (resolved == null) return null;
        }
        foreach (var (key, value) in style) resolved[key] = value;
        if (resolved.Count > 0) return resolved;
        resolved.Dispose(); return null;
    }

    internal static Settings? Source(Settings row, bool canvas)
    {
        string path = Identity(row.GetValueOrDefault(PathField, "").AsString());
        if (Load(path) is not { } preset) return null;
        var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal) { path };
        return Resolve(preset, canvas, true, seen, 0);
    }

    internal static bool IsLinked(Settings row) => row.GetValueOrDefault(PathField, "").AsString().Length > 0;

    // Values from a source always fall back to the authored snapshot if a
    // project file is missing, invalid or recursive.
    internal static Settings EffectiveRow(Settings row, bool canvas)
    {
        var copy = row.Duplicate();
        if (IsLinked(row))
        {
            using var source = Source(row, canvas);
            if (source != null)
            {
                var overrides = new HashSet<string>(row.GetValueOrDefault(OverridesField, Array.Empty<string>()).AsStringArray(), StringComparer.Ordinal);
                foreach (var (key, value) in source)
                    if (!overrides.Contains(key.AsString())) copy[key] = value;
            }
        }
        copy.Remove(PathField); copy.Remove(OverridesField);
        return copy;
    }

    internal static void MakeUnique(Settings row, bool canvas)
    {
        using var effective = EffectiveRow(row, canvas);
        foreach (var (key, value) in effective)
            if (ParticleEmitterPreset.IsStyleField(key.AsString())) row[key] = value;
        row.Remove(PathField); row.Remove(OverridesField);
    }

    internal static void Override(Settings row, string field)
    {
        if (!IsLinked(row) || !ParticleEmitterPreset.IsStyleField(field)) return;
        string[] fields = row.GetValueOrDefault(OverridesField, Array.Empty<string>()).AsStringArray();
        if (!fields.Contains(field, StringComparer.Ordinal)) row[OverridesField] = fields.Append(field).OrderBy(x => x, StringComparer.Ordinal).ToArray();
    }

    internal static bool TryLink(Settings row, ParticleEmitterPreset preset, string path, bool canvas)
    {
        if (path.Length == 0) return false;
        using var style = ResolveStyle(preset, canvas, true, path);
        if (style == null || !ParticleEmitterPreset.PatchAppearance(row, style)) return false;
        row[PathField] = ProjectAssetReference.Encode(path, ProjectAssetReference.Root());
        row[OverridesField] = Array.Empty<string>();
        Invalidate(path);
        return true;
    }

    internal static void ResolveStack(Settings values, bool canvas)
    {
        if (!values.TryGetValue(ParticleEmitterStack.Property, out var raw) || raw.VariantType != Variant.Type.Dictionary) return;
        using var stack = raw.AsGodotDictionary();
        using var rows = stack.GetValueOrDefault("rows", new Settings()).AsGodotDictionary();
        Settings? resolvedRows = null;
        foreach (var (id, value) in rows)
        {
            if (value.VariantType != Variant.Type.Dictionary) continue;
            using var row = value.AsGodotDictionary();
            if (!IsLinked(row)) continue;
            resolvedRows ??= rows.Duplicate();
            using var effective = EffectiveRow(row, canvas);
            resolvedRows[id] = effective;
        }
        if (resolvedRows == null) return;
        using (resolvedRows)
        using (var copy = stack.Duplicate())
        {
            copy["rows"] = resolvedRows;
            values[ParticleEmitterStack.Property] = copy;
        }
    }

    internal static bool TryValue(ActorData actor, string[] path, out Variant value)
    {
        value = default;
        if (path.Length != 4 || path[0] != ParticleEmitterStack.Property || path[1] != "rows" ||
            !ParticleEmitterPreset.IsStyleField(path[3])) return false;
        var raw = actor.get_value(ParticleEmitterStack.Property);
        if (raw.VariantType != Variant.Type.Dictionary) return false;
        using var stack = raw.AsGodotDictionary();
        using var rows = stack.GetValueOrDefault("rows", new Settings()).AsGodotDictionary();
        if (!rows.TryGetValue(path[2], out var item) || item.VariantType != Variant.Type.Dictionary) return false;
        using var row = item.AsGodotDictionary();
        if (!IsLinked(row)) return false;
        using var effective = EffectiveRow(row, actor.type_id.ToString() == "particles_2d");
        return effective.TryGetValue(path[3], out value);
    }
}
