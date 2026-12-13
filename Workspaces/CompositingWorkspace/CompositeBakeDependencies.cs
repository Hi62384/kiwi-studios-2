using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Settings = Godot.Collections.Dictionary;
using Array = Godot.Collections.Array;

internal static class CompositeBakeDependencies
{
    internal const string Property = "bake_dependencies";
    // One maximum-length painted matte and its existing import sidecars fit
    // without truncation. The path budget also bounds worst-case escaped JSON.
    private const int MaxFiles = 16384;
    private const int MaxPathCharacters = 900_000;
    internal const int MaxManifestBytes = 8 * 1024 * 1024;
    internal readonly record struct Stamp(string Path, long Modified, long Bytes);
    private static readonly Stamp Incomplete = new("", 0, 0);
    private static bool IsPortable(string path) =>
        ProjectAssetReference.IsProjectRelative(path) && path.Length <= 4096 &&
        !path.Contains('\\') && !path["project://".Length..].Contains(':') &&
        path["project://".Length..].Split('/').All(part => part.Length > 0 && part != "." && part != "..");

    internal static Stamp[] Capture(Resource document, CompositeSceneRenderHost? scenes, string? projectRoot = null)
    {
        string root = projectRoot ?? ProjectAssetReference.Root();
        var files = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var visited = new HashSet<ulong>();
        var stamps = new List<Stamp>();
        int pathCharacters = 0;
        bool incomplete = false;
        void Add(string path, bool optional = false)
        {
            if (path.Length == 0) return;
            if (path.StartsWith("uid://", StringComparison.Ordinal)) path = CompositeSourceAssets.Resolve(path, root);
            string relative = ProjectAssetReference.Encode(path, root);
            if (!IsPortable(relative))
            {
                // Never serialize private absolute paths. State explicitly
                // that the exported manifest cannot verify these sources.
                if (!optional) incomplete = true;
                return;
            }
            if (files.Contains(relative)) return;
            var resolved = ProjectAssetReference.Resolve(relative, root);
            var stamp = CompositingEvaluator.TrackingFileStamp(resolved);
            if (optional && stamp.Modified == 0) return;
            if (stamps.Count >= MaxFiles || pathCharacters + relative.Length > MaxPathCharacters)
            { incomplete = true; return; }
            files.Add(relative);
            // Include missing authored inputs instead of silently omitting them.
            stamps.Add(new Stamp(relative, (long)stamp.Modified, stamp.Length));
            pathCharacters += relative.Length;
            if (stamp.Modified != 0 && CompositeSourceAssets.HasImportSettings(relative))
                Add(relative + ".import", optional: true);
        }
        void Read(Settings values, params string[] keys)
        {
            foreach (string key in keys) Add(values.GetValueOrDefault(key, "").AsString());
        }
        using var layers = document.Get("layers").AsGodotArray();
        foreach (var entry in layers)
        {
            if (entry.As<Resource>() is not { } layer) continue;
            string path = layer.Get("source_path").AsString();
            Add(path);
            foreach (string sourceAsset in CompositeSourceAssets.Links(layer)) Add(sourceAsset);
            using var options = layer.Get("settings").AsGodotDictionary();
            if (scenes != null && path.Length > 0 && options.GetValueOrDefault("live_scene", false).AsBool())
                foreach (string sourceAsset in scenes.EditableSourcePaths(path)) Add(sourceAsset);
            Read(options, "tracking_path", "font_path", CompositingWorkspace.LinkedMatte);
            if (options.GetValueOrDefault(CompositePaintedMatte.Enabled, false).AsBool())
                foreach (var frame in CompositePaintedMatte.Frames(options)) Add(frame.Path);
        }
        using var graphs = document.Get("graphs").AsGodotArray();
        foreach (var entry in graphs)
            if (entry.As<Resource>() is CompositeGraph graph) Visit(graph);
        if (incomplete) stamps.Add(Incomplete);
        return stamps.OrderBy(entry => entry.Path, StringComparer.Ordinal).ToArray();

        void Visit(CompositeGraph graph)
        {
            if (!visited.Add(graph.GetInstanceId())) return;
            if (stamps.Count >= MaxFiles) { incomplete = true; return; }
            foreach (var node in graph.nodes.OfType<CompositeGraphNode>())
            {
                Read(node.settings, "path", "tracking_path", CompositeLinkedGroup.Path);
                if (node.kind == "Patch Repair" && node.settings.GetValueOrDefault("mode", 0).AsInt32() == 2)
                    Read(node.settings, CompositingEvaluator.LocalInpaintPath);
                var embedded = node.settings.GetValueOrDefault(CompositeLinkedGroup.Embedded, default(Variant));
                if (embedded.VariantType == Variant.Type.Object && embedded.AsGodotObject() is CompositeGraph group)
                    Visit(group);
            }
        }
    }

