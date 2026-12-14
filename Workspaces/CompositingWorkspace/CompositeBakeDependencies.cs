using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using Settings = Godot.Collections.Dictionary;
using Array = Godot.Collections.Array;

internal static class CompositeBakeDependencies
{
    internal const string Property = "bake_dependencies";
    // One maximum-length painted matte and its existing import sidecars fit
    // without truncation. The path budget also bounds worst-case escaped JSON.
    private const int MaxFiles = 16384;
    private const int MaxPathCharacters = 900_000;
    internal const int MaxManifestBytes = 12 * 1024 * 1024;
    internal const long ContentBudget = 2L * 1024 * 1024 * 1024;
    internal readonly record struct Stamp(string Path, long Modified, long Bytes, string Sha256 = "");
    internal readonly record struct ContentAudit(int Matched, int Changed, int Missing, int Unreadable, int Unchecked, string FirstIssue)
    {
        internal bool Mismatch => Changed > 0 || Missing > 0 || Unreadable > 0;
        internal string Summary => $"SHA-256 content audit · {Matched:N0} matched · {Changed:N0} changed · {Missing:N0} missing · {Unreadable:N0} unreadable · {Unchecked:N0} unverified" +
            (FirstIssue.Length > 0 ? $" · {FirstIssue}" : "") +
            (Unchecked > 0 ? " · Unverified inputs have no usable recorded fingerprint or exceed the read budget." : "");
    }

    private enum HashState { Read, Missing, Changed, Unreadable }
    private static bool ValidDigest(string? digest) => digest is { Length: 64 } && digest.All(char.IsAsciiHexDigit);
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
                if (node.kind == "Depth Map" && CompositeDepthSequence.Enabled(node.settings))
                {
                    var manifest = CompositeDepthSequence.Read(node.settings);
                    if (manifest == null) incomplete = true;
                    else
                    {
                        Add(manifest.Footage);
                        foreach (string depthFrame in manifest.Paths) Add(depthFrame);
                    }
                }
                if (node.kind == "Patch Repair" && node.settings.GetValueOrDefault("mode", 0).AsInt32() == 2)
                    Read(node.settings, CompositingEvaluator.LocalInpaintPath);
                if (CompositingEvaluator.IsLearnedFlowConsumer(node.kind))
                {
                    Read(node.settings, CompositingEvaluator.LearnedFlowPath);
                    if (node.parameter_tracks.TryGetValue(CompositingEvaluator.LearnedFlowPath, out var flowTrack))
                    {
                        using var keys = flowTrack.AsGodotArray();
                        foreach (var key in keys)
                        {
                            using var row = key.AsGodotDictionary();
                            Add(row.GetValueOrDefault("value", "").AsString());
                        }
                    }
                }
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
            string digest = "";
            if (item.TryGetProperty("sha256", out var sha))
            {
                if (sha.ValueKind != JsonValueKind.String) incomplete = true;
                else
                {
                    digest = sha.GetString() ?? "";
                    if (digest.Length > 0 && !ValidDigest(digest)) { incomplete = true; digest = ""; }
                }
            }
            characters += relative.Length;
            stamps.Add(new Stamp(relative, time, length, digest));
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

    // Worker-safe: only managed path and stamp values cross the thread boundary.
    // Resolve portable paths lexically and refuse linked descendants so hashing
    // cannot follow an imported manifest outside the selected project root.
    private static string? ContentPath(string root, string relative)
    {
        if (!IsPortable(relative)) return null;
        string absoluteRoot = Path.GetFullPath(root);
        string current = absoluteRoot;
        foreach (string part in relative["project://".Length..].Split('/'))
        {
            current = Path.Combine(current, part);
            if (File.Exists(current) || Directory.Exists(current))
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return null;
        }
        string prefix = absoluteRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string path = Path.GetFullPath(current);
        return path.StartsWith(prefix, ProjectAssetReference.Comparison) ? path : null;
    }

