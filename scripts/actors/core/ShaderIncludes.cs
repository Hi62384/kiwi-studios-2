using Godot;
using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

internal static class ShaderIncludes
{
    private const int MaxExpandedLength = 2_000_000;
    private static readonly Regex CommentsAndStrings = new(
        @"""(?:\\.|[^""\\\r\n])*""|//[^\r\n]*|/\*[\s\S]*?\*/", RegexOptions.CultureInvariant);
    private static readonly Regex Directive = new(@"(?m)^[ \t]*#[ \t]*include\b", RegexOptions.CultureInvariant);
    private static readonly Regex Include = new(@"(?m)^[ \t]*#[ \t]*include[ \t]+""([^""\r\n]+)""(?=[ \t]*\r?$)", RegexOptions.CultureInvariant);

    internal static string Expand(Shader shader)
    {
        string source = shader.Code;
        string prefix = shader.ResourcePath.Split("::", 2, StringSplitOptions.None)[0];
        string directory = prefix.Length == 0 ? "res://" : prefix.GetBaseDir();
        int remaining = MaxExpandedLength;
        var active = new HashSet<string>(StringComparer.Ordinal);
        return TryExpand(source, directory, active, ref remaining, out string result) ? result : source;
    }

    internal static string MaskComments(string source) =>
        CommentsAndStrings.Replace(source, item => item.Value[0] == '"' ? item.Value
            : new string(Array.ConvertAll(item.Value.ToCharArray(), c => c is '\r' or '\n' ? c : ' ')));

    internal static bool HasInclude(string parsedSource) => Directive.IsMatch(parsedSource);

    internal static Shader RuntimeCopy(Shader source, string code)
    {
        var copy = new Shader { Code = code };
        using var uniforms = source.GetShaderUniformList();
        foreach (var raw in uniforms)
        {
            using var uniform = raw.AsGodotDictionary();
            if (uniform.GetValueOrDefault("type", 0).AsInt32() != (int)Variant.Type.Object) continue;
            string name = uniform.GetValueOrDefault("name", "").AsString();
            if (name.Length == 0) continue;
            if (source.GetDefaultTextureParameter(name, 0) is { } texture)
                copy.SetDefaultTextureParameter(name, texture, 0);
        }
        return copy;
    }

    private static bool TryExpand(string source, string directory, HashSet<string> active, ref int remaining, out string expanded)
    {
        expanded = source;
        remaining -= source.Length;
        if (remaining < 0 || active.Count >= 32) return false;
        string parsed = MaskComments(source);
        if (!HasInclude(parsed)) return true;
        var output = new StringBuilder(source.Length);
        int cursor = 0;
        foreach (Match include in Include.Matches(parsed))
        {
            if (HasInclude(parsed[cursor..include.Index])) return false;
            string path = include.Groups[1].Value;
            path = (path.IsAbsolutePath() ? path : directory.PathJoin(path)).SimplifyPath();
            if (!path.GetExtension().Equals("gdshaderinc", StringComparison.OrdinalIgnoreCase) ||
                !FileAccess.FileExists(path) || !active.Add(path)) return false;
            using var file = FileAccess.Open(path, FileAccess.ModeFlags.Read);
            if (file == null || file.GetLength() > (ulong)remaining ||
                !TryExpand(file.GetAsText(), path.GetBaseDir(), active, ref remaining, out string contents))
                return false;
            active.Remove(path);
            output.Append(source, cursor, include.Index - cursor);
            output.AppendLine().AppendLine(contents);
            cursor = include.Index + include.Length;
        }
        if (HasInclude(parsed[cursor..])) return false;
        expanded = output.Append(source.AsSpan(cursor)).ToString();
        return true;
    }
}