    internal static Stamp[] ReadManifest(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("dependencies", out var list) || list.ValueKind != JsonValueKind.Array) return [];
        var stamps = new List<Stamp>();
        var paths = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        int characters = 0;
        bool incomplete = false;
        int rows = 0;
        foreach (var item in list.EnumerateArray())
        {
            if (++rows > MaxFiles + 1) { incomplete = true; break; }
            if (item.ValueKind != JsonValueKind.Object ||
                !item.TryGetProperty("path", out var path) || path.ValueKind != JsonValueKind.String ||
                !item.TryGetProperty("modified", out var modified) || modified.ValueKind != JsonValueKind.Number ||
                !modified.TryGetInt64(out long time) || time < 0 ||
                !item.TryGetProperty("bytes", out var bytes) || bytes.ValueKind != JsonValueKind.Number ||
                !bytes.TryGetInt64(out long length) || length < 0)
            { incomplete = true; continue; }
            string relative = path.GetString() ?? "";
            if (!IsPortable(relative) || stamps.Count >= MaxFiles ||
                characters + relative.Length > MaxPathCharacters || !paths.Add(relative))
            { incomplete = true; continue; }
            characters += relative.Length;
            stamps.Add(new Stamp(relative, time, length));
        }
        if (incomplete) stamps.Add(Incomplete);
        return stamps.ToArray();
    }

    internal static (int Version, string Notice) Inspect(IEnumerable<Stamp> stamps, string root)
    {
        var revision = new HashCode();
        string firstMissing = "", firstChanged = "";
        int missing = 0, changed = 0, count = 0, characters = 0;
        bool incomplete = false;
        foreach (var stamp in stamps)
        {
            if (++count > MaxFiles + 1) { incomplete = true; break; }
            if (!IsPortable(stamp.Path) || stamp.Modified < 0 || stamp.Bytes < 0 ||
                characters + stamp.Path.Length > MaxPathCharacters)
            { incomplete = true; continue; }
            characters += stamp.Path.Length;
            string path = ProjectAssetReference.Resolve(stamp.Path, root);
            var actual = CompositingEvaluator.TrackingFileStamp(path);
            revision.Add(stamp.Path, StringComparer.Ordinal);
            revision.Add(actual);
            if (actual.Modified == 0)
            {
                if (missing++ == 0) firstMissing = stamp.Path;
            }
            else if ((long)actual.Modified != stamp.Modified || actual.Length != stamp.Bytes)
            {
                if (changed++ == 0) firstChanged = stamp.Path;
            }
        }
        static string Describe(string kind, string path, int count) =>
            count == 1 ? $"Baked input {kind} · {path}" : $"Baked inputs {kind} · {path} (+{count - 1} more)";
        string notice = missing > 0 ? Describe("missing", firstMissing, missing) : "";
        if (changed > 0)
            notice += (notice.Length > 0 ? " · " : "") + Describe("changed", firstChanged, changed);
        if (incomplete)
            notice += (notice.Length > 0 ? " · " : "") + "Bake dependency manifest incomplete · external, invalid or over-budget inputs were not verified";
        revision.Add(incomplete);
        return (revision.ToHashCode(), notice);
    }

    internal static IEnumerable<Stamp> ReadSettings(Array rows)
    {
        int count = 0;
        foreach (var entry in rows)
        {
            if (++count > MaxFiles + 1) { yield return Incomplete; yield break; }
            if (entry.VariantType != Variant.Type.Dictionary) { yield return Incomplete; continue; }
            using var row = entry.AsGodotDictionary();
            yield return new Stamp(row.GetValueOrDefault("path", "").AsString(),
                row.GetValueOrDefault("modified", -1L).AsInt64(), row.GetValueOrDefault("bytes", -1L).AsInt64());
        }
    }

    internal static void Attach(Settings settings, Stamp[]? stamps)
    {
        if (stamps == null || stamps.Length == 0) return;
        using var rows = new Array();
        foreach (var stamp in stamps)
        {
            using var row = new Settings { ["path"] = stamp.Path, ["modified"] = stamp.Modified, ["bytes"] = stamp.Bytes };
            rows.Add(row);
        }
        settings[Property] = rows;
    }
}

public partial class CompositingEvaluator
{
    private readonly Dictionary<(long Manifest, string Root), (ulong Checked, int Version, string Notice)> _bakeChecks = new();

    private (int Version, string Notice) CheckBakeDependencies(Settings settings)
    {
        var raw = Value(settings, CompositeBakeDependencies.Property, default(Variant));
        if (raw.VariantType != Variant.Type.Array) return (0, "");
        string root = ProjectAssetReference.Root();
        var key = (GD.Hash(raw), root);
        ulong now = Time.GetTicksMsec();
        if (_bakeChecks.TryGetValue(key, out var previous) && now - previous.Checked < 1000)
            return (previous.Version, previous.Notice);
        using var rows = raw.AsGodotArray();
        var (version, notice) = CompositeBakeDependencies.Inspect(CompositeBakeDependencies.ReadSettings(rows), root);
        if (!_bakeChecks.ContainsKey(key) && _bakeChecks.Count >= 32) _bakeChecks.Remove(_bakeChecks.Keys.First());
        _bakeChecks[key] = (now, version, notice);
        return (version, notice);
    }
}