    private static HashState ReadDigest(Stamp stamp, string root, bool requireRecordedTime,
        CancellationToken cancel, byte[] buffer, out string digest)
    {
        digest = "";
        try
        {
            string? path = ContentPath(root, stamp.Path);
            if (path == null) return HashState.Unreadable;
            var info = new FileInfo(path);
            if (!info.Exists) return HashState.Missing;
            long modified = info.LastWriteTimeUtc.Ticks, bytes = info.Length;
            if (bytes != stamp.Bytes || requireRecordedTime && modified != stamp.Modified) return HashState.Changed;
            using var file = new FileStream(path, FileMode.Open, System.IO.FileAccess.Read, FileShare.Read,
                1, FileOptions.SequentialScan);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long remaining = bytes;
            while (remaining > 0)
            {
                cancel.ThrowIfCancellationRequested();
                int received = file.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
                if (received == 0) return HashState.Changed;
                hash.AppendData(buffer, 0, received);
                remaining -= received;
            }
            cancel.ThrowIfCancellationRequested();
            if (file.ReadByte() != -1) return HashState.Changed;
            info.Refresh();
            if (!info.Exists) return HashState.Missing;
            if (info.Length != bytes || info.LastWriteTimeUtc.Ticks != modified) return HashState.Changed;
            digest = Convert.ToHexString(hash.GetHashAndReset());
            return HashState.Read;
        }
        catch (FileNotFoundException) { return HashState.Missing; }
        catch (DirectoryNotFoundException) { return HashState.Missing; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return HashState.Unreadable;
        }
    }

    internal static Stamp[] HashContents(Stamp[] captured, string root, CancellationToken cancel, long budget = ContentBudget)
    {
        var result = (Stamp[])captured.Clone();
        var buffer = new byte[64 * 1024];
        long remaining = Math.Clamp(budget, 0, ContentBudget);
        for (int i = 0; i < result.Length; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var stamp = result[i];
            result[i] = stamp with { Sha256 = "" };
            if (!IsPortable(stamp.Path) || stamp.Modified <= 0 || stamp.Bytes < 0 || stamp.Bytes > remaining) continue;
            // Count attempted reads against the bound as well as successful reads.
            remaining -= stamp.Bytes;
            var state = ReadDigest(stamp, root, true, cancel, buffer, out string hash);
            if (state is HashState.Changed or HashState.Missing)
                throw new InvalidOperationException("A bake input changed during content capture: " + stamp.Path);
            if (state == HashState.Read) result[i] = stamp with { Sha256 = hash };
        }
        return result;
    }

    internal static ContentAudit VerifyContent(Stamp[] stamps, string root, CancellationToken cancel, long budget = ContentBudget)
    {
        long remaining = Math.Clamp(budget, 0, ContentBudget);
        var buffer = new byte[64 * 1024];
        int matched = 0, changed = 0, missing = 0, unreadable = 0, uncheckedCount = 0;
        string first = "";
        foreach (var stamp in stamps.Take(MaxFiles + 1))
        {
            cancel.ThrowIfCancellationRequested();
            if (!IsPortable(stamp.Path) || !ValidDigest(stamp.Sha256) || stamp.Bytes < 0 || stamp.Bytes > remaining)
            { uncheckedCount++; continue; }
            remaining -= stamp.Bytes;
            var state = ReadDigest(stamp, root, false, cancel, buffer, out string actual);
            if (state == HashState.Read && string.Equals(actual, stamp.Sha256, StringComparison.OrdinalIgnoreCase))
            { matched++; continue; }
            if (state == HashState.Missing) missing++;
            else if (state == HashState.Unreadable) unreadable++;
            else changed++;
            if (first.Length == 0) first = stamp.Path;
        }
        if (stamps.Length > MaxFiles + 1) uncheckedCount += stamps.Length - MaxFiles - 1;
        return new ContentAudit(matched, changed, missing, unreadable, uncheckedCount, first);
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
                row.GetValueOrDefault("modified", -1L).AsInt64(), row.GetValueOrDefault("bytes", -1L).AsInt64(),
                row.GetValueOrDefault("sha256", "").AsString());
        }
    }

    internal static void Attach(Settings settings, Stamp[]? stamps)
    {
        if (stamps == null || stamps.Length == 0) return;
        using var rows = new Array();
        foreach (var stamp in stamps)
        {
            using var row = new Settings { ["path"] = stamp.Path, ["modified"] = stamp.Modified, ["bytes"] = stamp.Bytes };
            if (ValidDigest(stamp.Sha256)) row["sha256"] = stamp.Sha256;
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
