using Godot;
using System;

internal static class ProjectAssetReference
{
    private const string Prefix = "project://";
    internal static StringComparison Comparison => OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    internal static string Root()
    {
        string configured = ActorProjectFilePicker.root_directory();
        return Normalize(configured.Length > 0 ? configured : "res://").TrimEnd('/') + "/";
    }
    internal static bool IsProjectRelative(string path) => path.StartsWith(Prefix, StringComparison.Ordinal);

    internal static string Encode(string path, string root)
    {
        if (path.Length == 0 || path.StartsWith(Prefix, StringComparison.Ordinal) ||
            path.StartsWith("uid://", StringComparison.Ordinal)) return path;
        string normalized = Normalize(path);
        return normalized.StartsWith(root, Comparison) ? Prefix + normalized[root.Length..] : path;
    }

    internal static string Resolve(string path, string root)
    {
        if (path.Length == 0 || path.StartsWith("uid://", StringComparison.Ordinal)) return path;
        if (!path.StartsWith(Prefix, StringComparison.Ordinal)) return Normalize(path);
        string target = Normalize(root + path[Prefix.Length..]);
        return target.StartsWith(root, Comparison) ? target : "";
    }

    internal static string Rebase(string path, string root)
    {
        if (!path.StartsWith(Prefix, StringComparison.Ordinal)) return path;
        string resolved = Resolve(path, root);
        return resolved.Length > 0 ? ProjectSettings.LocalizePath(resolved) : path;
    }

    internal static string Normalize(string path) => ProjectSettings.GlobalizePath(path).Replace('\\', '/').SimplifyPath();
}
