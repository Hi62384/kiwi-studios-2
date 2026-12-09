using Godot;
using System;
using Settings = Godot.Collections.Dictionary;

public partial class ClipboardSnapshotOperations
{
    private Variant CloneSequenceSettings(RefCounted owner, Settings authored)
    {
        string pattern = authored.GetValueOrDefault("pattern", "").AsString();
        using var settings = authored.Duplicate(false);
        settings.Remove("pattern");
        var values = clone_value(owner, settings, "");
        if (ErrorText(owner).Length > 0 || values.VariantType != Variant.Type.Dictionary) return default;
        using var result = values.AsGodotDictionary();
        result["pattern"] = pattern.Length == 0 ? "" : CopySequence(owner, authored, pattern);
        return result;
    }

    private string CopySequence(RefCounted owner, Settings settings, string authored)
    {
        string path = ResolveAssetReference(authored);
        int first = settings.GetValueOrDefault("first", 0).AsInt32(), last = settings.GetValueOrDefault("last", -1).AsInt32();
        bool transparent = settings.GetValueOrDefault("transparent_missing", false).AsBool();
        if (path.Length == 0 || ProjectAssetReference.IsProjectRelative(path) ||
            !CompositeImageSequence.TryFrame(path, first, last, 1, 0, out _))
        {
            Fail(owner, "The image sequence has an invalid path or frame range: " + authored);
            return "";
        }
        string pattern = ProjectAssetReference.Normalize(path);
        string key = $"sequence:{first}:{last}:{transparent}:{pattern}";
        using var files = Map(owner, "files");
        if (files.TryGetValue(key, out var alreadyCopied)) return alreadyCopied.AsString();

        string root = owner.Get("destination_root").AsString();
        if (root.Length == 0) root = owner.Get("root").AsString();
        string folder = root.PathJoin("assets").PathJoin("sequence-" + Guid.NewGuid().ToString("N"));
        string destination = folder.PathJoin(pattern.GetFile());
        bool complete = false;
        try
        {
            if (DirAccess.MakeDirRecursiveAbsolute(folder) != Error.Ok)
            {
                Fail(owner, "Could not create the clipboard image sequence folder.");
                return "";
            }
            long copied = 0;
            int highest = -1;
            if (System.IO.Directory.Exists(pattern.GetBaseDir()))
                foreach (var (frame, number) in CompositeImageSequence.ExistingFrames(pattern, first, last))
                {
                    CompositeImageSequence.TryFrame(destination, number, -1, 1, 0, out string file);
                    if (Godot.FileAccess.FileExists(file)) continue;
                    if (!copy_bytes(owner, frame, file)) return "";
                    copied++;
                    highest = Math.Max(highest, number);
                }
            long expected = last >= 0 ? (long)last - first + 1 : (long)highest - first + 1;
            if (!transparent && (copied == 0 || copied != expected))
            {
                Fail(owner, "The image sequence has missing frames: " + authored);
                return "";
            }
            files[key] = destination;
            using var dependencies = Dependencies(owner);
            dependencies.Add(destination);
            complete = true;
            return destination;
        }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException or ArgumentException)
        {
            Fail(owner, "Could not read the image sequence: " + error.Message);
            return "";
        }
        finally
        {
            if (!complete && DirAccess.DirExistsAbsolute(folder))
            {
                using var failed = DirAccess.Open(folder);
                if (failed != null && failed.ListDirBegin() == Error.Ok)
                {
                    for (string item = failed.GetNext(); item.Length > 0; item = failed.GetNext())
                        if (!failed.CurrentIsDir()) failed.Remove(item);
                    failed.ListDirEnd();
                }
                DirAccess.RemoveAbsolute(folder);
            }
        }
    }
}
