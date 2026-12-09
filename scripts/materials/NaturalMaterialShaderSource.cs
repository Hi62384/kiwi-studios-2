using Godot;
using System;

[GlobalClass]
public partial class NaturalMaterialShaderSource : RefCounted
{
    private static readonly Lazy<string> Pattern = new(() =>
        GD.Load<ShaderInclude>("res://scripts/materials/natural_material_pattern.gdshaderinc").Code);

    internal static string Source => Pattern.Value;
    public static string source() => Source;

    public static int family_index(string id)
    {
        using var operations = new NaturalMaterialShaderSourceOperations();
        return operations.family_index(id);
    }

    public static string pattern_source(string id)
    {
        using var operations = new NaturalMaterialShaderSourceOperations();
        return operations.pattern_source(Source, id);
    }

    public static string secondary_source(string id)
    {
        using var operations = new NaturalMaterialShaderSourceOperations();
        return operations.secondary_source(Source, id);
    }

    public static string replace_function(string code, string marker, string replacement)
    {
        using var operations = new NaturalMaterialShaderSourceOperations();
        return operations.replace_function(code, marker, replacement);
    }

    public static int block_end(string code, int opening)
    {
        using var operations = new NaturalMaterialShaderSourceOperations();
        return operations.block_end(code, opening);
    }

    public static string constants(string code, string id, string prefix)
    {
        using var operations = new NaturalMaterialShaderSourceOperations();
        return operations.constants(code, id, prefix);
    }

    public static string constants(string code, string id) => constants(code, id, "");
}
