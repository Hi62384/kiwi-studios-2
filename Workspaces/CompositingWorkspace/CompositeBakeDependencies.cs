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
    private const int MaxFiles = 128;
    private const int MaxPathCharacters = 7000;
    internal readonly record struct Stamp(string Path, long Modified, long Bytes);

    internal static Stamp[] Capture(Resource document, CompositeSceneRenderHost? scenes)
    {
        string root = ProjectAssetReference.Root();
        var files = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var visited = new HashSet<ulong>();
        var stamps = new List<Stamp>();
        int pathCharacters = 0;
        void Add(string path)
        {
            if (path.Length == 0 || stamps.Count >= MaxFiles) return;
            if (path.StartsWith("uid://", StringComparison.Ordinal)) path = CompositeSourceAssets.Resolve(path, root);
            string relative = ProjectAssetReference.Encode(path, root);
            if (!ProjectAssetReference.IsProjectRelative(relative) || pathCharacters + relative.Length > MaxPathCharacters ||
                !files.Add(relative)) return;
            var resolved = ProjectAssetReference.Resolve(relative, root);
            var stamp = CompositingEvaluator.TrackingFileStamp(resolved);
            if (stamp.Modified == 0) return;
            stamps.Add(new Stamp(relative, (long)stamp.Modified, stamp.Length));
            pathCharacters += relative.Length;
            if (CompositeSourceAssets.HasImportSettings(relative)) Add(relative + ".import");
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
            if (scenes != null && path.Length > 0 && stamps.Count < MaxFiles && options.GetValueOrDefault("live_scene", false).AsBool())
                foreach (string sourceAsset in scenes.EditableSourcePaths(path)) Add(sourceAsset);
            Read(options, "tracking_path", "font_path", CompositingWorkspace.LinkedMatte);
            if (options.GetValueOrDefault(CompositePaintedMatte.Enabled, false).AsBool())
                foreach (var frame in CompositePaintedMatte.Frames(options)) Add(frame.Path);
        }
        using var graphs = document.Get("graphs").AsGodotArray();
        foreach (var entry in graphs)
            if (entry.As<Resource>() is CompositeGraph graph) Visit(graph);
        return stamps.OrderBy(entry => entry.Path, StringComparer.Ordinal).ToArray();

        void Visit(CompositeGraph graph)
        {
            if (stamps.Count >= MaxFiles || !visited.Add(graph.GetInstanceId())) return;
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
        if (!root.TryGetProperty("dependencies", out var list) || list.ValueKind != JsonValueKind.Array) return [];
        var stamps = new List<Stamp>();
        foreach (var item in list.EnumerateArray())
        {
            if (stamps.Count >= MaxFiles) break;
            if (item.ValueKind != JsonValueKind.Object ||
                !item.TryGetProperty("path", out var path) || path.ValueKind != JsonValueKind.String ||
                !item.TryGetProperty("modified", out var modified) || modified.ValueKind != JsonValueKind.Number ||
                !modified.TryGetInt64(out long time) || time <= 0 ||
                !item.TryGetProperty("bytes", out var bytes) || bytes.ValueKind != JsonValueKind.Number ||
                !bytes.TryGetInt64(out long length) || length < 0)
                continue;
            string relative = path.GetString() ?? "";
            if (ProjectAssetReference.IsProjectRelative(relative)) stamps.Add(new Stamp(relative, time, length));
        }
        return stamps.ToArray();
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
        var revision = new HashCode();
        string firstMissing = "", firstChanged = "";
        int missing = 0, changed = 0;
        foreach (var entry in rows.Take(128))
        {
            if (entry.VariantType != Variant.Type.Dictionary) continue;
            using var row = entry.AsGodotDictionary();
            string relative = Value(row, "path", "").AsString();
            if (!ProjectAssetReference.IsProjectRelative(relative)) continue;
            string path = ProjectAssetReference.Resolve(relative, root);
            var actual = TrackingFileStamp(path);
            revision.Add(actual);
            if (actual.Modified == 0)
            {
                if (missing++ == 0) firstMissing = relative;
            }
            else if ((long)actual.Modified != Value(row, "modified", 0L).AsInt64() ||
                     actual.Length != Value(row, "bytes", 0L).AsInt64())
            {
                if (changed++ == 0) firstChanged = relative;
            }
        }
        static string Describe(string kind, string path, int count) =>
            count == 1 ? $"Baked input {kind} · {path}" : $"Baked inputs {kind} · {path} (+{count - 1} more)";
        string notice = missing > 0 ? Describe("missing", firstMissing, missing) : "";
        if (changed > 0)
            notice += (notice.Length > 0 ? " · " : "") + Describe("changed", firstChanged, changed);
        int version = revision.ToHashCode();
        if (!_bakeChecks.ContainsKey(key) && _bakeChecks.Count >= 32) _bakeChecks.Remove(_bakeChecks.Keys.First());
        _bakeChecks[key] = (now, version, notice);
        return (version, notice);
    }
}
